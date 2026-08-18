using VisionForge.Plc;
using VisionForge.Services;
using VisionForge.ViewModels;
using Xunit;

namespace VisionForge.Tests;

public sealed class PlcCompletionTests
{
    private static readonly PlcConnectionDefinition Inovance = new(PlcBrand.InovanceH5uEasy, "127.0.0.1", 502);

    public static IEnumerable<object[]> SupportedValues =>
    [
        [PlcDataType.Bool, "M1", "true", true],
        [PlcDataType.Int16, "MW1", "-32768", short.MinValue],
        [PlcDataType.UInt16, "MW1", "65535", ushort.MaxValue],
        [PlcDataType.Int32, "MW1", "-2147483648", int.MinValue],
        [PlcDataType.UInt32, "MW1", "4294967295", uint.MaxValue],
        [PlcDataType.Float32, "MW1", "1.25", 1.25f],
        [PlcDataType.Float64, "MW1", "1.234567890123", 1.234567890123d]
    ];

    public static IEnumerable<object[]> InvalidValues =>
    [
        [PlcDataType.Bool, "yes"],
        [PlcDataType.Int16, "32768"],
        [PlcDataType.UInt16, "-1"],
        [PlcDataType.Int32, "2147483648"],
        [PlcDataType.UInt32, "-1"],
        [PlcDataType.Float32, "NaN"],
        [PlcDataType.Float64, "Infinity"]
    ];

    [Theory]
    [MemberData(nameof(SupportedValues))]
    public async Task Seven_types_write_once_and_read_back_the_same_typed_value(
        PlcDataType type, string address, string input, object expected)
    {
        using var files = new Files();
        var storage = new PlcStorageService(files.Directory);
        storage.SaveConnection(Inovance);
        var factory = new ValueDeviceFactory();
        await using var session = new PlcSessionService(factory);
        using var vm = new PlcViewModel(session, storage, new AuditLogService(files.Directory));
        await vm.ConnectAsync();
        var row = new PlcAddressRow(new PlcAddressDefinition(address, "value", type));

        row.CurrentValue = "programmatic";
        Assert.Equal(0, factory.Device.WriteCount);
        await vm.WriteCurrentValueAsync(row, input);

        Assert.Equal(1, factory.Device.WriteCount);
        Assert.Equal(1, factory.Device.ReadCount);
        Assert.Equal(expected, factory.Device.LastWritten);
        Assert.Equal(PlcReadPhase.Readback, factory.Device.LastReadPhase);
        Assert.Equal(PlcValidation.FormatValue(expected), row.CurrentValue);
        string audit = string.Join("\n", Directory.EnumerateFiles(files.Directory, "audit-*.jsonl", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Contains("PLC_WRITE", audit);
        Assert.Contains($"target={input}", audit);
        Assert.Contains($"readback={row.CurrentValue}", audit);
    }

    [Theory]
    [MemberData(nameof(InvalidValues))]
    public void Invalid_or_non_finite_values_are_rejected(PlcDataType type, string input) =>
        Assert.ThrowsAny<Exception>(() => PlcValidation.ParseValue(type, input));

    [Fact]
    public async Task Dirty_empty_address_list_requires_a_decision_before_brand_change()
    {
        using var files = new Files();
        var storage = new PlcStorageService(files.Directory);
        storage.SaveConnection(Inovance);
        storage.SaveAddresses(Inovance, [new PlcAddressDefinition("MW1", "saved", PlcDataType.Int16)]);
        await using var session = new PlcSessionService(new ValueDeviceFactory());
        using var vm = new PlcViewModel(session, storage, new AuditLogService(files.Directory));
        vm.Addresses.Clear();
        vm.Brand = PlcBrand.OmronFins;
        vm.PortText = "9600";
        var cancel = new Decision(DirtyDecision.Cancel);
        vm.DirtyDecisionService = cancel;

        await vm.SaveAsync();

        Assert.Equal(1, cancel.CallCount);
        PlcStorageLoadResult unchanged = storage.Load();
        Assert.Equal(PlcBrand.InovanceH5uEasy, unchanged.Connection!.Brand);
        Assert.Single(unchanged.Addresses);
        Assert.True(vm.IsAddressDirty);

        vm.DirtyDecisionService = new Decision(DirtyDecision.Save);
        await vm.SaveAsync();
        PlcStorageLoadResult changed = storage.Load();
        Assert.Equal(PlcBrand.OmronFins, changed.Connection!.Brand);
        Assert.Empty(changed.Addresses);
        Assert.False(vm.IsAddressDirty);
    }

    [Fact]
    public async Task Protected_configuration_can_refresh_after_external_repair_without_connecting()
    {
        using var files = new Files();
        var seed = new PlcStorageService(files.Directory);
        seed.SaveConnection(Inovance);
        seed.SaveAddresses(Inovance, [new PlcAddressDefinition("MW1", "saved", PlcDataType.Int16)]);
        string addressesPath = Path.Combine(files.Directory, "addresses.json");
        byte[] validAddresses = File.ReadAllBytes(addressesPath);
        File.WriteAllText(addressesPath, "{bad");

        var factory = new ValueDeviceFactory();
        await using var session = new PlcSessionService(factory);
        using var vm = new PlcViewModel(session, seed, new AuditLogService(files.Directory));
        Assert.True(vm.IsInconsistent);
        Assert.True(vm.RefreshConfigurationCommand.CanExecute(null));

        File.WriteAllBytes(addressesPath, validAddresses);
        await vm.RefreshConfigurationAsync();

        Assert.False(vm.IsInconsistent);
        Assert.Equal(PlcBrand.InovanceH5uEasy, vm.Brand);
        Assert.Single(vm.Addresses);
        Assert.NotNull(session.Definition);
        Assert.False(session.IsConnected);
        Assert.Equal(0, factory.Device.ConnectCount);
    }

    private sealed class Decision(DirtyDecision value) : IDirtyDecisionService
    {
        public int CallCount { get; private set; }
        public Task<DirtyDecision> DecideAsync() { CallCount++; return Task.FromResult(value); }
    }

    private sealed class ValueDeviceFactory : IPlcDeviceFactory
    {
        public ValueDevice Device { get; private set; } = null!;
        public IPlcDevice Create(PlcConnectionDefinition definition) => Device = new ValueDevice(definition);
    }

    private sealed class ValueDevice(PlcConnectionDefinition definition) : IPlcDevice
    {
        public PlcConnectionDefinition Definition => definition;
        public TimeSpan ConnectTimeout => TimeSpan.FromSeconds(3);
        public TimeSpan ReceiveTimeout => TimeSpan.FromSeconds(3);
        public int ConnectCount { get; private set; }
        public int WriteCount { get; private set; }
        public int ReadCount { get; private set; }
        public object? LastWritten { get; private set; }
        public PlcReadPhase LastReadPhase { get; private set; }
        public Task<string?> ConnectAsync() { ConnectCount++; return Task.FromResult<string?>(null); }
        public Task<string?> DisconnectAsync() => Task.FromResult<string?>(null);
        public Task<PlcReadResult> ReadAsync(PlcAddressDefinition address, PlcReadPhase phase = PlcReadPhase.Read)
        {
            ReadCount++;
            LastReadPhase = phase;
            return Task.FromResult(PlcReadResult.Ok(LastWritten ?? (short)0));
        }
        public Task<string?> WriteAsync(PlcAddressDefinition address, object value)
        {
            WriteCount++;
            LastWritten = value;
            return Task.FromResult<string?>(null);
        }
        public void Dispose() { }
    }

    private sealed class Files : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "visionforge-plc-completion-" + Guid.NewGuid().ToString("N"));
        public Files() => System.IO.Directory.CreateDirectory(Directory);
        public void Dispose() { try { System.IO.Directory.Delete(Directory, true); } catch { } }
    }
}
