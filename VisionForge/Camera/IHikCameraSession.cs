using OpenCvSharp;

namespace VisionForge.Camera;

/// <summary>隔离官方 MVS SDK，便于在无相机环境覆盖资源释放和错误路径。</summary>
public interface IHikCameraSession : IDisposable
{
    void Open();
    Mat Capture(TimeSpan timeout);
    void Close();
}

public interface IHikCameraSessionFactory
{
    IHikCameraSession Create(string ipv4Address, Guid cameraId);
}
