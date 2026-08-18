using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using VisionForge.Models;

namespace VisionForge.Services;

/// <summary>用户相机配置库；内置模拟相机不写入文件。</summary>
public sealed class CameraConfigurationService
{
    private const int FormatVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };
    private readonly string path;
    private readonly object gate = new();
    private List<CameraDefinition> cameras = [];
    private string? baseline;
    private bool saveAllowed = true;

    public CameraConfigurationService(string? configurationPath = null)
    {
        path = configurationPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisionForge", "Cameras", "cameras.json");
    }

    public IReadOnlyList<CameraDefinition> Load()
    {
        lock (gate)
        {
            if (!File.Exists(path)) { cameras = []; baseline = null; saveAllowed = true; return All(); }
            try
            {
                baseline = File.ReadAllText(path);
                CameraFile file = JsonSerializer.Deserialize<CameraFile>(baseline, JsonOptions) ?? throw new InvalidDataException("配置文件为空。");
                if (file.FormatVersion != FormatVersion) throw new InvalidDataException("不支持的相机配置版本。");
                cameras = file.Cameras ?? [];
                ValidateAll(cameras);
                saveAllowed = true;
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or ArgumentException)
            {
                cameras = []; saveAllowed = false;
                throw new InvalidDataException($"相机配置读取失败，原文件已保留且禁止覆盖：{ex.Message}", ex);
            }
            return All();
        }
    }

    public IReadOnlyList<CameraDefinition> Add(CameraDefinition definition) => Change(list => { list.Add(Prepare(definition, true)); return list; });
    public IReadOnlyList<CameraDefinition> Update(CameraDefinition definition) => Change(list =>
    {
        int index = list.FindIndex(x => x.Id == definition.Id);
        if (index < 0) throw new KeyNotFoundException("要修改的相机不存在。");
        if (list[index].Brand != definition.Brand) throw new ArgumentException("修改相机时不能变更品牌。");
        list[index] = Prepare(definition, true); return list;
    });

    private IReadOnlyList<CameraDefinition> Change(Func<List<CameraDefinition>, List<CameraDefinition>> change)
    {
        lock (gate)
        {
            if (!saveAllowed) throw new InvalidOperationException("相机配置损坏，修复或删除原文件后才能保存。");
            using var mutex = new Mutex(false, MutexName(path));
            bool ownsMutex = false;
            try
            {
                mutex.WaitOne();
                ownsMutex = true;
            }
            catch (AbandonedMutexException)
            {
                // 前一进程意外结束时，.NET 已将互斥量所有权交给当前线程；仍须复核磁盘基线。
                ownsMutex = true;
                ApplicationLogService.Error("检测到废弃的相机配置互斥量，正在复核配置文件后继续保存。");
            }
            try
            {
                string? disk = File.Exists(path) ? File.ReadAllText(path) : null;
                if (!string.Equals(disk, baseline, StringComparison.Ordinal)) throw new InvalidOperationException("相机配置已被另一实例修改，请刷新后重试。");
                List<CameraDefinition> next = change([.. cameras]); ValidateAll(next);
                WriteAtomically(new CameraFile(FormatVersion, next)); cameras = next; baseline = File.ReadAllText(path); return All();
            }
            finally { if (ownsMutex) mutex.ReleaseMutex(); }
        }
    }

    private CameraDefinition Prepare(CameraDefinition value, bool user) { value = value.Normalize(); value.Validate(user); return value; }
    private IReadOnlyList<CameraDefinition> All() => [CameraDefinition.BuiltInSimulated, .. cameras];
    private static void ValidateAll(IEnumerable<CameraDefinition> items)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var ids = new HashSet<Guid>(); var ips = new HashSet<string>(StringComparer.Ordinal); var usb = new HashSet<int>();
        foreach (CameraDefinition camera in items) { camera.Validate(true); if (!names.Add(camera.Name.Trim()) || !ids.Add(camera.Id)) throw new ArgumentException("相机名称或 Id 重复。"); if (camera.Brand == CameraBrand.Hikrobot && !ips.Add(camera.IPv4Address!)) throw new ArgumentException("海康 IPv4 地址重复。"); if (camera.Brand == CameraBrand.Usb && !usb.Add(camera.UsbDeviceIndex)) throw new ArgumentException("USB 设备编号重复。"); }
    }
    private void WriteAtomically(CameraFile file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); string temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try { File.WriteAllText(temp, JsonSerializer.Serialize(file, JsonOptions)); if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path); } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static string MutexName(string filePath) => "Local\\VisionForge.CameraConfig." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(filePath).ToUpperInvariant())));
    private sealed record CameraFile(int FormatVersion, List<CameraDefinition>? Cameras);
}
