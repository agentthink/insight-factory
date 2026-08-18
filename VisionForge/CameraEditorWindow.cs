using System.Windows;
using System.Windows.Controls;
using VisionForge.Models;
using VisionForge.Services;
using VisionForge.ViewModels;

namespace VisionForge;

public sealed class CameraEditorWindow : Window
{
    private readonly CameraEditorViewModel viewModel;
    private readonly CameraConnectionTestCoordinator connectionTester;
    private readonly TextBox name = new(); private readonly TextBox endpoint = new(); private readonly TextBox port = new(); private readonly TextBox notes = new();
    private readonly ComboBox brand = new(); private readonly ComboBox processor = new(); private readonly TextBlock endpointLabel = new();
    private readonly TextBlock testStatus = new();
    private readonly Button save = new();
    private Task<CameraConnectionTestResult>? testTask;
    private bool isClosed;
    public CameraDefinition? Definition { get; private set; }
    public CameraEditorWindow(CameraEditorViewModel viewModel, CameraConnectionTestCoordinator connectionTester)
    {
        this.viewModel = viewModel; this.connectionTester = connectionTester; Title = viewModel.IsNew ? "添加相机" : "修改相机"; Width = 380; Height = 430; WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize;
        Closed += (_, _) => isClosed = true;
        brand.ItemsSource = new[] { CameraBrand.Usb, CameraBrand.Hikrobot }; brand.SelectedItem = viewModel.Brand; brand.IsEnabled = viewModel.IsNew; brand.SelectionChanged += (_, _) => RefreshEndpoint();
        name.Text = viewModel.Name; endpoint.Text = viewModel.Brand == CameraBrand.Usb ? viewModel.UsbDeviceIndex : viewModel.IPv4Address; port.Text = viewModel.Port; notes.Text = viewModel.Notes;
        processor.ItemsSource = viewModel.ProcessorKeys; processor.SelectedItem = viewModel.ProcessorKey;
        var panel = new StackPanel { Margin = new Thickness(16) }; Content = panel;
        Add(panel, "名称", name); Add(panel, "品牌", brand); panel.Children.Add(endpointLabel); panel.Children.Add(endpoint); Add(panel, "端口（海康由 SDK 管理，当前不参与连接）", port); Add(panel, "检测方案", processor); Add(panel, "备注", notes);
        testStatus.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(testStatus);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "取消", Width = 80, Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => Close();
        var test = new Button { Content = "测试连接", Width = 90, Margin = new Thickness(0, 0, 8, 0) };
        test.Click += TestConnection;
        save.Content = "保存"; save.Width = 80; save.Click += Save;
        actions.Children.Add(cancel); actions.Children.Add(test); actions.Children.Add(save); panel.Children.Add(actions); RefreshEndpoint();
    }
    private static void Add(Panel panel, string label, Control control) { panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 5, 0, 2) }); panel.Children.Add(control); }
    private void RefreshEndpoint() { var selected = brand.SelectedItem is CameraBrand value ? value : CameraBrand.Usb; endpointLabel.Text = selected == CameraBrand.Usb ? "USB 设备编号" : "IPv4 地址"; port.IsEnabled = selected == CameraBrand.Hikrobot; }
    private CameraDefinition BuildDefinition()
    {
        viewModel.Brand = (CameraBrand)brand.SelectedItem;
        viewModel.Name = name.Text;
        viewModel.UsbDeviceIndex = endpoint.Text;
        viewModel.IPv4Address = endpoint.Text;
        viewModel.Port = port.Text;
        viewModel.ProcessorKey = processor.SelectedItem as string ?? string.Empty;
        viewModel.Notes = notes.Text;
        CameraDefinition definition = viewModel.Build();
        definition.Validate(false);
        return definition;
    }

    private async void TestConnection(object? sender, RoutedEventArgs e)
    {
        try
        {
            CameraDefinition definition = BuildDefinition();
            testStatus.Text = "正在测试连接…";
            testTask = connectionTester.TestAsync(definition);
            if (await Task.WhenAny(testTask, Task.Delay(TimeSpan.FromSeconds(5))) != testTask && !isClosed)
                testStatus.Text = "相机连接时间较长，仍在等待驱动响应…";
            CameraConnectionTestResult result = await testTask;
            if (!isClosed) testStatus.Text = result.Success ? result.Message : $"测试失败（{result.Stage}）：{result.Message}";
        }
        catch (Exception exception)
        {
            if (!isClosed) testStatus.Text = $"测试配置无效：{exception.Message}";
        }
    }

    private async void Save(object? sender, RoutedEventArgs e)
    {
        try
        {
            save.IsEnabled = false;
            if (testTask is not null) await testTask;
            if (isClosed) return;
            Definition = BuildDefinition();
            DialogResult = true;
        }
        catch (Exception exception)
        {
            if (!isClosed) MessageBox.Show(this, exception.Message, "相机配置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (!isClosed) save.IsEnabled = true;
        }
    }
}
