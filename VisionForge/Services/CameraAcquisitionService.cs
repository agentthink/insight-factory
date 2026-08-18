using VisionForge.Camera;
using OpenCvSharp;

namespace VisionForge.Services;

public sealed class CameraAcquisitionService : IDisposable, IAsyncDisposable
{
    private readonly ICamera camera;
    private readonly object lifecycleLock = new();
    private readonly object frameLock = new();
    private readonly int maximumReconnectAttempts;
    private readonly TimeSpan reconnectDelay;
    private readonly string cameraDescription;
    private CancellationTokenSource? cancellation;
    private Task? captureTask;
    private TaskCompletionSource<bool>? startCompletion;
    private Mat? latestFrame;
    private bool disposed;
    private volatile bool running;

    public CameraAcquisitionService(
        ICamera camera,
        int maximumReconnectAttempts = 3,
        TimeSpan? reconnectDelay = null,
        string? cameraDescription = null)
    {
        this.camera = camera ?? throw new ArgumentNullException(nameof(camera));
        if (maximumReconnectAttempts < 0)
            throw new ArgumentOutOfRangeException(nameof(maximumReconnectAttempts));
        this.maximumReconnectAttempts = maximumReconnectAttempts;
        this.reconnectDelay = reconnectDelay ?? TimeSpan.FromSeconds(1);
        this.cameraDescription = cameraDescription ?? "相机=未知";
    }

    public event Action<Mat>? FrameReceived;
    public event Action<int, int>? Reconnecting;
    public event Action<int>? Reconnected;
    public event Action<Exception>? CaptureFailed;
    public event Action? CaptureStopping;
    public event Action? CaptureStopped;

    public bool IsRunning => running;
    public bool IsConnected => camera.IsOpen;

    public async Task<bool> StartAsync()
    {
        Task<bool> start;
        lock (lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (running) return true;

            cancellation?.Dispose();
            cancellation = new CancellationTokenSource();
            running = true;
            startCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            captureTask = Task.Run(() => CaptureLoopAsync(cancellation.Token));
            start = startCompletion.Task;
        }
        return await start.ConfigureAwait(false);
    }

    public Mat? GetLatestFrame()
    {
        lock (frameLock)
            return latestFrame?.Clone();
    }

    private async Task CaptureLoopAsync(CancellationToken token)
    {
        try
        {
            try
            {
                if (!camera.Open()) { startCompletion?.TrySetResult(false); return; }
            }
            catch (Exception exception)
            {
                CaptureFailed?.Invoke(exception);
                startCompletion?.TrySetResult(false);
                return;
            }
            startCompletion?.TrySetResult(true);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using Mat frame = camera.Capture();
                    lock (frameLock)
                    {
                        latestFrame?.Dispose();
                        latestFrame = frame.Clone();
                    }

                    // 事件中的 Mat 只在回调执行期间有效，订阅者需要立即转换或自行 Clone。
                    using Mat eventFrame = frame.Clone();
                    FrameReceived?.Invoke(eventFrame);
                    await Task.Delay(33, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    if (!await TryReconnectAsync(exception, token)) break;
                }
            }
        }
        finally
        {
            startCompletion?.TrySetResult(false);
            try { CaptureStopping?.Invoke(); }
            catch (Exception exception) { ApplicationLogService.Error($"相机停止中通知失败：{exception.Message}", exception); }
            try
            {
                camera.Close();
            }
            catch (Exception exception)
            {
                ApplicationLogService.Error($"{cameraDescription}；阶段=采集关闭失败：{exception.Message}", exception);
                try { CaptureFailed?.Invoke(new InvalidOperationException("关闭相机失败。", exception)); }
                catch { }
            }
            finally
            {
                running = false;
                try { CaptureStopped?.Invoke(); }
                catch (Exception exception) { ApplicationLogService.Error($"相机停止通知失败：{exception.Message}", exception); }
            }
        }
    }

    private async Task<bool> TryReconnectAsync(Exception initialError, CancellationToken token)
    {
        try { camera.Close(); }
        catch (Exception exception)
        {
            ApplicationLogService.Error($"{cameraDescription}；阶段=重连前关闭失败：{exception.Message}", exception);
        }
        Exception lastError = initialError;

        for (int attempt = 1; attempt <= maximumReconnectAttempts; attempt++)
        {
            Reconnecting?.Invoke(attempt, maximumReconnectAttempts);
            await Task.Delay(reconnectDelay, token);
            try
            {
                if (camera.Open())
                {
                    Reconnected?.Invoke(attempt);
                    return true;
                }
                lastError = new InvalidOperationException($"第{attempt}次重连时摄像头拒绝打开。");
            }
            catch (Exception exception)
            {
                lastError = exception;
            }
        }

        CaptureFailed?.Invoke(new InvalidOperationException(
            $"摄像头重连{maximumReconnectAttempts}次后仍未恢复。", lastError));
        return false;
    }

    public async Task StopAsync()
    {
        Task? task;
        lock (lifecycleLock)
        {
            cancellation?.Cancel();
            task = captureTask;
        }

        if (task is not null && Task.CurrentId != task.Id)
        {
            try { await task.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        lock (lifecycleLock)
        {
            captureTask = null;
            cancellation?.Dispose();
            cancellation = null;
            running = false;
        }

        lock (frameLock)
        {
            latestFrame?.Dispose();
            latestFrame = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        try { await StopAsync().ConfigureAwait(false); }
        finally
        {
            try { camera.Dispose(); }
            catch (Exception exception) { ApplicationLogService.Error($"{cameraDescription}；阶段=对象释放失败：{exception.Message}", exception); }
            disposed = true;
        }
    }

    // IDisposable 不能安全地阻塞 UI 线程等待驱动调用；正常释放必须使用 DisposeAsync。
    public void Dispose()
    {
        if (disposed) return;
        lock (lifecycleLock) cancellation?.Cancel();
    }
}
