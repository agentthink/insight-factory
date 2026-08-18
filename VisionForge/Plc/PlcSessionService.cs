namespace VisionForge.Plc;

/// <summary>独占 PLC 驱动；所有调用都串行，且绝不在 HSL 调用进行时并发释放。</summary>
public sealed class PlcSessionService : IAsyncDisposable, IDisposable
{
    private readonly IPlcDeviceFactory factory;
    private readonly SemaphoreSlim gate = new(1, 1);
    private IPlcDevice? device;
    private PlcConnectionDefinition? definition;
    private long generation;
    private bool connected;
    private bool shuttingDown;
    public PlcSessionService(IPlcDeviceFactory factory) => this.factory = factory;
    public long Generation => Interlocked.Read(ref generation);
    public bool IsConnected => connected;
    public PlcConnectionDefinition? Definition => definition;
    public string CleanupDescription => device is null ? $"PLC：无活动会话; generation={Generation}; phase={(shuttingDown ? "ShuttingDown" : "Disconnected")}" : $"PLC={device.Definition.Brand} {device.Definition.IpAddress}:{device.Definition.Port}; generation={Generation}; phase={(shuttingDown ? "ShuttingDown" : connected ? "Connected" : "Disconnected")}";

    public async Task<string?> ReplaceAsync(PlcConnectionDefinition definition, CancellationToken token = default)
    {
        Interlocked.Increment(ref generation);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { await ClearUnsafeAsync().ConfigureAwait(false); this.definition = definition; device = factory.Create(definition); return null; }
        catch (Exception e) { return e.Message; }
        finally { gate.Release(); }
    }
    public async Task<string?> TestAsync(PlcConnectionDefinition definition, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (shuttingDown) return "应用正在关闭。";
            using IPlcDevice temporary = factory.Create(definition);
            string? error = await temporary.ConnectAsync().ConfigureAwait(false);
            string? closeError = await temporary.DisconnectAsync().ConfigureAwait(false);
            return error ?? closeError;
        }
        catch (Exception e) { return e.Message; }
        finally { gate.Release(); }
    }
    public async Task<string?> ConnectAsync(CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (shuttingDown || definition is null) return "PLC 会话未配置或正在关闭。";
            if (device is null)
            {
                device = factory.Create(definition);
                Interlocked.Increment(ref generation);
            }
            string? error = await device.ConnectAsync().ConfigureAwait(false);
            if (error is null) connected = true; else await FaultUnsafeAsync().ConfigureAwait(false);
            return error;
        }
        finally { gate.Release(); }
    }
    public async Task<string?> DisconnectAsync(CancellationToken token = default)
    {
        Interlocked.Increment(ref generation);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { await ClearUnsafeAsync().ConfigureAwait(false); if (!shuttingDown && definition is not null) device = factory.Create(definition); return null; }
        finally { gate.Release(); }
    }
    public Task<PlcReadResult> ReadAsync(PlcAddressDefinition address, PlcReadPhase phase = PlcReadPhase.Read, CancellationToken token = default) => UseAsync(async d =>
    {
        PlcReadResult result = await d.ReadAsync(address, phase).ConfigureAwait(false); if (!result.Success) await FaultUnsafeAsync().ConfigureAwait(false); return result;
    }, token, PlcReadResult.Fail);
    public Task<string?> WriteAsync(PlcAddressDefinition address, object value, CancellationToken token = default) => UseAsync(async d =>
    {
        string? error = await d.WriteAsync(address, value).ConfigureAwait(false); if (error is not null) await FaultUnsafeAsync().ConfigureAwait(false); return error;
    }, token);
    private async Task<T> UseAsync<T>(Func<IPlcDevice, Task<T>> action, CancellationToken token, Func<string, T>? rejected = null)
    {
        long expected = Generation;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (shuttingDown || !connected || device is null || expected != Generation)
                return rejected is null ? throw new InvalidOperationException("PLC 会话已变更或未连接。") : rejected("PLC 会话已变更或未连接。");
            return await action(device).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
    private async Task<string?> UseAsync(Func<IPlcDevice, Task<string?>> action, CancellationToken token) => await UseAsync(action, token, error => error).ConfigureAwait(false);
    private async Task FaultUnsafeAsync() { await ClearUnsafeAsync().ConfigureAwait(false); Interlocked.Increment(ref generation); }
    private async Task ClearUnsafeAsync()
    {
        IPlcDevice? old = device; device = null; connected = false;
        if (old is null) return;
        try { await old.DisconnectAsync().ConfigureAwait(false); } catch { }
        old.Dispose();
    }
    public async Task ShutdownAsync() { shuttingDown = true; await DisconnectAsync().ConfigureAwait(false); definition = null; }
    public async ValueTask DisposeAsync() { await ShutdownAsync().ConfigureAwait(false); gate.Dispose(); }
    public void Dispose() { if (device is null) gate.Dispose(); }
}
