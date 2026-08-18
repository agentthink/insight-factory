namespace VisionForge.ViewModels;

/// <summary>主窗口的功能模块入口，不包含具体业务流程。</summary>
public sealed class MainViewModel : IDisposable
{
    private readonly IDisposable applicationSession;

    internal MainViewModel(
        InspectionWorkspaceViewModel inspection,
        HistoryViewModel history,
        PlcViewModel plc,
        DiagnosticsViewModel diagnostics,
        IDisposable applicationSession)
    {
        Inspection = inspection;
        History = history;
        Plc = plc;
        Diagnostics = diagnostics;
        this.applicationSession = applicationSession;
    }

    public InspectionWorkspaceViewModel Inspection { get; }
    public HistoryViewModel History { get; }
    public PlcViewModel Plc { get; }
    public DiagnosticsViewModel Diagnostics { get; }

    public async Task ShutdownAsync()
    {
        try { await Task.WhenAll(Inspection.StopAllCameraWorkAsync(), Plc.ShutdownAsync()); }
        finally { Dispose(); }
    }

    public void Dispose() => applicationSession.Dispose();
}
