using VisionForge.Models;
using VisionForge.Services;
using VisionForge.ViewModels;
using Xunit;

namespace VisionForge.Tests;

public sealed class CameraCatalogViewModelTests : IDisposable
{
    private readonly string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "VisionForgeTests", Guid.NewGuid().ToString("N"));
    private string ConfigurationPath => System.IO.Path.Combine(directory, "cameras.json");

    [Fact]
    public void Add_and_update_refresh_the_same_catalog_list()
    {
        var catalog = new CameraCatalogViewModel(new CameraConfigurationService(ConfigurationPath));
        Guid id = Guid.NewGuid();
        catalog.Add(new CameraDefinition(id, "USB", CameraBrand.Usb, 0, null, 0, "ContourVisionProcessor", null));
        Assert.Equal(2, catalog.Cameras.Count);
        catalog.Update(new CameraDefinition(id, "USB-已修改", CameraBrand.Usb, 0, null, 0, "ContourVisionProcessor", "备注"));
        Assert.Equal("USB-已修改", Assert.Single(catalog.Cameras, x => x.Id == id).Name);
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
