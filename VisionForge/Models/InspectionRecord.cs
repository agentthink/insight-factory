using System;
using System.Collections.Generic;

namespace VisionForge.Models;

/// <summary>
/// 一条历史检测记录（内存表示）。
/// 公共字段（时间/批次/结果…）固定；各检测方案特有字段放在 <see cref="ExtraValues"/> 字典里，
/// 键与该方案历史表的列名一致。历史库按方案分表存储，互不污染。
/// </summary>
public sealed class InspectionRecord
{
    public long Id { get; init; }
    public string ProcessorKey { get; init; } = string.Empty;  // 检测方案标识（对应历史表名后缀）
    public DateTimeOffset InspectedAt { get; init; }
    public string BatchNumber { get; init; } = "DEFAULT";
    public string ProductModel { get; init; } = "DEFAULT";
    public string OperatorName { get; init; } = "未填写";
    public string RecipeName { get; init; } = "默认配方";
    public string RecipeVersion { get; init; } = "1.0";
    public string? PlcCycleId { get; init; }
    public string Result { get; init; } = "NG";
    public string JudgementCode { get; init; } = "NO_RESULT";
    public string JudgementReason { get; init; } = string.Empty;
    public double ProcessingTimeMs { get; init; }
    public string? NgImagePath { get; init; }

    /// <summary>
    /// 该检测方案特有的结果字段（键=列名）。值为 DB 中读出的原始类型
    /// （long / double / string），或写入时处理器提供的类型。为 null 表示无额外字段。
    /// </summary>
    public IReadOnlyDictionary<string, object?>? ExtraValues { get; init; }
}

public sealed record InspectionStatistics(
    int Total,
    int Ok,
    int Ng,
    IReadOnlyDictionary<string, int> NgCodeCounts)
{
    public double OkRate => Total == 0 ? 0 : Ok * 100.0 / Total;
}
