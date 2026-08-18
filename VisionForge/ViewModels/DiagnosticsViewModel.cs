using System.Windows;
using VisionForge.Commands;
using VisionForge.Models;
using VisionForge.Services;

namespace VisionForge.ViewModels;

public sealed class DiagnosticsViewModel : ViewModelBase
{
    private readonly SystemDiagnosticsService diagnosticsService;
    private readonly Action<string> reportStatus;
    private string text = string.Empty;

    public DiagnosticsViewModel(
        SystemDiagnosticsService diagnosticsService,
        Action<string> reportStatus)
    {
        this.diagnosticsService = diagnosticsService;
        this.reportStatus = reportStatus;
        RunCommand = new RelayCommand(Run);
    }

    public RelayCommand RunCommand { get; }
    public string Text { get => text; private set => SetProperty(ref text, value); }

    private void Run()
    {
        SystemDiagnosticReport report = diagnosticsService.Run();
        string title = report.Passed ? "系统自检通过" : "系统自检发现问题";
        reportStatus(report.Passed
            ? "系统自检通过：数据目录、数据库、OpenCV和默认配方正常。"
            : "系统自检未全部通过，请查看报告并检查日志。");
        Text = report.ToDisplayText();
        ApplicationLogService.Info($"{title}{Environment.NewLine}{Text}");
        MessageBox.Show(
            Text,
            title,
            MessageBoxButton.OK,
            report.Passed ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
}
