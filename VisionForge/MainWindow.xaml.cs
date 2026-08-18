using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using VisionForge.Contracts;
using VisionForge.Models;
using VisionForge.Services;
using VisionForge.ViewModels;

namespace VisionForge;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel viewModel;
    private readonly IShutdownDecisionService shutdownDecisionService;
    private readonly IProcessExit processExit;
    private readonly ProcessorKeyToNameConverter keyToNameConverter = new();
    private readonly DynamicValueConverter dynamicValueConverter = new();
    private bool closeAllowed;
    private bool closingInProgress;

    public MainWindow() : this(MainViewModelFactory.Create(), new MessageBoxShutdownDecisionService(), new EnvironmentProcessExit())
    {
    }

    internal MainWindow(MainViewModel viewModel, IShutdownDecisionService shutdownDecisionService, IProcessExit processExit)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        this.shutdownDecisionService = shutdownDecisionService;
        this.processExit = processExit;
        DataContext = this.viewModel;
        viewModel.Plc.DirtyDecisionService = new MessageBoxPlcDirtyDecisionService(this);
        viewModel.Inspection.CameraEditRequested += EditCamera;
        keyToNameConverter.Names = viewModel.History.ProcessorDisplayNames;
        // 历史表列随「检测方案」筛选动态重建（公共列 + 方案特有列）
        viewModel.History.ColumnsChanged += (_, _) => RebuildHistoryColumns();
        RebuildHistoryColumns();
    }

    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (closeAllowed) return;
        e.Cancel = true;
        if (closingInProgress) return;
        closingInProgress = true;
        bool forceExitRequested = false;
        try
        {
            if (!await viewModel.Plc.PrepareShutdownAsync()) return;
            IsEnabled = false;
            var coordinator = new ApplicationShutdownCoordinator(
                viewModel.ShutdownAsync,
                () => $"{viewModel.Inspection.CameraCleanupDescription}; {viewModel.Plc.CleanupDescription}",
                shutdownDecisionService,
                processExit,
                TimeSpan.FromSeconds(5));
            forceExitRequested = await coordinator.RunAsync() == ShutdownOutcome.ForceExitRequested;
        }
        finally
        {
            if (!forceExitRequested)
            {
                if (IsEnabled)
                {
                    closingInProgress = false;
                }
                else
                {
                    closeAllowed = true;
                    // Closing 事件尚未返回时不能再次同步 Close；排队到 UI 消息循环后触发第二次、获许可的关闭。
                    await Dispatcher.InvokeAsync(Close, System.Windows.Threading.DispatcherPriority.Normal);
                }
            }
        }
    }

    private void EditCamera(Models.CameraDefinition? definition)
    {
        var editor = new CameraEditorViewModel(definition, viewModel.Inspection.AvailableProcessors);
        var window = new CameraEditorWindow(editor, viewModel.Inspection.ConnectionTester) { Owner = this };
        if (window.ShowDialog() != true || window.Definition is null) return;
        try { viewModel.Inspection.SaveCameraDefinition(window.Definition, editor.IsNew); }
        catch (Exception exception) { MessageBox.Show(this, exception.Message, "相机配置", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void PlcAddresses_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || e.Row.Item is not PlcAddressRow row || e.Column.DisplayIndex != 3 || e.EditingElement is not TextBox box) return;
        await viewModel.Plc.WriteCurrentValueAsync(row, box.Text);
    }

    private void PlcAddresses_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        bool currentValue = e.Column.DisplayIndex == 3;
        e.Cancel = currentValue ? !viewModel.Plc.PlcCanEditCurrentValue : !viewModel.Plc.CanEditAddresses;
    }

    // ===== 历史表动态列：根据当前「检测方案」筛选构建列 =====
    private void RebuildHistoryColumns()
    {
        if (HistoryRecordsGrid is null) return;
        keyToNameConverter.Names = viewModel.History.ProcessorDisplayNames;
        HistoryRecordsGrid.Columns.Clear();

        // 公共列（所有方案共有）
        HistoryRecordsGrid.Columns.Add(TextColumn("编号", nameof(InspectionRecord.Id), "Auto"));
        HistoryRecordsGrid.Columns.Add(TextColumn("时间", nameof(InspectionRecord.InspectedAt), "Auto", "yyyy-MM-dd HH:mm:ss"));
        var schemeCol = TextColumn("检测方案", nameof(InspectionRecord.ProcessorKey), "Auto");
        ((Binding)schemeCol.Binding).Converter = keyToNameConverter;
        HistoryRecordsGrid.Columns.Add(schemeCol);
        HistoryRecordsGrid.Columns.Add(TextColumn("结果", nameof(InspectionRecord.Result), "Auto"));
        HistoryRecordsGrid.Columns.Add(TextColumn("判定代码", nameof(InspectionRecord.JudgementCode), "Auto"));
        HistoryRecordsGrid.Columns.Add(TextColumn("判定原因", nameof(InspectionRecord.JudgementReason), "Auto"));
        HistoryRecordsGrid.Columns.Add(TextColumn("耗时(ms)", nameof(InspectionRecord.ProcessingTimeMs), "Auto", "F1"));
        HistoryRecordsGrid.Columns.Add(TextColumn("PLC周期", nameof(InspectionRecord.PlcCycleId), "Auto"));

        // 选中方案的特有列（来自该方案 ResultColumns，绑定到 ExtraValues[列名]）
        var schema = viewModel.History.SelectedSchema;
        if (schema is not null)
        {
            foreach (ProcessorColumn col in schema)
            {
                var binding = new Binding($"ExtraValues[{col.Name}]")
                {
                    Converter = dynamicValueConverter,
                    ConverterParameter = col.Type
                };
                HistoryRecordsGrid.Columns.Add(new DataGridTextColumn
                {
                    Header = col.DisplayName,
                    Binding = binding,
                    Width = DataGridLength.Auto
                });
            }
        }
    }

    private static DataGridTextColumn TextColumn(string header, string path, string width, string? format = null)
    {
        var binding = new Binding(path);
        if (format is not null) binding.StringFormat = format;
        return new DataGridTextColumn
        {
            Header = header,
            Binding = binding,
            Width = DataGridLength.Auto
        };
    }

    // ===== 阶段7：ROI 鼠标框选 =====
    private Point roiStart;
    private Rectangle? roiRectangle;
    private bool isSelectingRoi;

    private void RoiCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (viewModel.Inspection.DisplayImage is null) return;
        roiStart = ClampToRenderedImage(e.GetPosition(RoiCanvas));
        isSelectingRoi = true;
        RoiCanvas.CaptureMouse();
        roiRectangle ??= new Rectangle
        {
            Stroke = Brushes.Cyan,
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(35, 0, 255, 255))
        };
        if (!RoiCanvas.Children.Contains(roiRectangle)) RoiCanvas.Children.Add(roiRectangle);
        UpdateRoiRectangle(roiStart);
    }

    private void RoiCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (isSelectingRoi) UpdateRoiRectangle(ClampToRenderedImage(e.GetPosition(RoiCanvas)));
    }

    private void RoiCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!isSelectingRoi || viewModel.Inspection.DisplayImage is null) return;
        Point end = ClampToRenderedImage(e.GetPosition(RoiCanvas));
        isSelectingRoi = false;
        RoiCanvas.ReleaseMouseCapture();

        Rect rendered = GetRenderedImageRect();
        double left = Math.Min(roiStart.X, end.X);
        double top = Math.Min(roiStart.Y, end.Y);
        double width = Math.Abs(end.X - roiStart.X);
        double height = Math.Abs(end.Y - roiStart.Y);
        if (width < 3 || height < 3 || rendered.Width <= 0 || rendered.Height <= 0) return;

        int x = (int)Math.Round((left - rendered.X) / rendered.Width * viewModel.Inspection.DisplayImage.PixelWidth);
        int y = (int)Math.Round((top - rendered.Y) / rendered.Height * viewModel.Inspection.DisplayImage.PixelHeight);
        int pixelWidth = Math.Max(1, (int)Math.Round(width / rendered.Width * viewModel.Inspection.DisplayImage.PixelWidth));
        int pixelHeight = Math.Max(1, (int)Math.Round(height / rendered.Height * viewModel.Inspection.DisplayImage.PixelHeight));
        pixelWidth = Math.Min(pixelWidth, viewModel.Inspection.DisplayImage.PixelWidth - x);
        pixelHeight = Math.Min(pixelHeight, viewModel.Inspection.DisplayImage.PixelHeight - y);
        viewModel.Inspection.SetRoi(x, y, pixelWidth, pixelHeight);
    }

    private void UpdateRoiRectangle(Point current)
    {
        if (roiRectangle is null) return;
        double left = Math.Min(roiStart.X, current.X);
        double top = Math.Min(roiStart.Y, current.Y);
        Canvas.SetLeft(roiRectangle, left);
        Canvas.SetTop(roiRectangle, top);
        roiRectangle.Width = Math.Abs(current.X - roiStart.X);
        roiRectangle.Height = Math.Abs(current.Y - roiStart.Y);
    }

    private Point ClampToRenderedImage(Point point)
    {
        Rect rect = GetRenderedImageRect();
        return new Point(
            Math.Clamp(point.X, rect.Left, rect.Right),
            Math.Clamp(point.Y, rect.Top, rect.Bottom));
    }

    private Rect GetRenderedImageRect()
    {
        if (viewModel.Inspection.DisplayImage is null || RoiCanvas.ActualWidth <= 0 || RoiCanvas.ActualHeight <= 0)
            return Rect.Empty;
        double scale = Math.Min(
            RoiCanvas.ActualWidth / viewModel.Inspection.DisplayImage.PixelWidth,
            RoiCanvas.ActualHeight / viewModel.Inspection.DisplayImage.PixelHeight);
        double width = viewModel.Inspection.DisplayImage.PixelWidth * scale;
        double height = viewModel.Inspection.DisplayImage.PixelHeight * scale;
        return new Rect((RoiCanvas.ActualWidth - width) / 2, (RoiCanvas.ActualHeight - height) / 2,
            width, height);
    }
}

internal sealed class MessageBoxPlcDirtyDecisionService(Window owner) : IDirtyDecisionService
{
    public Task<DirtyDecision> DecideAsync()
    {
        MessageBoxResult result = MessageBox.Show(owner, "PLC 地址库存在未保存修改。\n是：保存后关闭；否：放弃修改；取消：保留窗口。", "PLC 地址库", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        return Task.FromResult(result switch { MessageBoxResult.Yes => DirtyDecision.Save, MessageBoxResult.No => DirtyDecision.Discard, _ => DirtyDecision.Cancel });
    }
}

internal sealed class MessageBoxShutdownDecisionService : IShutdownDecisionService
{
    public Task<ShutdownDecision> DecideAfterTimeoutAsync()
    {
        MessageBoxResult result = MessageBox.Show(
            "设备驱动仍在响应。选择“是”继续等待；选择“否”将强制退出程序。",
            "设备清理", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        return Task.FromResult(result == MessageBoxResult.No ? ShutdownDecision.ForceExit : ShutdownDecision.ContinueWaiting);
    }
}

/// <summary>把历史记录的 ProcessorKey 转换为更可读的方案显示名。</summary>
public sealed class ProcessorKeyToNameConverter : IValueConverter
{
    public IReadOnlyDictionary<string, string>? Names { get; set; }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string key && Names is { } names && names.TryGetValue(key, out var name))
            return name;
        return value ?? string.Empty;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>把检测方案特有字段（ExtraValues 中的值）按列类型格式化显示。</summary>
public sealed class DynamicValueConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null) return string.Empty;
        if (parameter is ProcessorColumnType type)
        {
            return type switch
            {
                ProcessorColumnType.Real when value is double d => d.ToString("F3", CultureInfo.InvariantCulture),
                ProcessorColumnType.Integer when value is long l => l.ToString(CultureInfo.InvariantCulture),
                ProcessorColumnType.Integer when value is int i => i.ToString(CultureInfo.InvariantCulture),
                _ => value.ToString()
            };
        }
        return value.ToString();
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
