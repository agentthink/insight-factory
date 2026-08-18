using OpenCvSharp;
using VisionForge.Camera;
using VisionForge.Models;
using VisionForge.Services;
using Xunit;

namespace VisionForge.Tests;

public sealed class CameraConnectionTestCoordinatorTests
{
    [Fact]
    public async Task Test_returns_frame_size_and_releases_camera()
    {
        var camera = new FakeCamera();
        var result = await new CameraConnectionTestCoordinator(new FakeFactory(camera)).TestAsync(Definition());
        Assert.True(result.Success); Assert.Equal(32, result.Width); Assert.True(camera.Closed); Assert.True(camera.Disposed);
    }

    [Fact]
    public async Task Test_failure_still_releases_camera()
    {
        var camera = new FakeCamera { CaptureException = new InvalidOperationException("取帧超时") };
        var result = await new CameraConnectionTestCoordinator(new FakeFactory(camera)).TestAsync(Definition());
        Assert.False(result.Success); Assert.Contains("取帧超时", result.Message); Assert.True(camera.Closed); Assert.True(camera.Disposed);
    }

    [Fact]
    public async Task Canceled_wait_does_not_block_the_next_test()
    {
        var coordinator = new CameraConnectionTestCoordinator(new FakeFactory(new FakeCamera()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.TestAsync(Definition(), cancellation.Token));

        CameraConnectionTestResult result = await coordinator.TestAsync(Definition());
        Assert.True(result.Success);
    }

    private static CameraDefinition Definition() => new(Guid.NewGuid(), "测试", CameraBrand.Usb, 0, null, 0, "ContourVisionProcessor", null);
    private sealed class FakeFactory(FakeCamera camera) : ICameraFactory
    {
        public ICamera Create(CameraDefinition definition) => camera;
    }
    private sealed class FakeCamera : ICamera
    {
        public bool IsOpen { get; private set; }
        public bool Closed { get; private set; }
        public bool Disposed { get; private set; }
        public Exception? CaptureException { get; init; }
        public bool Open() { IsOpen = true; return true; }
        public Mat Capture() { if (CaptureException is not null) throw CaptureException; return new Mat(24, 32, MatType.CV_8UC3); }
        public void Close() { Closed = true; IsOpen = false; }
        public void Dispose() => Disposed = true;
    }
}
