using System.Text;
using System.Text.Json;
using System.IO;
using VisionForge.Models;

namespace VisionForge.Services;

/// <summary>
/// 操作审计日志：把关键业务动作（检测、配方存取、PLC 周期、清理）以
/// JSON Lines（每行一条 JSON）形式追加到按日期滚动的文件里，便于追溯与合规审查。
/// </summary>
public sealed class AuditLogService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object sync = new();
    private readonly string directory;

    public AuditLogService(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.directory = Path.GetFullPath(directory);
    }

    /// <summary>
    /// 记录一条审计事件。action 为空直接返回 false；写入失败记入应用日志并返回 false。
    /// </summary>
    public bool Record(string action, string outcome, string details)
    {
        if (string.IsNullOrWhiteSpace(action)) return false;
        try
        {
            var entry = new AuditEvent(
                DateTimeOffset.Now,
                action.Trim(),
                string.IsNullOrWhiteSpace(outcome) ? "UNKNOWN" : outcome.Trim(),
                details?.Trim() ?? string.Empty);
            string line = JsonSerializer.Serialize(entry, JsonOptions);
            lock (sync)
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, $"audit-{DateTime.Now:yyyy-MM-dd}.jsonl");
                File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false));
            }
            return true;
        }
        catch (Exception exception)
        {
            ApplicationLogService.Error("操作审计日志写入失败。", exception);
            return false;
        }
    }
}
