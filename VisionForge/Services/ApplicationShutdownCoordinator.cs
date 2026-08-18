namespace VisionForge.Services;

internal enum ShutdownDecision { ContinueWaiting, ForceExit }

internal enum ShutdownOutcome { Completed, ForceExitRequested }

internal interface IShutdownDecisionService
{
    Task<ShutdownDecision> DecideAfterTimeoutAsync();
}

internal interface IProcessExit
{
    void Exit(int exitCode);
}

/// <summary>统一处理应用关闭等待、超时决策和强制退出。</summary>
internal sealed class ApplicationShutdownCoordinator(
    Func<Task> shutdown,
    Func<string> cleanupDescription,
    IShutdownDecisionService decisionService,
    IProcessExit processExit,
    TimeSpan timeout)
{
    public async Task<ShutdownOutcome> RunAsync()
    {
        Task cleanup = shutdown();
        if (await Task.WhenAny(cleanup, Task.Delay(timeout)) != cleanup
            && await decisionService.DecideAfterTimeoutAsync() == ShutdownDecision.ForceExit)
        {
            ApplicationLogService.Error($"用户确认强制退出，可能仍有设备驱动调用未返回。{cleanupDescription()}");
            processExit.Exit(1);
            return ShutdownOutcome.ForceExitRequested;
        }

        await cleanup;
        return ShutdownOutcome.Completed;
    }
}

internal sealed class EnvironmentProcessExit : IProcessExit
{
    public void Exit(int exitCode) => Environment.Exit(exitCode);
}
