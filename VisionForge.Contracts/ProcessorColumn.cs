namespace VisionForge.Contracts;

/// <summary>
/// 检测方案「自有字段」的 SQLite 列类型。
/// 主机据此在建表时生成对应亲和性（TEXT / REAL / INTEGER），并在 CSV / DataGrid 中透传。
/// </summary>
public enum ProcessorColumnType
{
    Text,     // 文本（STRING / 条码内容 / 格式名）
    Real,     // 浮点（面积、圆度、尺寸、偏移等）
    Integer   // 整数（数量、像素坐标等）
}

/// <summary>
/// 单个检测方案向主机声明的「自有字段」：它会被展开为该方案历史表里的真实列，
/// 而非塞进 JSON 字符串。所有方案共享一套公共列（时间/批次/结果…），
/// 只有 ResultColumns 里声明的字段才是各方案特有的列。
/// </summary>
/// <param name="Name">SQL 列名（snake_case，ASCII 安全），同时作为字典键。</param>
/// <param name="DisplayName">界面/CSV 显示用的中文表头。</param>
/// <param name="Type">列类型（决定 SQL 亲和性与显示格式）。</param>
public sealed record ProcessorColumn(
    string Name,
    string DisplayName,
    ProcessorColumnType Type);
