using OpenCvSharp;
using VisionForge.Camera;
using VisionForge.Services;
using Xunit;

namespace VisionForge.Tests;

public sealed class CameraLifecycleTests
{
    [Fact]
    public async Task Acquisition_start_and_async_stop_close_camera_after_capture_loop_ends()
    {
        var camera = new LoopCamera();
        using var service = new CameraAcquisitionService(camera);
        Assert.True(await service.StartAsync());
        await camera.Captured.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await service.StopAsync();
        Assert.True(camera.Closed);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public void Hik_camera_open_failure_disposes_owned_session()
    {
        var session = new FakeSession { OpenException = new InvalidOperationException("打开失败") };
        var camera = new HikCamera(Guid.NewGuid(), "192.168.1.10", new FakeSessionFactory(session));
        Assert.Throws<InvalidOperationException>(() => camera.Open());
        Assert.True(session.Disposed);
    }

    [Fact]
    public void Hik_camera_capture_uses_fixed_500ms_timeout_and_close_is_idempotent()
    {
        var session = new FakeSession();
        var camera = new HikCamera(Guid.NewGuid(), "192.168.1.10", new FakeSessionFactory(session));
        Assert.True(camera.Open());
        using Mat frame = camera.Capture();
        camera.Close(); camera.Close();
        Assert.Equal(500, session.Timeout!.Value.TotalMilliseconds);
        Assert.Equal(1, session.CloseCount);
    }

    [Fact]
    public async Task Acquisition_close_failure_still_finishes_and_can_be_awaited()
    {
        var camera = new ClosingFailureCamera();
        await using var service = new CameraAcquisitionService(camera, maximumReconnectAttempts: 0);
        Assert.True(await service.StartAsync());
        await camera.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await service.StopAsync();
        Assert.False(service.IsRunning);
        Assert.True(camera.CloseCalled);
    }

    [Fact]
    public void Hik_camera_preserves_close_error_when_dispose_also_fails()
    {
        var session = new FakeSession
        {
            CloseException = new InvalidOperationException("关闭失败"),
            DisposeException = new InvalidOperationException("释放失败")
        };
        var camera = new HikCamera(Guid.NewGuid(), "192.168.1.10", new FakeSessionFactory(session));
        Assert.True(camera.Open());
        var exception = Assert.Throws<InvalidOperationException>(() => camera.Close());
        Assert.Equal("关闭失败", exception.Message);
        Assert.True(session.Disposed);
    }

    [Fact]
    public void Frame_buffer_release_runs_and_preserves_an_earlier_conversion_error()
    {
        var primary = new InvalidOperationException("像素转换失败");
        bool released = false;
        Exception? logged = null;

        FrameBufferRelease.Execute(
            primary,
            () => { released = true; return -1; },
            result => throw new InvalidOperationException($"释放失败：{result}"),
            exception => logged = exception);

        Assert.True(released);
        Assert.Equal("释放失败：-1", logged?.Message);
    }

    [Fact]
    public void Frame_buffer_release_error_is_reported_when_there_is_no_earlier_error()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            FrameBufferRelease.Execute(
                null,
                () => -1,
                _ => throw new InvalidOperationException("释放失败"),
                _ => { }));

        Assert.Equal("释放失败", exception.Message);
    }

    private sealed class LoopCamera : ICamera
    {
        public TaskCompletionSource Captured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Closed { get; private set; }
        public bool IsOpen { get; private set; }
        public bool Open() { IsOpen = true; return true; }
        public Mat Capture() { Captured.TrySetResult(); return new Mat(8, 8, MatType.CV_8UC3); }
        public void Close() { Closed = true; IsOpen = false; }
        public void Dispose() => Close();
    }
    private sealed class ClosingFailureCamera : ICamera
    {
        private int captures;
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CloseCalled { get; private set; }
        public bool IsOpen { get; private set; }
        public bool Open() { IsOpen = true; return true; }
        public Mat Capture()
        {
            if (Interlocked.Increment(ref captures) == 1) return new Mat(8, 8, MatType.CV_8UC3);
            throw new InvalidOperationException("取帧失败");
        }
        public void Close() { CloseCalled = true; IsOpen = false; Stopped.TrySetResult(); throw new InvalidOperationException("关闭失败"); }
        public void Dispose() { }
    }
    private sealed class FakeSessionFactory(FakeSession session) : IHikCameraSessionFactory { public IHikCameraSession Create(string ip, Guid id) => session; }
    private sealed class FakeSession : IHikCameraSession
    {
        public Exception? OpenException { get; init; }
        public Exception? CloseException { get; init; }
        public Exception? DisposeException { get; init; }
        public TimeSpan? Timeout { get; private set; }
        public int CloseCount { get; private set; }
        public bool Disposed { get; private set; }
        public void Open() { if (OpenException is not null) throw OpenException; }
        public Mat Capture(TimeSpan timeout) { Timeout = timeout; return new Mat(8, 8, MatType.CV_8UC3); }
        public void Close() { CloseCount++; if (CloseException is not null) throw CloseException; }
        public void Dispose() { Disposed = true; if (DisposeException is not null) throw DisposeException; }
    }
}
