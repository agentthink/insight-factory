using System.Runtime.InteropServices;
using MvCamCtrl.NET;
using OpenCvSharp;

namespace VisionForge.Camera;

/// <summary>唯一接触 MVS 5.0.2 C# SDK 的生产适配器。</summary>
public sealed class MvsHikCameraSessionFactory : IHikCameraSessionFactory
{
    private static readonly Lazy<int> InitializationResult = new(MyCamera.MV_CC_Initialize_NET, LazyThreadSafetyMode.ExecutionAndPublication);

    public IHikCameraSession Create(string ipv4Address, Guid cameraId)
    {
        try { Check(InitializationResult.Value, "初始化 SDK", cameraId, ipv4Address); }
        catch (Exception exception) when (exception is not InvalidOperationException)
        {
            throw new InvalidOperationException($"海康相机阶段=初始化 SDK，Id={cameraId}，IP={ipv4Address}，MVS 原生运行库不可用。", exception);
        }
        MyCamera.MV_CC_DEVICE_INFO_LIST devices = new();
        Check(MyCamera.MV_CC_EnumDevices_NET(MyCamera.MV_GIGE_DEVICE, ref devices), "枚举 GigE", cameraId, ipv4Address);
        var matches = new List<MyCamera.MV_CC_DEVICE_INFO>();
        for (int i = 0; i < devices.nDeviceNum; i++)
        {
            var device = Marshal.PtrToStructure<MyCamera.MV_CC_DEVICE_INFO>(devices.pDeviceInfo[i]);
            var info = (MyCamera.MV_GIGE_DEVICE_INFO_EX)MyCamera.ByteToStruct(device.SpecialInfo.stGigEInfo, typeof(MyCamera.MV_GIGE_DEVICE_INFO_EX));
            if (ToIp(info.nCurrentIp) == ipv4Address) matches.Add(device);
        }
        if (matches.Count != 1) throw new InvalidOperationException($"海康相机阶段=枚举匹配，Id={cameraId}，IP={ipv4Address}，匹配数={matches.Count}。");
        return new MvsHikCameraSession(matches[0], cameraId, ipv4Address);
    }

    private static string ToIp(uint value) => string.Join('.', (value >> 24) & 255, (value >> 16) & 255, (value >> 8) & 255, value & 255);
    internal static void Check(int result, string stage, Guid id, string ip)
    { if (result != MyCamera.MV_OK) throw new InvalidOperationException($"海康相机阶段={stage}，Id={id}，IP={ip}，SDK错误=0x{result:X8}。"); }
}

internal sealed class MvsHikCameraSession : IHikCameraSession
{
    private readonly MyCamera.MV_CC_DEVICE_INFO deviceInfo;
    private readonly Guid id;
    private readonly string ip;
    private readonly MyCamera camera = new();
    private bool created;
    private bool opened;
    private bool grabbing;

    public MvsHikCameraSession(MyCamera.MV_CC_DEVICE_INFO deviceInfo, Guid id, string ip)
    { this.deviceInfo = deviceInfo; this.id = id; this.ip = ip; }

    public void Open()
    {
        var info = deviceInfo;
        MvsHikCameraSessionFactory.Check(camera.MV_CC_CreateDevice_NET(ref info), "创建句柄", id, ip); created = true;
        MvsHikCameraSessionFactory.Check(camera.MV_CC_OpenDevice_NET(), "打开设备", id, ip); opened = true;
        MvsHikCameraSessionFactory.Check(camera.MV_CC_StartGrabbing_NET(), "开始采集", id, ip); grabbing = true;
    }

    public Mat Capture(TimeSpan timeout)
    {
        MyCamera.MV_FRAME_OUT frame = new(); bool acquired = false; Exception? captureError = null;
        try
        {
            MvsHikCameraSessionFactory.Check(camera.MV_CC_GetImageBuffer_NET(ref frame, (int)timeout.TotalMilliseconds), "取得一帧", id, ip); acquired = true;
            int width = (int)frame.stFrameInfo.nWidth, height = (int)frame.stFrameInfo.nHeight;
            if (width <= 0 || height <= 0) throw new InvalidOperationException($"海康相机阶段=帧元数据，Id={id}，IP={ip}，尺寸无效。");
            if (width > ushort.MaxValue || height > ushort.MaxValue) throw new InvalidOperationException($"海康相机阶段=像素转换，Id={id}，IP={ip}，图像尺寸超出 MVS 转换接口范围。");
            int bufferLength = checked(width * height * 3);
            IntPtr buffer = Marshal.AllocHGlobal(bufferLength);
            try
            {
                var convert = new MyCamera.MV_PIXEL_CONVERT_PARAM { nWidth = (ushort)width, nHeight = (ushort)height, pSrcData = frame.pBufAddr, nSrcDataLen = frame.stFrameInfo.nFrameLen, enSrcPixelType = frame.stFrameInfo.enPixelType, enDstPixelType = MyCamera.MvGvspPixelType.PixelType_Gvsp_BGR8_Packed, pDstBuffer = buffer, nDstBufferSize = (uint)bufferLength };
                MvsHikCameraSessionFactory.Check(camera.MV_CC_ConvertPixelType_NET(ref convert), "转换为 BGR8", id, ip);
                var data = new byte[convert.nDstLen]; Marshal.Copy(buffer, data, 0, data.Length);
                return Mat.FromPixelData(height, width, MatType.CV_8UC3, data);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (Exception exception)
        {
            captureError = exception;
            throw;
        }
        finally
        {
            if (acquired) FrameBufferRelease.Execute(
                captureError,
                () => camera.MV_CC_FreeImageBuffer_NET(ref frame),
                result => MvsHikCameraSessionFactory.Check(result, "释放帧缓冲", id, ip),
                exception => Services.ApplicationLogService.Error(
                    $"海康相机阶段=释放帧缓冲，Id={id}，IP={ip}；保留原始取帧异常。", exception));
        }
    }

    public void Close()
    {
        Exception? error = null;
        if (grabbing)
        {
            try { MvsHikCameraSessionFactory.Check(camera.MV_CC_StopGrabbing_NET(), "停止采集", id, ip); }
            catch (Exception exception) { error = exception; }
            finally { grabbing = false; }
        }
        if (opened)
        {
            try { MvsHikCameraSessionFactory.Check(camera.MV_CC_CloseDevice_NET(), "关闭设备", id, ip); }
            catch (Exception exception) { error ??= exception; }
            finally { opened = false; }
        }
        if (error is not null) throw error;
    }
    public void Dispose()
    {
        Exception? primaryError = null;
        try { Close(); }
        catch (Exception exception) { primaryError = exception; }
        if (created)
        {
            try { MvsHikCameraSessionFactory.Check(camera.MV_CC_DestroyDevice_NET(), "销毁句柄", id, ip); }
            catch (Exception exception)
            {
                if (primaryError is null) primaryError = exception;
                else Services.ApplicationLogService.Error($"海康相机阶段=销毁句柄，Id={id}，IP={ip}；保留原始关闭异常。", exception);
            }
            finally { created = false; }
        }
        if (primaryError is not null) throw primaryError;
    }
}

internal static class FrameBufferRelease
{
    public static void Execute(
        Exception? primaryError,
        Func<int> release,
        Action<int> validate,
        Action<Exception> logSecondary)
    {
        try { validate(release()); }
        catch (Exception exception)
        {
            if (primaryError is null) throw;
            logSecondary(exception);
        }
    }
}
