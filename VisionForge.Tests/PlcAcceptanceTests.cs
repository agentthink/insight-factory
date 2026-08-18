using VisionForge.Plc;
using VisionForge.Services;
using VisionForge.ViewModels;
using System.Reflection;
using Xunit;

namespace VisionForge.Tests;

public sealed class PlcAcceptanceTests
{
    private static readonly PlcConnectionDefinition Definition = new(PlcBrand.InovanceH5uEasy, "127.0.0.1", 502);

    [Fact]
    public async Task Saved_configuration_restores_a_disconnected_formal_session_without_connecting()
    {
        using var files = new TemporaryFiles();
        var storage = new PlcStorageService(files.Directory);
        storage.SaveConnection(Definition);
        var factory = new DeviceFactory();
        using var vm = new PlcViewModel(new PlcSessionService(factory), storage, new AuditLogService(files.Directory));

        Assert.Equal(Definition, vm.Brand is { } brand ? new PlcConnectionDefinition(brand, vm.IpAddress, int.Parse(vm.PortText)) : null);
        Assert.Single(factory.Devices);
        Assert.Equal(0, factory.Devices[0].ConnectCount);
        await vm.ConnectAsync();
        Assert.Equal(1, factory.Devices[0].ConnectCount);
    }

    [Fact]
    public async Task Disconnect_keeps_definition_and_allows_direct_reconnect()
    {
        var factory = new DeviceFactory();
        await using var session = new PlcSessionService(factory);
        await session.ReplaceAsync(Definition);
        await session.ConnectAsync();
        await session.DisconnectAsync();
        Assert.Equal(Definition, session.Definition);
        Assert.False(session.IsConnected);
        Assert.Null(await session.ConnectAsync());
        Assert.True(session.IsConnected);
    }

    [Fact]
    public async Task Temporary_test_isolated_from_formal_session()
    {
        var factory = new DeviceFactory();
        await using var session = new PlcSessionService(factory);
        await session.ReplaceAsync(Definition);
        Assert.Null(await session.TestAsync(Definition));
        Assert.Equal(2, factory.Devices.Count);
        Assert.Equal(0, factory.Devices[0].ConnectCount);
        Assert.Equal(1, factory.Devices[1].ConnectCount);
        Assert.False(session.IsConnected);
    }

    [Fact]
    public async Task Queued_old_generation_read_never_touches_any_driver_after_disconnect_requested()
    {
        var factory = new DeviceFactory { BlockReads = true };
        await using var session = new PlcSessionService(factory);
        await session.ReplaceAsync(Definition);
        await session.ConnectAsync();
        var address = new PlcAddressDefinition("MW1", "value", PlcDataType.Int16);
        Task<PlcReadResult> first = session.ReadAsync(address);
        await factory.Devices[0].ReadStarted.Task;
        Task<PlcReadResult> queued = session.ReadAsync(address);
        Task<string?> disconnect = session.DisconnectAsync();
        factory.Devices[0].ReleaseRead.TrySetResult();
        await Task.WhenAll(first, disconnect);
        PlcReadResult rejected = await queued;
        Assert.False(rejected.Success);
        Assert.Equal(1, factory.Devices[0].ReadCount);
    }

    [Fact]
    public async Task Shutdown_waits_for_inflight_operation_before_releasing_driver()
    {
        var factory = new DeviceFactory { BlockReads = true };
        await using var session = new PlcSessionService(factory);
        await session.ReplaceAsync(Definition);
        await session.ConnectAsync();
        Task<PlcReadResult> read = session.ReadAsync(new("MW1", "value", PlcDataType.Int16));
        await factory.Devices[0].ReadStarted.Task;
        Task shutdown = session.ShutdownAsync();
        Assert.False(shutdown.IsCompleted);
        factory.Devices[0].ReleaseRead.TrySetResult();
        await Task.WhenAll(read, shutdown);
        Assert.False(session.IsConnected);
    }

    [Fact]
    public async Task Illegal_read_and_write_are_rejected_before_driver_invocation()
    {
        using var files = new TemporaryFiles();
        var storage = new PlcStorageService(files.Directory);
        storage.SaveConnection(Definition);
        var factory = new DeviceFactory();
        await using var session = new PlcSessionService(factory);
        using var vm = new PlcViewModel(session, storage, new AuditLogService(files.Directory));
        await vm.ConnectAsync();
        var invalid = new PlcAddressRow(new PlcAddressDefinition("D0", "bad", PlcDataType.Int16));
        vm.Addresses.Add(invalid);
        vm.SelectedAddress = invalid;
        await vm.ReadSelectedAsync();
        await vm.WriteCurrentValueAsync(invalid, "12");
        Assert.Equal(0, factory.Devices[0].ReadCount);
        Assert.Equal(0, factory.Devices[0].WriteCount);
    }

    [Fact]
    public void First_start_is_unconfigured_and_orphan_file_is_export_only()
    {
        using var clean = new TemporaryFiles();
        using var cleanVm = new PlcViewModel(new PlcSessionService(new DeviceFactory()), new PlcStorageService(clean.Directory), new AuditLogService(clean.Directory));
        Assert.Null(cleanVm.Brand);
        Assert.False(cleanVm.HasConfiguration);
        Assert.False(cleanVm.CanEditAddresses);

        using var orphan = new TemporaryFiles();
        File.WriteAllText(Path.Combine(orphan.Directory, "addresses.json"), "{\"formatVersion\":1}");
        var storage = new PlcStorageService(orphan.Directory);
        Assert.True(storage.Load().IsInconsistent);
        Assert.Throws<InvalidDataException>(() => storage.SaveConnection(Definition));
        string backup = Path.Combine(orphan.Directory, "backup.json");
        storage.ExportOrphan(backup);
        Assert.Equal(File.ReadAllText(Path.Combine(orphan.Directory, "addresses.json")), File.ReadAllText(backup));
    }

    [Fact]
    public async Task Dirty_close_cancel_does_not_begin_shutdown_and_save_persists_address_changes()
    {
        using var files = new TemporaryFiles();
        var storage = new PlcStorageService(files.Directory);
        storage.SaveConnection(Definition);
        storage.SaveAddresses(Definition, [new PlcAddressDefinition("MW1", "saved", PlcDataType.Int16)]);
        await using var session = new PlcSessionService(new DeviceFactory());
        using var vm = new PlcViewModel(session, storage, new AuditLogService(files.Directory));
        vm.Addresses.Add(new PlcAddressRow(new PlcAddressDefinition("MW2", "changed", PlcDataType.Int16)));
        vm.DirtyDecisionService = new FixedDecision(DirtyDecision.Cancel);
        Assert.False(await vm.PrepareShutdownAsync());
        Assert.NotNull(session.Definition);
        vm.DirtyDecisionService = new FixedDecision(DirtyDecision.Save);
        Assert.True(await vm.PrepareShutdownAsync());
        Assert.False(vm.IsAddressDirty);
        Assert.Equal(2, storage.Load().Addresses.Count);
    }

    [Fact]
    public async Task Background_completion_posts_binding_updates_to_the_captured_ui_context()
    {
        using var files = new TemporaryFiles();
        var storage = new PlcStorageService(files.Directory);
        storage.SaveConnection(Definition);
        var context = new PostingSynchronizationContext();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            await using var session = new PlcSessionService(new DeviceFactory());
            using var vm = new PlcViewModel(session, storage, new AuditLogService(files.Directory));
            await vm.ConnectAsync();
            var row = new PlcAddressRow(new PlcAddressDefinition("MW1", "value", PlcDataType.Int16));
            vm.Addresses.Add(row);
            vm.SelectedAddress = row;
            await Task.Run(vm.ReadSelectedAsync);
            Assert.True(context.PostCount > 0);
            Assert.Equal("7", row.CurrentValue);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Fact]
    public void Corrupt_and_failed_import_never_overwrite_the_current_library()
    {
        using var files = new TemporaryFiles();
        var storage = new PlcStorageService(files.Directory);
        storage.SaveConnection(Definition);
        storage.SaveAddresses(Definition, [new PlcAddressDefinition("MW1", "saved", PlcDataType.Int16)]);
        string import = Path.Combine(files.Directory, "bad.json");
        File.WriteAllText(import, "{ not json");
        Assert.ThrowsAny<Exception>(() => storage.Import(import, Definition));
        Assert.Single(storage.Load().Addresses);
        File.WriteAllText(Path.Combine(files.Directory, "connection.json"), "{ not json");
        Assert.True(storage.Load().IsInconsistent);
        Assert.Contains("{ not json", File.ReadAllText(Path.Combine(files.Directory, "connection.json")));
    }

    [Fact]
    public void Hsl_factory_exposes_required_timeout_and_empty_license_status()
    {
        using IPlcDevice inovance = new HslPlcDeviceFactory().Create(Definition);
        using IPlcDevice omron = new HslPlcDeviceFactory().Create(new(PlcBrand.OmronFins, "127.0.0.1", 9600));
        Assert.Equal(TimeSpan.FromMilliseconds(3000), inovance.ConnectTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(3000), inovance.ReceiveTimeout);
        FieldInfo inner = inovance.GetType().GetField("device", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Equal("InovanceTcpNet", inner.GetValue(inovance)!.GetType().Name);
        Assert.Equal("OmronFinsNet", inner.GetValue(omron)!.GetType().Name);
        Assert.Equal(HslLicenseStatus.NotConfiguredTrial, HslPlcDeviceFactory.LicenseStatus);
    }

    private sealed class DeviceFactory : IPlcDeviceFactory
    {
        public bool BlockReads { get; init; }
        public List<Device> Devices { get; } = [];
        public IPlcDevice Create(PlcConnectionDefinition definition)
        {
            var item = new Device(definition, BlockReads);
            Devices.Add(item);
            return item;
        }
    }

    private sealed class Device(PlcConnectionDefinition definition, bool blockReads) : IPlcDevice
    {
        public PlcConnectionDefinition Definition => definition;
        public TimeSpan ConnectTimeout => TimeSpan.FromMilliseconds(3000);
        public TimeSpan ReceiveTimeout => TimeSpan.FromMilliseconds(3000);
        public int ConnectCount { get; private set; }
        public int ReadCount { get; private set; }
        public int WriteCount { get; private set; }
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> ConnectAsync() { ConnectCount++; return Task.FromResult<string?>(null); }
        public Task<string?> DisconnectAsync() => Task.FromResult<string?>(null);
        public async Task<PlcReadResult> ReadAsync(PlcAddressDefinition address, PlcReadPhase phase = PlcReadPhase.Read)
        {
            ReadCount++;
            if (blockReads) { ReadStarted.TrySetResult(); await ReleaseRead.Task; }
            return PlcReadResult.Ok((short)7);
        }
        public Task<string?> WriteAsync(PlcAddressDefinition address, object value) { WriteCount++; return Task.FromResult<string?>(null); }
        public void Dispose() { }
    }

    private sealed class FixedDecision(DirtyDecision decision) : IDirtyDecisionService
    {
        public Task<DirtyDecision> DecideAsync() => Task.FromResult(decision);
    }

    private sealed class PostingSynchronizationContext : SynchronizationContext
    {
        public int PostCount { get; private set; }
        public override void Post(SendOrPostCallback callback, object? state) { PostCount++; callback(state); }
    }

    private sealed class TemporaryFiles : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "visionforge-plc-" + Guid.NewGuid().ToString("N"));
        public TemporaryFiles() => System.IO.Directory.CreateDirectory(Directory);
        public void Dispose() { try { System.IO.Directory.Delete(Directory, true); } catch { } }
    }
}
