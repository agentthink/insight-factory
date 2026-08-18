using VisionForge.Services;
using Xunit;

namespace VisionForge.Tests;

public sealed class DirtyDecisionTests
{
    [Theory]
    [InlineData(DirtyDecision.Discard, true)]
    [InlineData(DirtyDecision.Cancel, false)]
    public async Task Discard_and_cancel_follow_decision(DirtyDecision choice, bool expected) =>
        Assert.Equal(expected, await DirtyDecisionCoordinator.ResolveAsync(true, new Fixed(choice), () => Task.FromResult(false)));

    [Fact]
    public async Task Save_failure_blocks_shutdown() =>
        Assert.False(await DirtyDecisionCoordinator.ResolveAsync(true, new Fixed(DirtyDecision.Save), () => Task.FromResult(false)));

    private sealed class Fixed(DirtyDecision choice) : IDirtyDecisionService { public Task<DirtyDecision> DecideAsync() => Task.FromResult(choice); }
}
