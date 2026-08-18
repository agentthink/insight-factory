using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace VisionForge.Plc;

public enum PlcBrand { InovanceH5uEasy, OmronFins }
public enum PlcDataType { Bool, Int16, UInt16, Int32, UInt32, Float32, Float64 }
public enum PlcReadPhase { Read, Readback }
public enum PlcConnectionState { Unconfigured, Disconnected, Connecting, Connected, Operating, Faulted, ShuttingDown }
public enum HslLicenseStatus { Licensed, NotConfiguredTrial, InvalidTrial }

public sealed record PlcConnectionDefinition(PlcBrand Brand, string IpAddress, int Port);
public sealed record PlcAddressDefinition(string Address, string Name, PlcDataType DataType);
public sealed record PlcReadResult(bool Success, object? Value, string? Error)
{
    public static PlcReadResult Fail(string error) => new(false, null, error);
    public static PlcReadResult Ok(object value) => new(true, value, null);
}

public static class PlcValidation
{
    private static readonly Regex InovanceWord = new("^MW[0-9]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex InovanceBit = new("^(M[0-9]+|MW[0-9]+\\.(?:[0-9]|1[0-5]))$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex OmronWord = new("^D[0-9]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex OmronBit = new("^D[0-9]+\\.(?:[0-9]|1[0-5])$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static PlcConnectionDefinition NormalizeConnection(PlcConnectionDefinition definition)
    {
        string ip = definition.IpAddress?.Trim() ?? string.Empty;
        if (!IPAddress.TryParse(ip, out IPAddress? address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new ArgumentException("PLC IP 必须是有效的 IPv4 地址。", nameof(definition));
        if (definition.Port is < 1 or > 65535) throw new ArgumentException("PLC 端口必须在 1～65535 之间。", nameof(definition));
        return definition with { IpAddress = ip };
    }

    public static PlcAddressDefinition NormalizeAddress(PlcBrand brand, PlcAddressDefinition definition)
    {
        string address = definition.Address?.Trim().ToUpperInvariant() ?? string.Empty;
        string name = definition.Name?.Trim() ?? string.Empty;
        if (address.Length == 0 || name.Length == 0) throw new ArgumentException("PLC 地址和名称不能为空。");
        bool bit = brand == PlcBrand.InovanceH5uEasy ? InovanceBit.IsMatch(address) : OmronBit.IsMatch(address);
        bool word = brand == PlcBrand.InovanceH5uEasy ? InovanceWord.IsMatch(address) : OmronWord.IsMatch(address);
        if (!bit && !word) throw new ArgumentException($"地址 {address} 不属于当前 PLC 支持的保守地址范围。");
        if ((definition.DataType == PlcDataType.Bool) != bit) throw new ArgumentException("Bool 必须使用位地址；数值类型必须使用字地址。");
        return new PlcAddressDefinition(address, name, definition.DataType);
    }

    public static object ParseValue(PlcDataType type, string text) => type switch
    {
        PlcDataType.Bool => text.Trim().ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => throw new FormatException("Bool 只接受 true/false 或 1/0。") },
        PlcDataType.Int16 => short.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture),
        PlcDataType.UInt16 => ushort.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture),
        PlcDataType.Int32 => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture),
        PlcDataType.UInt32 => uint.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture),
        PlcDataType.Float32 => ParseFiniteSingle(text),
        PlcDataType.Float64 => ParseFiniteDouble(text),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static float ParseFiniteSingle(string text)
    {
        float value = float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        return float.IsFinite(value) ? value : throw new FormatException("Float32 必须是有限数值。");
    }

    private static double ParseFiniteDouble(string text)
    {
        double value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        return double.IsFinite(value) ? value : throw new FormatException("Float64 必须是有限数值。");
    }

    public static string FormatValue(object? value) => value switch
    {
        null => string.Empty,
        float x => x.ToString("R", CultureInfo.InvariantCulture),
        double x => x.ToString("R", CultureInfo.InvariantCulture),
        IFormattable x => x.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
