using System;
using System.Threading;
using OpenCvSharp;

namespace VisionForge.Camera;

public sealed class HikCamera : ICamera
{
    private readonly Guid id;
    private readonly string address;
    private readonly IHikCameraSessionFactory sessions;
    private IHikCameraSession? session;

    public HikCamera(Guid id, string address, IHikCameraSessionFactory sessions)
    { this.id = id; this.address = address; this.sessions = sessions; }
    public bool IsOpen => session is not null;
    public bool Open()
    {
        if (session is not null) return true;
        try { session = sessions.Create(address, id); session.Open(); return true; }
        catch
        {
            IHikCameraSession? failed = Interlocked.Exchange(ref session, null);
            try { failed?.Dispose(); }
            catch { }
            throw;
        }
    }
    public Mat Capture()
    {
        if (session is null) throw new InvalidOperationException($"海康相机 {id}/{address} 尚未打开。");
        return session.Capture(TimeSpan.FromMilliseconds(500));
    }
    public void Close()
    {
        IHikCameraSession? current = Interlocked.Exchange(ref session, null);
        if (current is null) return;
        Exception? closeError = null;
        try { current.Close(); }
        catch (Exception exception) { closeError = exception; }
        try { current.Dispose(); }
        catch (Exception exception)
        {
            if (closeError is null) closeError = exception;
            else Services.ApplicationLogService.Error($"海康相机关闭后释放失败，Id={id}，IP={address}；保留原始关闭异常。", exception);
        }
        if (closeError is not null) throw closeError;
    }
    public void Dispose() => Close();
}
