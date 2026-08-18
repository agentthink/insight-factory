using VisionForge.Plc;
using VisionForge.Services;
using VisionForge.ViewModels;
using Xunit;

namespace VisionForge.Tests;

public sealed class PlcRegressionTests
{
    private static readonly PlcConnectionDefinition Definition = new(PlcBrand.InovanceH5uEasy, "127.0.0.1", 502);
    private static readonly PlcAddressDefinition Saved = new("MW1", "saved", PlcDataType.Int16);
    private static readonly PlcAddressDefinition Imported = new("MW2", "imported", PlcDataType.Int16);

    [Theory]
    [InlineData(DirtyDecision.Save)]
    [InlineData(DirtyDecision.Discard)]
    public async Task Dirty_import_save_or_discard_replaces_list(DirtyDecision decision)
    {
        using var files = new Files();
        PlcStorageService storage = Seed(files.Directory);
        string import = WriteImport(storage, files.Directory, [Imported]);
        await using var session = new PlcSessionService(new DeviceFactory());
        using var vm = new PlcViewModel(session, storage, new AuditLogService(files.Directory));
        vm.Addresses.Add(new PlcAddressRow(new("MW3", "dirty", PlcDataType.Int16)));
        vm.DirtyDecisionService = new Decision(decision);

        Assert.True(await vm.ImportAsync(import));
        Assert.True(vm.IsAddressDirty);
        Assert.Collection(vm.Addresses, row => Assert.Equal(Imported, row.Definition));
        if (decision == DirtyDecision.Save) Assert.Equal(2, storage.Load().Addresses.Count);
    }

    [Fact]
    public async Task Dirty_import_cancel_or_save_failure_keeps_existing_list_without_reading_import()
    {
        using var files = new Files();
        PlcStorageService storage = Seed(files.Directory);
        await using var session = new PlcSessionService(new DeviceFactory());
        using var vm = new PlcViewModel(session, storage, new AuditLogService(files.Directory));
        vm.Addresses.Add(new PlcAddressRow(new("MW3", "dirty", PlcDataType.Int16)));
        vm.DirtyDecisionService = new Decision(DirtyDecision.Cancel);
        Assert.False(await vm.ImportAsync(Path.Combine(files.Directory, "missing.json")));
        Assert.True(vm.IsAddressDirty);
        Assert.Equal(2, vm.Addresses.Count);

        vm.DirtyDecisionService = new Decision(DirtyDecision.Save);
        vm.Addresses.Add(new PlcAddressRow(new("D0", "invalid", PlcDataType.Int16)));
        Assert.False(await vm.ImportAsync(Path.Combine(files.Directory, "still-missing.json")));
        Assert.Equal(3, vm.Addresses.Count);
        Assert.True(vm.IsAddressDirty);
    }

    [Fact]
    public async Task Invalid_import_keeps_the_current_list()
    {
        using var files = new Files();
        PlcStorageService storage = Seed(files.Directory);
        string invalid = Path.Combine(files.Directory, "bad.json");
        File.WriteAllText(invalid, "{bad");
        await using var session = new PlcSessionService(new DeviceFactory());
        using var vm = new PlcViewModel(session, storage, new AuditLogService(files.Directory));

        Assert.False(await vm.ImportAsync(invalid));
        Assert.Collection(vm.Addresses, row => Assert.Equal(Saved, row.Definition));
        Assert.False(vm.IsAddressDirty);
        vm.Addresses[0].CurrentValue = "99";
        Assert.False(vm.IsAddressDirty);
    }

    [Fact]
    public async Task Dirty_discard_then_invalid_import_keeps_the_preimport_collection()
    {
        using var files = new Files();
        PlcStorageService storage = Seed(files.Directory);
        string invalid = Path.Combine(files.Directory, "bad.json");
        File.WriteAllText(invalid, "{bad");
        await using var session = new PlcSessionService(new DeviceFactory());
        using var vm = new PlcViewModel(session, storage, new AuditLogService(files.Directory));
        var dirty = new PlcAddressRow(new("MW3", "dirty", PlcDataType.Int16));
        vm.Addresses.Add(dirty);
        vm.DirtyDecisionService = new Decision(DirtyDecision.Discard);

        Assert.False(await vm.ImportAsync(invalid));
        Assert.Equal(new[] { Saved, dirty.Definition }, vm.Addresses.Select(x => x.Definition));
        Assert.True(vm.IsAddressDirty);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("write")]
    [InlineData("readback")]
    public async Task Failure_does_not_auto_connect_and_next_manual_connect_creates_new_driver(string failure)
    {
        var factory = new DeviceFactory { FirstFailure = failure };
        await using var session = new PlcSessionService(factory);
        await session.ReplaceAsync(Definition);
        await session.ConnectAsync();

        if (failure == "read") Assert.False((await session.ReadAsync(Saved)).Success);
        else if (failure == "write") Assert.NotNull(await session.WriteAsync(Saved, (short)1));
        else { Assert.Null(await session.WriteAsync(Saved, (short)1)); Assert.False((await session.ReadAsync(Saved)).Success); }

        Assert.False(session.IsConnected);
        Assert.Single(factory.Devices);
        Assert.Equal(1, factory.Devices[0].ConnectCount);
        Assert.True(factory.Devices[0].Disposed);
        Assert.Null(await session.ConnectAsync());
        Assert.True(session.IsConnected);
        Assert.Equal(2, factory.Devices.Count);
        Assert.Equal(1, factory.Devices[1].ConnectCount);
    }

    [Fact]
    public async Task Fault_invalidates_queued_request_before_a_new_driver_is_created()
    {
        var factory = new DeviceFactory { FirstFailure = "read", BlockFirstRead = true };
        await using var session = new PlcSessionService(factory);
        await session.ReplaceAsync(Definition); await session.ConnectAsync();
        Task<PlcReadResult> failing = session.ReadAsync(Saved);
        await factory.Devices[0].ReadStarted.Task;
        Task<PlcReadResult> queued = session.ReadAsync(Saved);
        factory.Devices[0].ReleaseRead.TrySetResult();
        Assert.False((await failing).Success);
        Assert.False((await queued).Success);
        Assert.Equal(1, factory.Devices[0].ReadCount);
        await session.ConnectAsync();
        Assert.Equal(0, factory.Devices[1].ReadCount);
    }

    [Theory]
    [InlineData("{bad json")]
    [InlineData("{\"formatVersion\":99,\"brand\":\"InovanceH5uEasy\",\"addresses\":[]}")]
    [InlineData("{\"formatVersion\":1,\"brand\":\"OmronFins\",\"addresses\":[]}")]
    public void Protected_address_files_export_original_bytes_and_reject_mutation(string content)
    {
        using var files = new Files();
        PlcStorageService storage = new(files.Directory);
        storage.SaveConnection(Definition);
        string addresses = Path.Combine(files.Directory, "addresses.json");
        string connection = Path.Combine(files.Directory, "connection.json");
        byte[] originalConnection = File.ReadAllBytes(connection);
        byte[] original = System.Text.Encoding.UTF8.GetBytes(content);
        File.WriteAllBytes(addresses, original);

        PlcStorageLoadResult result = storage.Load();
        Assert.True(result.IsInconsistent);
        string backup = Path.Combine(files.Directory, "backup.json");
        storage.ExportOrphan(backup);
        Assert.Equal(original, File.ReadAllBytes(backup));
        Assert.Throws<InvalidDataException>(() => storage.SaveConnection(Definition));
        Assert.Throws<InvalidDataException>(() => storage.SaveAddresses(Definition, [Saved]));
        Assert.Throws<InvalidDataException>(() => storage.Import(backup, Definition));
        Assert.Equal(original, File.ReadAllBytes(addresses));
        Assert.Equal(originalConnection, File.ReadAllBytes(connection));
    }

    [Fact]
    public void Corrupt_connection_with_addresses_is_protected_and_exports_original_address_bytes()
    {
        using var files = new Files();
        PlcStorageService storage = Seed(files.Directory);
        string connection = Path.Combine(files.Directory, "connection.json");
        string addresses = Path.Combine(files.Directory, "addresses.json");
        byte[] originalAddresses = File.ReadAllBytes(addresses);
        byte[] corruptConnection = System.Text.Encoding.UTF8.GetBytes("{invalid");
        File.WriteAllBytes(connection, corruptConnection);

        Assert.True(storage.Load().IsInconsistent);
        string backup = Path.Combine(files.Directory, "backup.json");
        storage.ExportOrphan(backup);
        Assert.Equal(originalAddresses, File.ReadAllBytes(backup));
        Assert.Equal(corruptConnection, File.ReadAllBytes(connection));
        Assert.Equal(originalAddresses, File.ReadAllBytes(addresses));
    }

    [Fact]
    public void License_status_maps_empty_success_failure_and_exception_without_exposing_code()
    {
        const string secret = "do-not-log-license";
        Assert.Equal(HslLicenseStatus.NotConfiguredTrial, HslLicenseInitializer.Initialize("", _ => throw new Xunit.Sdk.XunitException("must not invoke")));
        Assert.Equal(HslLicenseStatus.Licensed, HslLicenseInitializer.Initialize(secret, _ => true));
        Assert.Equal(HslLicenseStatus.InvalidTrial, HslLicenseInitializer.Initialize(secret, _ => false));
        Assert.Equal(HslLicenseStatus.InvalidTrial, HslLicenseInitializer.Initialize(secret, _ => throw new InvalidOperationException()));
        using var files = new Files();
        PlcStorageService storage = Seed(files.Directory);
        new AuditLogService(files.Directory).Record("PLC_HSL_LICENSE", HslLicenseStatus.InvalidTrial.ToString(), "status-only");
        Assert.DoesNotContain(secret, string.Join("\n", Directory.EnumerateFiles(files.Directory, "*", SearchOption.AllDirectories).Select(File.ReadAllText)));
        Assert.DoesNotContain(secret, File.ReadAllText(Path.Combine(files.Directory, "connection.json")));
    }

    private static PlcStorageService Seed(string directory)
    {
        var storage = new PlcStorageService(directory);
        storage.SaveConnection(Definition);
        storage.SaveAddresses(Definition, [Saved]);
        return storage;
    }

    private static string WriteImport(PlcStorageService storage, string directory, IReadOnlyList<PlcAddressDefinition> addresses)
    {
        string path = Path.Combine(directory, "import.json");
        storage.Export(path, Definition, addresses);
        return path;
    }

    private sealed class Decision(DirtyDecision value) : IDirtyDecisionService { public Task<DirtyDecision> DecideAsync() => Task.FromResult(value); }

    private sealed class DeviceFactory : IPlcDeviceFactory
    {
        public string? FirstFailure { get; init; }
        public bool BlockFirstRead { get; init; }
        public List<Device> Devices { get; } = [];
        public IPlcDevice Create(PlcConnectionDefinition definition)
        {
            var device = new Device(definition, Devices.Count == 0 ? FirstFailure : null, Devices.Count == 0 && BlockFirstRead);
            Devices.Add(device);
            return device;
        }
    }

    private sealed class Device(PlcConnectionDefinition definition, string? failure, bool blockRead) : IPlcDevice
    {
        public PlcConnectionDefinition Definition => definition;
        public TimeSpan ConnectTimeout => TimeSpan.FromSeconds(3);
        public TimeSpan ReceiveTimeout => TimeSpan.FromSeconds(3);
        public int ConnectCount { get; private set; }
        public int ReadCount { get; private set; }
        public bool Disposed { get; private set; }
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> ConnectAsync() { ConnectCount++; return Task.FromResult<string?>(null); }
        public Task<string?> DisconnectAsync() => Task.FromResult<string?>(null);
        public async Task<PlcReadResult> ReadAsync(PlcAddressDefinition address, PlcReadPhase phase = PlcReadPhase.Read)
        {
            ReadCount++;
            if (blockRead) { ReadStarted.TrySetResult(); await ReleaseRead.Task; }
            return failure is "read" or "readback" ? PlcReadResult.Fail("read failed") : PlcReadResult.Ok((short)1);
        }
        public Task<string?> WriteAsync(PlcAddressDefinition address, object value) => Task.FromResult(failure == "write" ? "write failed" : null);
        public void Dispose() => Disposed = true;
    }

    private sealed class Files : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "visionforge-plc-regression-" + Guid.NewGuid().ToString("N"));
        public Files() => System.IO.Directory.CreateDirectory(Directory);
        public void Dispose() { try { System.IO.Directory.Delete(Directory, true); } catch { } }
    }
}
