using VisionForge.Models;

namespace VisionForge.ViewModels;

/// <summary>相机编辑的无界面状态，品牌一经创建不可修改。</summary>
public sealed class CameraEditorViewModel : ViewModelBase
{
    public CameraEditorViewModel(CameraDefinition? source, IReadOnlyList<IVisionProcessor> processors)
    {
        IsNew = source is null;
        source ??= new CameraDefinition(Guid.NewGuid(), string.Empty, CameraBrand.Usb, 0, null, 0, processors.FirstOrDefault()?.Key ?? string.Empty, null);
        Id = source.Id; Brand = source.Brand; Name = source.Name; UsbDeviceIndex = source.UsbDeviceIndex.ToString(); IPv4Address = source.IPv4Address ?? string.Empty; Port = source.Port.ToString(); ProcessorKey = source.ProcessorKey; Notes = source.Notes ?? string.Empty;
        ProcessorKeys = processors.Select(x => x.Key).ToArray();
    }
    public bool IsNew { get; }
    public Guid Id { get; }
    public CameraBrand Brand { get; set; }
    public string Name { get; set; }
    public string UsbDeviceIndex { get; set; }
    public string IPv4Address { get; set; }
    public string Port { get; set; }
    public string ProcessorKey { get; set; }
    public string Notes { get; set; }
    public IReadOnlyList<string> ProcessorKeys { get; }
    public CameraDefinition Build() => new CameraDefinition(Id, Name, Brand,
        Brand == CameraBrand.Usb ? int.Parse(UsbDeviceIndex) : 0,
        Brand == CameraBrand.Hikrobot ? IPv4Address : null,
        Brand == CameraBrand.Hikrobot ? int.Parse(Port) : 0,
        ProcessorKey, Notes, false).Normalize();
}
