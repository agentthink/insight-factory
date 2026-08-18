using HslCommunication.Profinet.Inovance;
using HslCommunication.Profinet.Omron;

namespace VisionForge.Plc;

/// <summary>HSL 的唯一适配层。授权码刻意保留为空，不从任何参考项目复制。</summary>
public sealed class HslPlcDeviceFactory : IPlcDeviceFactory
{
    internal const string AuthorizationCode = "";
    private static readonly HslLicenseStatus licenseStatus = HslLicenseInitializer.Initialize(
        AuthorizationCode,
        HslCommunication.Authorization.SetAuthorizationCode);
    public static HslLicenseStatus LicenseStatus => licenseStatus;

    public HslPlcDeviceFactory() { }

    public IPlcDevice Create(PlcConnectionDefinition definition) => new HslPlcDevice(definition);

    private sealed class HslPlcDevice : IPlcDevice
    {
        private readonly dynamic device;
        public HslPlcDevice(PlcConnectionDefinition definition)
        {
            Definition = PlcValidation.NormalizeConnection(definition);
            device = Definition.Brand == PlcBrand.InovanceH5uEasy
                ? new InovanceTcpNet(InovanceSeries.H5U, Definition.IpAddress, Definition.Port, (byte)1)
                : new OmronFinsNet(Definition.IpAddress, Definition.Port);
            device.ConnectTimeOut = 3000;
            device.ReceiveTimeOut = 3000;
        }
        public PlcConnectionDefinition Definition { get; }
        public TimeSpan ConnectTimeout => TimeSpan.FromSeconds(3);
        public TimeSpan ReceiveTimeout => TimeSpan.FromSeconds(3);
        public async Task<string?> ConnectAsync() => await Task.Run(() => Try("connect", null, () => Error("connect", null, device.ConnectServer())));
        public async Task<string?> DisconnectAsync() => await Task.Run(() => Try("disconnect", null, () => Error("disconnect", null, device.ConnectClose())));
        public Task<PlcReadResult> ReadAsync(PlcAddressDefinition address, PlcReadPhase phase = PlcReadPhase.Read) => Task.Run(() => Read(address, phase));
        public Task<string?> WriteAsync(PlcAddressDefinition address, object value) => Task.Run(() => Write(address, value));
        private PlcReadResult Read(PlcAddressDefinition item, PlcReadPhase phase)
        {
            string phaseName = phase == PlcReadPhase.Readback ? "readback" : "read";
            try
            {
                dynamic result = item.DataType switch
                {
                    PlcDataType.Bool => device.ReadBool(item.Address), PlcDataType.Int16 => device.ReadInt16(item.Address),
                    PlcDataType.UInt16 => device.ReadUInt16(item.Address), PlcDataType.Int32 => device.ReadInt32(item.Address),
                    PlcDataType.UInt32 => device.ReadUInt32(item.Address), PlcDataType.Float32 => device.ReadFloat(item.Address),
                    PlcDataType.Float64 => device.ReadDouble(item.Address), _ => throw new ArgumentOutOfRangeException()
                };
                return result.IsSuccess ? PlcReadResult.Ok(result.Content) : PlcReadResult.Fail(Error(phaseName, item, result)!);
            }
            catch (Exception exception) { return PlcReadResult.Fail(ExceptionError(phaseName, item, exception)); }
        }
        private string? Write(PlcAddressDefinition item, object value)
        {
            try
            {
                dynamic result = item.DataType switch
                {
                    PlcDataType.Bool => device.Write(item.Address, (bool)value), PlcDataType.Int16 => device.Write(item.Address, (short)value),
                    PlcDataType.UInt16 => device.Write(item.Address, (ushort)value), PlcDataType.Int32 => device.Write(item.Address, (int)value),
                    PlcDataType.UInt32 => device.Write(item.Address, (uint)value), PlcDataType.Float32 => device.Write(item.Address, (float)value),
                    PlcDataType.Float64 => device.Write(item.Address, (double)value), _ => throw new ArgumentOutOfRangeException()
                };
                return Error("write", item, result);
            }
            catch (Exception exception) { return ExceptionError("write", item, exception); }
        }
        private string? Try(string phase, PlcAddressDefinition? item, Func<string?> action) { try { return action(); } catch (Exception exception) { return ExceptionError(phase, item, exception); } }
        private string? Error(string phase, PlcAddressDefinition? item, dynamic result) => result.IsSuccess ? null :
            $"brand={Definition.Brand}; ip={Definition.IpAddress}; port={Definition.Port}; address={item?.Address ?? "-"}; type={item?.DataType.ToString() ?? "-"}; phase={phase}; hsl={result.Message}";
        private string ExceptionError(string phase, PlcAddressDefinition? item, Exception exception) =>
            $"brand={Definition.Brand}; ip={Definition.IpAddress}; port={Definition.Port}; address={item?.Address ?? "-"}; type={item?.DataType.ToString() ?? "-"}; phase={phase}; hsl={exception.Message}";
        public void Dispose() => device?.Dispose();
    }
}

/// <summary>只在程序集初始化时判定一次授权状态；测试可注入委托而无需商业授权码。</summary>
public static class HslLicenseInitializer
{
    public static HslLicenseStatus Initialize(string authorizationCode, Func<string, bool> setAuthorizationCode)
    {
        if (string.IsNullOrWhiteSpace(authorizationCode)) return HslLicenseStatus.NotConfiguredTrial;
        try { return setAuthorizationCode(authorizationCode) ? HslLicenseStatus.Licensed : HslLicenseStatus.InvalidTrial; }
        catch { return HslLicenseStatus.InvalidTrial; }
    }
}
