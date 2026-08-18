using System;
using System.Net;
using System.Text.Json.Serialization;

namespace VisionForge.Models;

public enum CameraBrand { Simulated, Usb, Hikrobot }

/// <summary>相机的持久化定义；端点以品牌为准，不能混用。</summary>
public sealed record CameraDefinition(
    Guid Id,
    string Name,
    CameraBrand Brand,
    int UsbDeviceIndex,
    string? IPv4Address,
    int Port,
    string ProcessorKey,
    string? Notes,
    bool IsBuiltIn = false)
{
    [JsonIgnore]
    public bool IsProcessorAvailable { get; init; } = true;

    [JsonIgnore]
    public string DisplayName => IsProcessorAvailable ? Name : $"{Name}（方案不可用）";

    public static CameraDefinition BuiltInSimulated { get; } = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), "模拟相机", CameraBrand.Simulated,
        0, null, 0, "ContourVisionProcessor", "内置相机", true);

    public CameraDefinition Normalize()
    {
        string name = (Name ?? string.Empty).Trim();
        string? notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
        return Brand switch
        {
            CameraBrand.Usb => this with { Name = name, Notes = notes, IPv4Address = null, Port = 0 },
            CameraBrand.Hikrobot => this with { Name = name, Notes = notes, UsbDeviceIndex = 0, IPv4Address = IPv4Address?.Trim() },
            CameraBrand.Simulated => this with { Name = name, Notes = notes, UsbDeviceIndex = 0, IPv4Address = null, Port = 0 },
            _ => throw new ArgumentOutOfRangeException(nameof(Brand))
        };
    }

    public void Validate(bool userConfiguration)
    {
        if (Id == Guid.Empty) throw new ArgumentException("相机 Id 不能为空。");
        if (string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 80) throw new ArgumentException("相机名称不能为空且不能超过80个字符。");
        if (string.IsNullOrWhiteSpace(ProcessorKey)) throw new ArgumentException("必须绑定检测方案。");
        if ((Notes?.Length ?? 0) > 500) throw new ArgumentException("备注不能超过500个字符。");
        if (userConfiguration && (Brand == CameraBrand.Simulated || IsBuiltIn)) throw new ArgumentException("用户配置不能包含内置模拟相机。");
        if (Brand == CameraBrand.Usb && (UsbDeviceIndex < 0 || IPv4Address is not null || Port != 0)) throw new ArgumentException("USB 相机配置无效。");
        if (Brand == CameraBrand.Hikrobot)
        {
            if (!IPAddress.TryParse(IPv4Address, out IPAddress? ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                throw new ArgumentException("海康相机必须使用 IPv4 地址。");
            if (UsbDeviceIndex != 0 || Port is < 0 or > 65535) throw new ArgumentException("海康相机端点配置无效。");
        }
    }
}
