using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.IO;

namespace VisionForge.Plc;

public sealed class PlcStorageService
{
    private const int FormatVersion = 1;
    private readonly string connectionPath;
    private readonly string addressesPath;
    private readonly Dictionary<string, string?> baselines = new(StringComparer.OrdinalIgnoreCase);
    private bool protectedState;
    public PlcStorageService(string directory)
    {
        Directory.CreateDirectory(directory);
        connectionPath = Path.Combine(directory, "connection.json"); addressesPath = Path.Combine(directory, "addresses.json");
        CleanupTemporaryFiles(directory);
    }
    public bool IsInconsistent => protectedState || (!File.Exists(connectionPath) && File.Exists(addressesPath));
    public PlcStorageLoadResult Load()
    {
        protectedState = false;
        if (IsInconsistent)
        {
            baselines[connectionPath] = null;
            baselines[addressesPath] = Fingerprint(addressesPath);
            return new PlcStorageLoadResult(null, Array.Empty<PlcAddressDefinition>(), true);
        }
        PlcConnectionDefinition? connection;
        try
        {
            connection = File.Exists(connectionPath) ? PlcValidation.NormalizeConnection(JsonSerializer.Deserialize<PlcConnectionDefinition>(File.ReadAllText(connectionPath), JsonOptions) ?? throw new InvalidDataException("连接配置为空。")) : null;
        }
        catch when (File.Exists(addressesPath))
        {
            protectedState = true;
            baselines[connectionPath] = Fingerprint(connectionPath);
            baselines[addressesPath] = Fingerprint(addressesPath);
            return new PlcStorageLoadResult(null, Array.Empty<PlcAddressDefinition>(), true);
        }
        if (!File.Exists(addressesPath)) { baselines[connectionPath] = Fingerprint(connectionPath); baselines[addressesPath] = null; return new PlcStorageLoadResult(connection, Array.Empty<PlcAddressDefinition>(), false); }
        try
        {
            var envelope = JsonSerializer.Deserialize<AddressEnvelope>(File.ReadAllText(addressesPath), JsonOptions) ?? throw new InvalidDataException("地址库为空。");
            if (envelope.FormatVersion != FormatVersion || connection is null || envelope.Brand != connection.Brand) throw new InvalidDataException("PLC 地址库版本或品牌无效。");
            baselines[connectionPath] = Fingerprint(connectionPath); baselines[addressesPath] = Fingerprint(addressesPath);
            return new PlcStorageLoadResult(connection, ValidateAddresses(connection.Brand, envelope.Addresses ?? []), false);
        }
        catch
        {
            protectedState = true;
            baselines[connectionPath] = Fingerprint(connectionPath);
            baselines[addressesPath] = Fingerprint(addressesPath);
            return new PlcStorageLoadResult(null, Array.Empty<PlcAddressDefinition>(), true);
        }
    }
    public void SaveConnection(PlcConnectionDefinition definition)
    {
        if (IsInconsistent) throw new InvalidDataException("存在孤立地址库，请先在应用外修复或移走 addresses.json。");
        AtomicWrite(connectionPath, JsonSerializer.Serialize(PlcValidation.NormalizeConnection(definition), JsonOptions));
    }
    public void SaveAddresses(PlcConnectionDefinition connection, IEnumerable<PlcAddressDefinition> addresses)
    {
        if (IsInconsistent) throw new InvalidDataException("存在孤立地址库，只能原样导出备份，不能覆盖。");
        AtomicWrite(addressesPath, JsonSerializer.Serialize(new AddressEnvelope(FormatVersion, connection.Brand, ValidateAddresses(connection.Brand, addresses)), JsonOptions));
    }
    public void Export(string path, PlcConnectionDefinition connection, IEnumerable<PlcAddressDefinition> addresses)
    {
        if (IsInconsistent) throw new InvalidDataException("PLC 地址库处于保护状态，只能原样导出备份。");
        AtomicWrite(path, JsonSerializer.Serialize(new AddressEnvelope(FormatVersion, connection.Brand, ValidateAddresses(connection.Brand, addresses)), JsonOptions));
    }
    public void ExportOrphan(string path)
    {
        if (!IsInconsistent || !File.Exists(addressesPath)) throw new InvalidOperationException("当前不存在受保护的 PLC 地址库。");
        File.Copy(addressesPath, path, true);
    }
    public IReadOnlyList<PlcAddressDefinition> Import(string path, PlcConnectionDefinition connection)
    {
        if (IsInconsistent) throw new InvalidDataException("PLC 地址库处于保护状态，不能导入。");
        var envelope = JsonSerializer.Deserialize<AddressEnvelope>(File.ReadAllText(path), JsonOptions) ?? throw new InvalidDataException("导入文件为空。");
        if (envelope.FormatVersion != FormatVersion || envelope.Brand != connection.Brand) throw new InvalidDataException("导入地址库与当前 PLC 品牌不一致。");
        return ValidateAddresses(connection.Brand, envelope.Addresses ?? []);
    }
    private static IReadOnlyList<PlcAddressDefinition> ValidateAddresses(PlcBrand brand, IEnumerable<PlcAddressDefinition> source)
    {
        var list = source.Select(x => PlcValidation.NormalizeAddress(brand, x)).ToArray();
        if (list.GroupBy(x => x.Address, StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1) || list.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1)) throw new InvalidDataException("PLC 地址和名称必须不区分大小写唯一。");
        return list;
    }
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };
    private void AtomicWrite(string path, string content)
    {
        string full = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temp = full + ".visionforge-plc-" + Guid.NewGuid().ToString("N") + ".tmp";
        string mutexName = "VisionForge.PLC." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)));
        using var mutex = new Mutex(false, mutexName); bool owned = false;
        try { try { owned = mutex.WaitOne(); } catch (AbandonedMutexException) { owned = true; } if (baselines.TryGetValue(full, out string? baseline) && baseline != Fingerprint(full)) throw new IOException("PLC 配置已被其他实例修改，请刷新后再保存。"); File.WriteAllText(temp, content, new UTF8Encoding(false)); if (File.Exists(full)) File.Replace(temp, full, null); else File.Move(temp, full); baselines[full] = Fingerprint(full); }
        finally { if (File.Exists(temp)) File.Delete(temp); if (owned) mutex.ReleaseMutex(); }
    }
    private static void CleanupTemporaryFiles(string directory) { foreach (string file in Directory.EnumerateFiles(directory, "*.visionforge-plc-*.tmp")) File.Delete(file); }
    private static string? Fingerprint(string path) => File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : null;
    private sealed record AddressEnvelope(int FormatVersion, PlcBrand Brand, IReadOnlyList<PlcAddressDefinition>? Addresses);
}

public sealed record PlcStorageLoadResult(PlcConnectionDefinition? Connection, IReadOnlyList<PlcAddressDefinition> Addresses, bool IsInconsistent);
