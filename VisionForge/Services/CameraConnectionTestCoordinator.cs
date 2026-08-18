using OpenCvSharp;
using VisionForge.Camera;
using VisionForge.Models;

namespace VisionForge.Services;

/// <summary>连接测试的唯一会话拥有者；调用方取消只取消等待，不会跨线程释放相机句柄。</summary>
public sealed class CameraConnectionTestCoordinator
{
    private readonly ICameraFactory factory;
    private readonly SemaphoreSlim exclusive = new(1, 1);
    private readonly object taskLock = new();
    private Task<CameraConnectionTestResult>? activeTask;

    public CameraConnectionTestCoordinator(ICameraFactory factory) => this.factory = factory;

    public Task<CameraConnectionTestResult> TestAsync(CameraDefinition definition, CancellationToken token = default)
    {
        lock (taskLock)
        {
            if (activeTask is not null) return activeTask;
            activeTask = RunAsync(definition, token);
            return activeTask;
        }
    }

    public async Task WaitForCompletionAsync()
    {
        Task<CameraConnectionTestResult>? task;
        lock (taskLock) task = activeTask;
        if (task is not null) await task.ConfigureAwait(false);
    }

    private async Task<CameraConnectionTestResult> RunAsync(CameraDefinition definition, CancellationToken token)
    {
        // 确保 TestAsync 先保存 activeTask，再允许取消或完成路径清空它。
        await Task.Yield();
        bool entered = false;
        try
        {
            await exclusive.WaitAsync(token);
            entered = true;
            return await Task.Run(() => TestCore(definition), CancellationToken.None);
        }
        finally
        {
            if (entered) exclusive.Release();
            lock (taskLock) activeTask = null;
        }
    }

    private CameraConnectionTestResult TestCore(CameraDefinition definition)
    {
        ICamera? camera = null;
        try
        {
            camera = factory.Create(definition);
            if (!camera.Open()) return new CameraConnectionTestResult(false, "打开", "相机拒绝打开。", 0, 0);
            using Mat frame = camera.Capture();
            if (frame.Empty()) return new CameraConnectionTestResult(false, "取帧", "相机返回空帧。", 0, 0);
            return new CameraConnectionTestResult(true, "完成", $"连接成功：{frame.Width} × {frame.Height}px", frame.Width, frame.Height);
        }
        catch (Exception exception)
        {
            return new CameraConnectionTestResult(false, "连接", exception.Message, 0, 0);
        }
        finally
        {
            if (camera is not null)
            {
                try { camera.Close(); } finally { camera.Dispose(); }
            }
        }
    }
}

public sealed record CameraConnectionTestResult(bool Success, string Stage, string Message, int Width, int Height);
