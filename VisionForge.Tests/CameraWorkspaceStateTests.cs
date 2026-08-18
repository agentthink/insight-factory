using OpenCvSharp;
using VisionForge.Camera;
using VisionForge.Models;
using VisionForge.Services;
using VisionForge.ViewModels;
using Xunit;

namespace VisionForge.Tests;

public sealed class CameraWorkspaceStateTests
{
    [Fact]
    public async Task Start_and_stop_expose_the_full_camera_operation_state()
    {
        string root = Path.Combine(Path.GetTempPath(), $"camera-state-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "plugins"));
        var camera = new BlockingOpenCamera();
        var options = new ApplicationOptions(root, Path.Combine(root, "plugins"), Path.Combine(root, "missing-recipe.json"));
        MainViewModel viewModel = MainViewModelFactory.Create(options, new SequenceCameraFactory(camera));
        try
        {
            viewModel.Inspection.StartCameraCommand.Execute(null);
            await camera.OpenStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(CameraOperationState.Starting, viewModel.Inspection.CameraOperationState);
            Assert.False(viewModel.Inspection.StartCameraCommand.CanExecute(null));

            camera.AllowOpen.TrySetResult();
            await WaitUntilAsync(
                () => viewModel.Inspection.CameraOperationState == CameraOperationState.Streaming,
                TimeSpan.FromSeconds(3));
            Assert.True(viewModel.Inspection.StopCameraCommand.CanExecute(null));

            Task stopping = viewModel.Inspection.StopActiveCameraAsync();
            // 释放可能在同步相机实现中已完成；异步实现仍会公开 Stopping，二者均是合法状态。
            Assert.Contains(viewModel.Inspection.CameraOperationState, new[] { CameraOperationState.Stopping, CameraOperationState.Idle });
            await stopping;
            Assert.Equal(CameraOperationState.Idle, viewModel.Inspection.CameraOperationState);
        }
        finally
        {
            camera.AllowOpen.TrySetResult();
            await viewModel.ShutdownAsync();
            try { Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Unexpected_stop_stays_stopping_until_cleanup_and_then_allows_restart()
    {
        string root = Path.Combine(Path.GetTempPath(), $"camera-state-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "plugins"));
        var failing = new BlockingFailureCamera();
        var factory = new SequenceCameraFactory(failing, new RejectOpenCamera());
        var options = new ApplicationOptions(root, Path.Combine(root, "plugins"), Path.Combine(root, "missing-recipe.json"));
        MainViewModel viewModel = MainViewModelFactory.Create(
            options,
            factory,
            createAcquisitionService: (camera, description) =>
                new CameraAcquisitionService(camera, 0, TimeSpan.Zero, description));
        try
        {
            viewModel.Inspection.StartCameraCommand.Execute(null);
            await failing.FinalCloseStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await WaitUntilAsync(
                () => viewModel.Inspection.CameraOperationState == CameraOperationState.Stopping,
                TimeSpan.FromSeconds(3));
            Assert.False(viewModel.Inspection.StartCameraCommand.CanExecute(null));

            failing.AllowFinalClose.TrySetResult();
            await WaitUntilAsync(
                () => viewModel.Inspection.CameraOperationState == CameraOperationState.Idle,
                TimeSpan.FromSeconds(3));
            Assert.True(viewModel.Inspection.StartCameraCommand.CanExecute(null));

            viewModel.Inspection.StartCameraCommand.Execute(null);
            await WaitUntilAsync(() => factory.CreateCount == 2, TimeSpan.FromSeconds(3));
            await WaitUntilAsync(
                () => viewModel.Inspection.CameraOperationState == CameraOperationState.Idle,
                TimeSpan.FromSeconds(3));
        }
        finally
        {
            failing.AllowFinalClose.TrySetResult();
            await viewModel.ShutdownAsync();
            try { Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("等待相机状态超时。");
            await Task.Delay(10);
        }
    }

    private sealed class SequenceCameraFactory(params ICamera[] cameras) : ICameraFactory
    {
        private int index;
        public int CreateCount => index;
        public ICamera Create(CameraDefinition definition)
        {
            int selected = Interlocked.Increment(ref index) - 1;
            return cameras[selected];
        }
    }

    private sealed class BlockingFailureCamera : ICamera
    {
        private int closeCount;
        public TaskCompletionSource FinalCloseStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowFinalClose { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsOpen { get; private set; }
        public bool Open() { IsOpen = true; return true; }
        public Mat Capture() => throw new InvalidOperationException("模拟断线");
        public void Close()
        {
            IsOpen = false;
            if (Interlocked.Increment(ref closeCount) < 2) return;
            FinalCloseStarted.TrySetResult();
            AllowFinalClose.Task.GetAwaiter().GetResult();
        }
        public void Dispose() { }
    }

    private sealed class RejectOpenCamera : ICamera
    {
        public bool IsOpen => false;
        public bool Open() => false;
        public Mat Capture() => throw new InvalidOperationException();
        public void Close() { }
        public void Dispose() { }
    }

    private sealed class BlockingOpenCamera : ICamera
    {
        public TaskCompletionSource OpenStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowOpen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsOpen { get; private set; }
        public bool Open()
        {
            OpenStarted.TrySetResult();
            AllowOpen.Task.GetAwaiter().GetResult();
            IsOpen = true;
            return true;
        }
        public Mat Capture() => new(8, 8, MatType.CV_8UC3);
        public void Close() => IsOpen = false;
        public void Dispose() { }
    }
}
