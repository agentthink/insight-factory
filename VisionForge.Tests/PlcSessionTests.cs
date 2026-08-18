using VisionForge.Plc;
using Xunit;

namespace VisionForge.Tests;

public sealed class PlcSessionTests
{
    private static readonly PlcConnectionDefinition Definition = new(PlcBrand.InovanceH5uEasy, "127.0.0.1", 502);

    [Fact]
    public async Task Connect_read_write_and_disconnect_are_owned_by_one_device()
    {
        var factory = new FakeFactory();
        await using var session = new PlcSessionService(factory);
        Assert.Null(await session.ReplaceAsync(Definition));
        Assert.Null(await session.ConnectAsync());
        var address = new PlcAddressDefinition("MW1", "value", PlcDataType.Int16);
        Assert.True((await session.ReadAsync(address)).Success);
        Assert.Null(await session.WriteAsync(address, (short)12));
        await session.DisconnectAsync();
        Assert.Contains(factory.Devices, x => x.Disconnected && x.Disposed);
    }

    [Fact]
    public async Task Failed_read_clears_the_session_and_increments_generation()
    {
        var factory = new FakeFactory { ReadError = "offline" };
        await using var session = new PlcSessionService(factory);
        await session.ReplaceAsync(Definition); await session.ConnectAsync();
        long before = session.Generation;
        Assert.False((await session.ReadAsync(new("MW1", "value", PlcDataType.Int16))).Success);
        Assert.False(session.IsConnected); Assert.True(session.Generation > before); Assert.True(factory.Last!.Disposed);
    }

    [Fact]
    public async Task Failed_write_clears_the_session()
    {
        var factory = new FakeFactory { WriteError = "offline" };
        await using var session = new PlcSessionService(factory);
        await session.ReplaceAsync(Definition); await session.ConnectAsync();
        Assert.Equal("offline", await session.WriteAsync(new("MW1", "value", PlcDataType.Int16), (short)1));
        Assert.False(session.IsConnected);
        Assert.True(factory.Last!.Disconnected);
        Assert.True(factory.Last.Disposed);
    }

    private sealed class FakeFactory : IPlcDeviceFactory
    {
        public string? ReadError { get; init; }
        public string? WriteError { get; init; }
        public FakeDevice? Last { get; private set; }
        public List<FakeDevice> Devices { get; } = [];
        public IPlcDevice Create(PlcConnectionDefinition definition) { Last = new FakeDevice(definition, ReadError, WriteError); Devices.Add(Last); return Last; }
    }
    private sealed class FakeDevice(PlcConnectionDefinition definition, string? readError, string? writeError) : IPlcDevice
    {
        public PlcConnectionDefinition Definition => definition; public TimeSpan ConnectTimeout => TimeSpan.FromSeconds(3); public TimeSpan ReceiveTimeout => TimeSpan.FromSeconds(3); public bool Disconnected { get; private set; } public bool Disposed { get; private set; }
        public Task<string?> ConnectAsync() => Task.FromResult<string?>(null); public Task<string?> DisconnectAsync() { Disconnected = true; return Task.FromResult<string?>(null); }
        public Task<PlcReadResult> ReadAsync(PlcAddressDefinition address, PlcReadPhase phase = PlcReadPhase.Read) => Task.FromResult(readError is null ? PlcReadResult.Ok((short)1) : PlcReadResult.Fail(readError));
        public Task<string?> WriteAsync(PlcAddressDefinition address, object value) => Task.FromResult(writeError); public void Dispose() => Disposed = true;
    }
}
