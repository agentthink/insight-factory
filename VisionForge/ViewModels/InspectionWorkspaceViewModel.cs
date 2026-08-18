using Microsoft.Win32;
using OpenCvSharp;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisionForge.Camera;
using VisionForge.Commands;
using VisionForge.Contracts;
using VisionForge.Models;
using VisionForge.Services;
using VisionForge.Utils;
using VisionForge.Vision;

namespace VisionForge.ViewModels;

/// <summary>检测工作区：图像、相机、处理器选择、参数与配方交互。</summary>
public sealed class InspectionWorkspaceViewModel : ViewModelBase, IDisposable
{
    private const string ImageFilter = "图像文件|*.png;*.jpg;*.jpeg;*.bmp";
    private readonly ProcessorCatalogService processorCatalog;
    private readonly InspectionRunner inspectionRunner;
    private readonly ICameraFactory cameraFactory;
    private readonly CameraCatalogViewModel? cameraCatalog;
    private readonly CameraConnectionTestCoordinator connectionTester;
    private readonly Func<ICamera, string, CameraAcquisitionService> createAcquisitionService;
    private readonly CancellationToken lifetimeToken;
    private readonly object cameraCleanupGate = new();
    private CameraAcquisitionService? acquisitionService;
    private Task? cameraCleanupTask;
    private Mat? sourceImage;
    private VisionProcessingResult? processingResult;
    private BitmapImage? displayImage;
    private IVisionProcessor? selectedProcessor;
    private VisionDebugView selectedDebugView = VisionDebugView.标注图;
    private ImageDisplayMode imageDisplayMode = ImageDisplayMode.检测结果;
    private Brush resultBrush = Brushes.SlateGray;
    private string resultText = "等待检测";
    private string judgementReason = "请先加载图片。";
    private string measurementSummary = "暂无测量数据";
    private string statusText = "就绪";
    private string pluginStatusText = "初始化中…";
    private CameraDefinition? selectedCamera;
    private CameraOperationState cameraOperationState = CameraOperationState.Idle;
    private string batchNumber = string.Empty;
    private string productModel = string.Empty;
    private string operatorName = string.Empty;
    private int frameUpdatePending;
    private bool disposed;
    private bool isInspecting;

    public InspectionWorkspaceViewModel(
        ProcessorCatalogService processorCatalog,
        InspectionRunner inspectionRunner,
        ICameraFactory cameraFactory,
        CameraConfigurationService cameraConfiguration,
        RecipeLibraryService recipeLibraryService,
        AuditLogService auditLog,
        CancellationToken lifetimeToken,
        Func<ICamera, string, CameraAcquisitionService>? createAcquisitionService = null)
    {
        this.processorCatalog = processorCatalog;
        this.inspectionRunner = inspectionRunner;
        this.cameraFactory = cameraFactory;
        connectionTester = new CameraConnectionTestCoordinator(cameraFactory);
        this.createAcquisitionService = createAcquisitionService
            ?? ((camera, description) => new CameraAcquisitionService(camera, cameraDescription: description));
        this.lifetimeToken = lifetimeToken;
        try { cameraCatalog = new CameraCatalogViewModel(cameraConfiguration); Cameras = cameraCatalog.Cameras; }
        catch (Exception exception)
        {
            cameraCatalog = null;
            Cameras = new System.Collections.ObjectModel.ObservableCollection<CameraDefinition>([CameraDefinition.BuiltInSimulated]);
            StatusText = exception.Message;
            ApplicationLogService.Error("相机配置读取失败。", exception);
        }

        RecipeEditor = new RecipeEditorViewModel();
        RecipeLibrary = new RecipeLibraryViewModel(
            recipeLibraryService,
            processorCatalog,
            RecipeEditor,
            () => SelectedProcessor,
            auditLog,
            message => StatusText = message);
        LoadSampleCommand = new RelayCommand(LoadSample);
        LoadImageCommand = new RelayCommand(LoadImage);
        InspectCommand = new RelayCommand(Inspect, HasInspectionImage);
        StartCameraCommand = new RelayCommand(StartCamera, () => !IsInspecting && CameraOperationState == CameraOperationState.Idle && SelectedCamera is not null && SelectedProcessor is not null);
        StopCameraCommand = new RelayCommand(StopCamera, () => !IsInspecting && CameraOperationState == CameraOperationState.Streaming);
        RescanPluginsCommand = new RelayCommand(RescanPlugins);
        AddCameraCommand = new RelayCommand(() => CameraEditRequested?.Invoke(null), () => !IsInspecting && CameraOperationState == CameraOperationState.Idle);
        EditCameraCommand = new RelayCommand(() => CameraEditRequested?.Invoke(SelectedCamera), () => !IsInspecting && CameraOperationState == CameraOperationState.Idle && SelectedCamera is { IsBuiltIn: false });
        TestCameraCommand = new RelayCommand(TestCamera, () => !IsInspecting && CameraOperationState == CameraOperationState.Idle && SelectedCamera is { IsBuiltIn: false } && SelectedProcessor is not null);

        SelectedCamera = Cameras[0];
    }

    public RecipeEditorViewModel RecipeEditor { get; }
    public RecipeLibraryViewModel RecipeLibrary { get; }
    public Array DebugViews { get; } = Enum.GetValues(typeof(VisionDebugView));
    public Array ImageDisplayModes { get; } = Enum.GetValues(typeof(ImageDisplayMode));
    public System.Collections.ObjectModel.ObservableCollection<CameraDefinition> Cameras { get; }
    public System.Collections.ObjectModel.ObservableCollection<IVisionProcessor> AvailableProcessors => processorCatalog.Processors;
    public RelayCommand LoadSampleCommand { get; }
    public RelayCommand LoadImageCommand { get; }
    public RelayCommand InspectCommand { get; }
    public RelayCommand StartCameraCommand { get; }
    public RelayCommand StopCameraCommand { get; }
    public RelayCommand RescanPluginsCommand { get; }
    public RelayCommand AddCameraCommand { get; }
    public RelayCommand EditCameraCommand { get; }
    public RelayCommand TestCameraCommand { get; }
    public CameraConnectionTestCoordinator ConnectionTester => connectionTester;
    public string CameraCleanupDescription => SelectedCamera is null
        ? $"阶段：{CameraOperationState}；未选择相机。"
        : $"相机 Id：{SelectedCamera.Id}；品牌：{SelectedCamera.Brand}；阶段：{CameraOperationState}。";
    public event Action<CameraDefinition?>? CameraEditRequested;

    public BitmapImage? DisplayImage { get => displayImage; private set => SetProperty(ref displayImage, value); }
    public string ResultText { get => resultText; private set => SetProperty(ref resultText, value); }
    public Brush ResultBrush { get => resultBrush; private set => SetProperty(ref resultBrush, value); }
    public string JudgementReason { get => judgementReason; private set => SetProperty(ref judgementReason, value); }
    public string MeasurementSummary { get => measurementSummary; private set => SetProperty(ref measurementSummary, value); }
    public string StatusText { get => statusText; set => SetProperty(ref statusText, value); }
    public string PluginStatusText { get => pluginStatusText; private set => SetProperty(ref pluginStatusText, value); }
    public CameraOperationState CameraOperationState
    {
        get => cameraOperationState;
        private set
        {
            if (!SetProperty(ref cameraOperationState, value)) return;
            OnPropertyChanged(nameof(CanChangeCamera));
            RefreshCommands();
        }
    }
    public bool CanChangeCamera => !IsInspecting && CameraOperationState == CameraOperationState.Idle;
    public CameraDefinition? SelectedCamera
    {
        get => selectedCamera;
        set
        {
            if (CameraOperationState != CameraOperationState.Idle || IsInspecting) { OnPropertyChanged(); return; }
            if (!SetProperty(ref selectedCamera, value) || value is null) return;
            SelectedProcessor = AvailableProcessors.FirstOrDefault(x => x.Key == value.ProcessorKey);
            PluginStatusText = SelectedProcessor is null ? $"方案不可用：{value.ProcessorKey}" : $"当前相机：{value.Name}（{SelectedProcessor.Name}）";
            EditCameraCommand.RaiseCanExecuteChanged();
        }
    }

    public void SaveCameraDefinition(CameraDefinition definition, bool isNew)
    {
        if (!AvailableProcessors.Any(x => x.Key == definition.ProcessorKey)) throw new ArgumentException("所选检测方案不可用。");
        if (cameraCatalog is null) throw new InvalidOperationException("相机配置文件无效，修复后重启程序再保存。");
        if (isNew) cameraCatalog.Add(definition); else cameraCatalog.Update(definition);
        SelectedCamera = Cameras.First(x => x.Id == definition.Id);
        StatusText = isNew ? "相机已添加。" : "相机已更新。";
    }

    private async void TestCamera()
    {
        if (SelectedCamera is null) return;
        CameraOperationState = CameraOperationState.Starting;
        StatusText = "正在测试相机连接…";
        try
        {
            Task<CameraConnectionTestResult> test = connectionTester.TestAsync(SelectedCamera, lifetimeToken);
            if (await Task.WhenAny(test, Task.Delay(TimeSpan.FromSeconds(5), lifetimeToken)) != test)
                StatusText = "相机连接时间较长，仍在等待驱动响应…";
            CameraConnectionTestResult result = await test;
            StatusText = result.Success ? result.Message : $"连接测试失败（{result.Stage}）：{result.Message}";
        }
        catch (OperationCanceledException) { StatusText = "连接测试已取消。"; }
        finally { CameraOperationState = CameraOperationState.Idle; }
    }
    public string BatchNumber { get => batchNumber; set => SetProperty(ref batchNumber, value); }
    public string ProductModel { get => productModel; set => SetProperty(ref productModel, value); }
    public string OperatorName { get => operatorName; set => SetProperty(ref operatorName, value); }
    public bool IsInspecting
    {
        get => isInspecting;
        private set
        {
            if (!SetProperty(ref isInspecting, value)) return;
            OnPropertyChanged(nameof(CanChangeCamera));
            RefreshCommands();
        }
    }

    public IVisionProcessor? SelectedProcessor
    {
        get => selectedProcessor;
        private set
        {
            if (!SetProperty(ref selectedProcessor, value)) return;
            RecipeEditor.Configure(value?.RecipeFields ?? []);
            RecipeLibrary.OnProcessorChanged();
            PluginStatusText = value is null ? "未选择检测方式" : $"当前检测方式：{value.Name}";
        }
    }

    public VisionDebugView SelectedDebugView
    {
        get => selectedDebugView;
        set { if (SetProperty(ref selectedDebugView, value)) RefreshDisplayImage(); }
    }

    public ImageDisplayMode ImageDisplayMode
    {
        get => imageDisplayMode;
        set
        {
            if (SetProperty(ref imageDisplayMode, value) && value == ImageDisplayMode.检测结果)
                RefreshDisplayImage();
        }
    }

    public void ReportPluginScan(ProcessorScanSummary summary)
    {
        Guid? selectedId = SelectedCamera?.Id;
        CameraDefinition[] refreshed = Cameras
            .Select(camera => camera with { IsProcessorAvailable = AvailableProcessors.Any(processor => processor.Key == camera.ProcessorKey) })
            .ToArray();
        Cameras.Clear();
        foreach (CameraDefinition camera in refreshed) Cameras.Add(camera);
        if (selectedId is Guid id)
        {
            selectedCamera = Cameras.FirstOrDefault(camera => camera.Id == id);
            OnPropertyChanged(nameof(SelectedCamera));
        }
        if (SelectedCamera is not null)
            SelectedProcessor = AvailableProcessors.FirstOrDefault(x => x.Key == SelectedCamera.ProcessorKey);
        PluginStatusText = SelectedProcessor is null && SelectedCamera is not null
            ? $"当前相机绑定方案不可用：{SelectedCamera.ProcessorKey}"
            : summary.Added > 0
            ? $"已加载 {summary.Total} 种检测方式（本次新增 {summary.Added} 个；失败 {summary.Failures.Count} 个）。"
            : $"已加载 {summary.Total} 种检测方式；失败 {summary.Failures.Count} 个。";
    }

    public bool CanInspect(out string error)
    {
        if (SelectedProcessor is null) { error = "未选择检测方式"; return false; }
        using Mat? cameraFrame = acquisitionService?.GetLatestFrame();
        if (cameraFrame is null && sourceImage is null) { error = "没有可用图像"; return false; }
        try { RecipeEditor.Read(); }
        catch (Exception exception) { error = exception.Message; return false; }
        error = string.Empty;
        return true;
    }

    public async Task<InspectionExecution?> InspectAsync(string? plcCycleId = null)
    {
        if (IsInspecting) return null;
        using Mat? cameraFrame = acquisitionService?.GetLatestFrame();
        Mat? inspectionImage = cameraFrame ?? sourceImage;
        if (inspectionImage is null) return null;
        IsInspecting = true;
        try
        {
            if (SelectedProcessor is null)
            {
                StatusText = "请先在工具栏选择检测方式。";
                return null;
            }
            RecipeParameters parameters = RecipeEditor.Read();
            StatusText = "检测执行中…";
            InspectionExecution execution = await inspectionRunner.RunAsync(
                SelectedProcessor,
                inspectionImage,
                parameters,
                new InspectionContext(BatchNumber, ProductModel, OperatorName, plcCycleId),
                lifetimeToken);

            processingResult?.Dispose();
            processingResult = execution.ProcessingResult;
            InspectionResult result = processingResult.Result;
            ResultText = result.IsOk ? "OK" : "NG";
            ResultBrush = result.IsOk ? Brushes.Green : Brushes.Red;
            JudgementReason = $"{result.JudgementCode}：{result.JudgementReason}";
            MeasurementSummary = string.IsNullOrEmpty(result.DisplayText)
                ? (result.IsOk ? "检测通过" : "检测未通过")
                : result.DisplayText;
            StatusText = execution.HistorySaved
                ? $"检测完成，耗时 {result.ProcessingTimeMs:F1}ms"
                : $"检测完成，但追溯数据保存失败：{execution.HistoryError}";
            ImageDisplayMode = ImageDisplayMode.检测结果;
            RefreshDisplayImage();
            return execution;
        }
        catch (Exception exception)
        {
            StatusText = $"检测异常：{exception.Message}";
            return null;
        }
        finally { IsInspecting = false; }
    }

    public void SetRoi(int x, int y, int width, int height)
    {
        StatusText = RecipeEditor.TrySetRoi(x, y, width, height)
            ? $"ROI已设置：({x}, {y}, {width}, {height})"
            : "当前检测方案没有声明ROI配方字段。";
    }

    public async Task StopActiveCameraAsync()
    {
        await StopCameraCoreAsync();
    }

    public async Task StopAllCameraWorkAsync()
    {
        await StopActiveCameraAsync();
        await connectionTester.WaitForCompletionAsync();
    }

    private async void Inspect() => await InspectAsync();

    private void LoadSample()
    {
        ClearImages();
        sourceImage = SampleImageFactory.CreateStandardWasher();
        DisplayImage = BitmapConverter.ToBitmapImage(sourceImage);
        ResultText = "等待检测";
        ResultBrush = Brushes.SlateGray;
        JudgementReason = "已生成标准垫片示例图，可直接执行检测。";
        MeasurementSummary = $"图像尺寸：{sourceImage.Width} × {sourceImage.Height}px";
        StatusText = "标准示例图已加载。";
        SelectedDebugView = VisionDebugView.标注图;
        RefreshCommands();
    }

    private void LoadImage()
    {
        var dialog = new OpenFileDialog { Filter = ImageFilter };
        if (dialog.ShowDialog() != true) return;
        using Mat loaded = Cv2.ImRead(dialog.FileName, ImreadModes.Color);
        if (loaded.Empty()) { StatusText = "图像读取失败。"; return; }
        ClearImages();
        sourceImage = loaded.Clone();
        DisplayImage = BitmapConverter.ToBitmapImage(sourceImage);
        ResultText = "等待检测";
        ResultBrush = Brushes.SlateGray;
        JudgementReason = "图片已加载，请调整参数后执行检测。";
        MeasurementSummary = $"图像尺寸：{sourceImage.Width} × {sourceImage.Height}px";
        StatusText = $"已加载：{Path.GetFileName(dialog.FileName)}";
        SelectedDebugView = VisionDebugView.标注图;
        RefreshCommands();
    }

    private void RescanPlugins() => ReportPluginScan(processorCatalog.Scan());

    private async void StartCamera()
    {
        if (SelectedCamera is null || SelectedProcessor is null) { StatusText = "当前相机绑定的检测方案不可用。"; return; }

        if (acquisitionService is not null) return;
        ClearImages();
        try
        {
            CameraOperationState = CameraOperationState.Starting;
            acquisitionService = createAcquisitionService(
                cameraFactory.Create(SelectedCamera),
                $"相机 Id={SelectedCamera.Id}；品牌={SelectedCamera.Brand}；IP={SelectedCamera.IPv4Address ?? "无"}");
            acquisitionService.FrameReceived += OnCameraFrameReceived;
            acquisitionService.Reconnecting += OnCameraReconnecting;
            acquisitionService.Reconnected += OnCameraReconnected;
            acquisitionService.CaptureFailed += OnCameraFailed;
            acquisitionService.CaptureStopping += OnCameraStopping;
            acquisitionService.CaptureStopped += OnCameraStopped;
            if (!await acquisitionService.StartAsync())
            {
                StatusText = $"无法打开相机：{SelectedCamera.Name}。";
                await ReleaseCameraServiceAsync();
                return;
            }
            ImageDisplayMode = ImageDisplayMode.实时画面;
            ResultText = "实时画面";
            ResultBrush = Brushes.DodgerBlue;
            JudgementReason = "摄像头已打开，可对当前最新帧执行检测。";
            CameraOperationState = CameraOperationState.Streaming;
            StatusText = $"相机 {SelectedCamera.Name} 采集中。";
        }
        catch (Exception exception)
        {
            StatusText = $"打开摄像头失败：{exception.Message}";
            await ReleaseCameraServiceAsync();
        }
        RefreshCommands();
    }

    private async void StopCamera()
    {
        await StopActiveCameraAsync();
        StatusText = "摄像头已停止。";
        RefreshCommands();
    }

    private async Task StopCameraCoreAsync() => await ReleaseCameraServiceAsync();

    private void OnCameraFrameReceived(Mat frame)
    {
        if (Interlocked.Exchange(ref frameUpdatePending, 1) == 1) return;
        BitmapImage bitmap;
        try { bitmap = BitmapConverter.ToBitmapImage(frame); }
        catch { Interlocked.Exchange(ref frameUpdatePending, 0); return; }
        DispatchToUiThread(() =>
        {
            try
            {
                if (acquisitionService?.IsRunning == true && ImageDisplayMode == ImageDisplayMode.实时画面)
                    DisplayImage = bitmap;
            }
            finally { Interlocked.Exchange(ref frameUpdatePending, 0); }
        });
    }

    private void OnCameraReconnecting(int attempt, int maximum) =>
        UpdateStatusOnUiThread($"摄像头断线，正在进行第{attempt}/{maximum}次重连……");
    private void OnCameraReconnected(int attempt) =>
        UpdateStatusOnUiThread($"摄像头已在第{attempt}次尝试后恢复。");
    private void OnCameraFailed(Exception exception) =>
        UpdateStatusOnUiThread($"摄像头采集失败：{exception.Message}");
    private void OnCameraStopping() =>
        DispatchToUiThread(() => CameraOperationState = CameraOperationState.Stopping);
    private void OnCameraStopped() => DispatchToUiThread(() => _ = ReleaseCameraServiceAsync());
    private void UpdateStatusOnUiThread(string text) => DispatchToUiThread(() => StatusText = text);

    private static void DispatchToUiThread(Action action)
    {
        System.Windows.Threading.Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    private void RefreshDisplayImage()
    {
        Mat? image = SelectedDebugView switch
        {
            VisionDebugView.灰度图 when processingResult is not null => processingResult.Gray,
            VisionDebugView.二值图 when processingResult is not null => processingResult.Binary,
            VisionDebugView.标注图 when processingResult is not null => processingResult.Annotated,
            _ => sourceImage
        };
        if (image is not null) DisplayImage = BitmapConverter.ToBitmapImage(image);
    }

    private bool HasInspectionImage() => sourceImage is not null || acquisitionService?.IsRunning == true;

    private void RefreshCommands()
    {
        StartCameraCommand.RaiseCanExecuteChanged();
        StopCameraCommand.RaiseCanExecuteChanged();
        InspectCommand.RaiseCanExecuteChanged();
        AddCameraCommand.RaiseCanExecuteChanged();
        EditCameraCommand.RaiseCanExecuteChanged();
        TestCameraCommand.RaiseCanExecuteChanged();
    }

    private void ClearImages()
    {
        processingResult?.Dispose();
        processingResult = null;
        sourceImage?.Dispose();
        sourceImage = null;
    }

    private Task ReleaseCameraServiceAsync()
    {
        lock (cameraCleanupGate)
        {
            if (cameraCleanupTask is not null) return cameraCleanupTask;
            CameraAcquisitionService? service = acquisitionService;
            if (service is null)
            {
                CameraOperationState = CameraOperationState.Idle;
                return Task.CompletedTask;
            }

            CameraOperationState = CameraOperationState.Stopping;
            acquisitionService = null;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task cleanup = completion.Task;
            cameraCleanupTask = cleanup;
            _ = ReleaseCameraServiceCoreAsync(service, completion);
            return cleanup;
        }
    }

    private async Task ReleaseCameraServiceCoreAsync(
        CameraAcquisitionService service,
        TaskCompletionSource completion)
    {
        service.FrameReceived -= OnCameraFrameReceived;
        service.Reconnecting -= OnCameraReconnecting;
        service.Reconnected -= OnCameraReconnected;
        service.CaptureFailed -= OnCameraFailed;
        service.CaptureStopping -= OnCameraStopping;
        service.CaptureStopped -= OnCameraStopped;
        try
        {
            await service.StopAsync();
            await service.DisposeAsync();
        }
        catch (Exception exception)
        {
            StatusText = $"相机资源清理失败：{exception.Message}";
            ApplicationLogService.Error($"相机资源清理失败：{exception.Message}", exception);
        }
        finally
        {
            CameraOperationState = CameraOperationState.Idle;
            RefreshCommands();
            lock (cameraCleanupGate) cameraCleanupTask = null;
            completion.TrySetResult();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        RecipeLibrary.Dispose();
        acquisitionService?.Dispose();
        acquisitionService = null;
        ClearImages();
    }
}
