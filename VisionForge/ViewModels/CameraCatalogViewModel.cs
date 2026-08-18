using System.Collections.ObjectModel;
using VisionForge.Models;
using VisionForge.Services;

namespace VisionForge.ViewModels;

/// <summary>相机配置目录：只负责加载、保存和列表同步。</summary>
public sealed class CameraCatalogViewModel
{
    private readonly CameraConfigurationService service;

    public CameraCatalogViewModel(CameraConfigurationService service)
    {
        this.service = service;
        Cameras = new ObservableCollection<CameraDefinition>(service.Load());
    }

    public ObservableCollection<CameraDefinition> Cameras { get; }

    public void Add(CameraDefinition definition) => Replace(service.Add(definition));
    public void Update(CameraDefinition definition) => Replace(service.Update(definition));
    public void Refresh() => Replace(service.Load());

    private void Replace(IEnumerable<CameraDefinition> values)
    {
        Cameras.Clear();
        foreach (CameraDefinition value in values) Cameras.Add(value);
    }
}
