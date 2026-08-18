namespace VisionForge.Models;

/// <summary>
/// 一条操作审计记录（按 JSON Lines 逐行追加写入 *.jsonl 文件）。
/// </summary>
public sealed record AuditEvent(
    DateTimeOffset Timestamp,
    string Action,
    string Outcome,
    string Details);
