using VisionForge.Services;
using Xunit;

namespace VisionForge.Tests;

public sealed class ApplicationShutdownCoordinatorTests
{
    [Fact]
    public async Task Completed_cleanup_does_not_prompt_or_exit()
    {
        var decision = new FakeDecision(ShutdownDecision.ForceExit);
        var process = new FakeProcessExit();
        var coordinator = Create(() => Task.CompletedTask, decision, process, TimeSpan.FromSeconds(1));

        Assert.Equal(ShutdownOutcome.Completed, await coordinator.RunAsync());
        Assert.Equal(0, decision.CallCount);
        Assert.Null(process.ExitCode);
    }

    [Fact]
    public async Task Continue_waiting_awaits_cleanup_without_exiting()
    {
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new FakeDecision(ShutdownDecision.ContinueWaiting, () => cleanup.TrySetResult());
        var process = new FakeProcessExit();
        var coordinator = Create(() => cleanup.Task, decision, process, TimeSpan.Zero);

        Assert.Equal(ShutdownOutcome.Completed, await coordinator.RunAsync());
        Assert.Equal(1, decision.CallCount);
        Assert.Null(process.ExitCode);
    }

    [Fact]
    public async Task Force_exit_uses_process_proxy_and_returns_without_waiting_for_cleanup()
    {
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new FakeProcessExit();
        var coordinator = Create(
            () => cleanup.Task,
            new FakeDecision(ShutdownDecision.ForceExit),
            process,
            TimeSpan.Zero);

        Assert.Equal(ShutdownOutcome.ForceExitRequested, await coordinator.RunAsync());
        Assert.Equal(1, process.ExitCode);
    }

    private static ApplicationShutdownCoordinator Create(
        Func<Task> shutdown,
        IShutdownDecisionService decision,
        IProcessExit process,
        TimeSpan timeout) => new(shutdown, () => "相机测试状态", decision, process, timeout);

    private sealed class FakeDecision(ShutdownDecision result, Action? beforeReturn = null) : IShutdownDecisionService
    {
        public int CallCount { get; private set; }
        public Task<ShutdownDecision> DecideAfterTimeoutAsync()
        {
            CallCount++;
            beforeReturn?.Invoke();
            return Task.FromResult(result);
        }
    }

    private sealed class FakeProcessExit : IProcessExit
    {
        public int? ExitCode { get; private set; }
        public void Exit(int exitCode) => ExitCode = exitCode;
    }
}
