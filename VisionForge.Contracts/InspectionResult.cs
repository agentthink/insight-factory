namespace VisionForge.Contracts;

/// <summary>
/// 单次检测的机器可读判定结果（与具体算法解耦）。
/// 公共字段（是否合格 / 判定代码 / 原因 / 耗时）固定；
/// 各检测方案特有的结果字段（如面积、圆度、条码内容）放在 <see cref="ExtraValues"/> 字典里，
/// 键与本方案 <see cref="IVisionProcessor.ResultColumns"/> 中的 Name 一一对应。
/// 这样历史库能对每种方案生成独立列，而非把所有数据塞进一个 JSON 字符串。
/// </summary>
public sealed class InspectionResult
{
    public bool IsOk { get; init; }               // 总判定：本次检测是否合格
    public string JudgementCode { get; init; } = "NO_RESULT";   // 判定代码（机器可读，默认"未执行"）
    public string JudgementReason { get; init; } = "尚未执行检测"; // 判定原因（人工可读说明）
    public double ProcessingTimeMs { get; init; }  // 本次检测处理耗时（毫秒）

    /// <summary>
    /// 结果头条展示值（如解码出的条码内容 "[QR_CODE] ABC123"，或轮廓的
    /// "圆度 0.908 面积 7700px²…"）。界面优先展示此值；为空时回退到通用摘要。
    /// </summary>
    public string? DisplayText { get; init; }

    /// <summary>
    /// 各检测方案特有的结果字段。键必须与本方案 <see cref="IVisionProcessor.ResultColumns"/> 的
    /// Name 一致，值类型与对应列的 <see cref="ProcessorColumnType"/> 匹配
    /// （Text→string，Real→double，Integer→int/long）。主机据此写入该方案历史表的对应列。
    /// 为 null 表示本方案没有额外字段（极少见）。
    /// </summary>
    public IReadOnlyDictionary<string, object?>? ExtraValues { get; init; }
}
