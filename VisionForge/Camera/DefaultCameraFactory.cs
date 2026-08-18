using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace VisionForge.Camera;
public sealed class DefaultCameraFactory : ICameraFactory
{
    private readonly IHikCameraSessionFactory? hikSessions;
    public DefaultCameraFactory(IHikCameraSessionFactory? hikSessions = null) => this.hikSessions = hikSessions;
    public ICamera Create(Models.CameraDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        definition.Validate(definition.Brand != Models.CameraBrand.Simulated);
        return definition.Brand switch
        {
            Models.CameraBrand.Simulated => new SimulatedCamera(),
            Models.CameraBrand.Usb => new UsbCamera(definition.UsbDeviceIndex),
            Models.CameraBrand.Hikrobot when hikSessions is not null => new HikCamera(definition.Id, definition.IPv4Address!, hikSessions),
            Models.CameraBrand.Hikrobot => throw new InvalidOperationException("海康 MVS 会话工厂未初始化。请确认 HIK_MVS_SDK_DIR 和 MVS 5.0.2 安装。"),
            _ => throw new NotSupportedException($"不支持的相机品牌：{definition.Brand}")
        };
    }
}
