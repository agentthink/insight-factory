namespace VisionForge.Plc;

public interface IPlcDevice : IDisposable
{
    PlcConnectionDefinition Definition { get; }
    TimeSpan ConnectTimeout { get; }
    TimeSpan ReceiveTimeout { get; }
    Task<string?> ConnectAsync();
    Task<string?> DisconnectAsync();
    Task<PlcReadResult> ReadAsync(PlcAddressDefinition address, PlcReadPhase phase = PlcReadPhase.Read);
    Task<string?> WriteAsync(PlcAddressDefinition address, object value);
}

public interface IPlcDeviceFactory { IPlcDevice Create(PlcConnectionDefinition definition); }
