using System;
using System.Collections.Generic;
using System.IO;
using VisionForge.Models;
using VisionForge.Services;
using Xunit;

namespace VisionForge.Tests;

public sealed class CameraConfigurationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "VisionForgeTests", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(directory, "cameras.json");

    [Fact]
    public void Add_and_reload_round_trips_user_camera_and_keeps_built_in_first()
    {
        var service = new CameraConfigurationService(FilePath);
        service.Load();
        Guid id = Guid.NewGuid();
        service.Add(new CameraDefinition(id, "海康一号", CameraBrand.Hikrobot, 0, "192.168.1.10", 3956, "ContourVisionProcessor", null));

        IReadOnlyList<CameraDefinition> cameras = new CameraConfigurationService(FilePath).Load();
        Assert.Equal(CameraBrand.Simulated, cameras[0].Brand);
        Assert.Contains(cameras, x => x.Id == id && x.IPv4Address == "192.168.1.10");
    }

    [Fact]
    public void Duplicate_hik_ip_is_rejected()
    {
        var service = new CameraConfigurationService(FilePath); service.Load();
        service.Add(new CameraDefinition(Guid.NewGuid(), "一号", CameraBrand.Hikrobot, 0, "192.168.1.10", 0, "ContourVisionProcessor", null));
        Assert.Throws<ArgumentException>(() => service.Add(new CameraDefinition(Guid.NewGuid(), "二号", CameraBrand.Hikrobot, 0, "192.168.1.10", 0, "ContourVisionProcessor", null)));
    }

    [Fact]
    public void User_simulated_camera_is_rejected()
    {
        var service = new CameraConfigurationService(FilePath); service.Load();
        Assert.Throws<ArgumentException>(() => service.Add(CameraDefinition.BuiltInSimulated));
    }

    [Fact]
    public void Unsupported_or_corrupt_file_is_preserved_and_cannot_be_overwritten()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, "{\"formatVersion\":2,\"cameras\":[]}");
        var service = new CameraConfigurationService(FilePath);
        Assert.Throws<InvalidDataException>(() => service.Load());
        Assert.Throws<InvalidOperationException>(() => service.Add(new CameraDefinition(Guid.NewGuid(), "USB", CameraBrand.Usb, 0, null, 0, "ContourVisionProcessor", null)));
        Assert.Contains("\"formatVersion\":2", File.ReadAllText(FilePath));
    }

    [Fact]
    public void User_file_with_residual_endpoint_or_duplicate_id_is_rejected()
    {
        Directory.CreateDirectory(directory);
        Guid id = Guid.NewGuid();
        File.WriteAllText(FilePath, $$"""{"formatVersion":1,"cameras":[{"id":"{{id}}","name":"USB","brand":1,"usbDeviceIndex":0,"ipv4Address":"192.168.1.2","port":0,"processorKey":"ContourVisionProcessor","isBuiltIn":false}]}""");
        Assert.Throws<InvalidDataException>(() => new CameraConfigurationService(FilePath).Load());
    }

    [Fact]
    public void Update_keeps_id_and_rejects_brand_change()
    {
        var service = new CameraConfigurationService(FilePath); service.Load();
        Guid id = Guid.NewGuid();
        service.Add(new CameraDefinition(id, "USB", CameraBrand.Usb, 0, null, 0, "ContourVisionProcessor", null));
        Assert.Throws<ArgumentException>(() => service.Update(new CameraDefinition(id, "海康", CameraBrand.Hikrobot, 0, "192.168.1.2", 0, "ContourVisionProcessor", null)));
    }

    [Fact]
    public void Concurrent_catalog_save_detects_disk_baseline_conflict()
    {
        var first = new CameraConfigurationService(FilePath);
        var second = new CameraConfigurationService(FilePath);
        first.Load(); second.Load();
        first.Add(new CameraDefinition(Guid.NewGuid(), "USB1", CameraBrand.Usb, 0, null, 0, "ContourVisionProcessor", null));
        Assert.Throws<InvalidOperationException>(() => second.Add(new CameraDefinition(Guid.NewGuid(), "USB2", CameraBrand.Usb, 1, null, 0, "ContourVisionProcessor", null)));
    }

    [Fact]
    public void Mutex_name_is_stable_and_path_specific()
    {
        Assert.Equal(CameraConfigurationService.MutexName(FilePath), CameraConfigurationService.MutexName(FilePath));
        Assert.NotEqual(CameraConfigurationService.MutexName(FilePath), CameraConfigurationService.MutexName(Path.Combine(directory, "other.json")));
    }

    [Fact]
    public void Atomic_save_leaves_no_temporary_file()
    {
        var service = new CameraConfigurationService(FilePath);
        service.Load();
        service.Add(new CameraDefinition(Guid.NewGuid(), "USB", CameraBrand.Usb, 0, null, 0, "ContourVisionProcessor", null));
        Assert.Empty(Directory.EnumerateFiles(directory, ".cameras.json.*.tmp"));
    }

    [Fact]
    public void Abandoned_mutex_is_acquired_and_save_continues()
    {
        var service = new CameraConfigurationService(FilePath);
        service.Load();
        Mutex? abandoned = null;
        using var acquired = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            abandoned = new Mutex(false, CameraConfigurationService.MutexName(FilePath));
            abandoned.WaitOne();
            acquired.Set();
        });
        owner.Start();
        Assert.True(acquired.Wait(TimeSpan.FromSeconds(2)));
        owner.Join();

        try
        {
            service.Add(new CameraDefinition(Guid.NewGuid(), "USB", CameraBrand.Usb, 0, null, 0, "ContourVisionProcessor", null));
            Assert.Contains(service.Load(), camera => camera.Name == "USB");
        }
        finally { abandoned?.Dispose(); }
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
