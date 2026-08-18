namespace VisionForge.Models;

/// <summary>单项自检结果。</summary>
public sealed record DiagnosticCheck(
    string Name,
    bool Passed,
    string Message);

/// <summary>一次系统自检的完整报告。</summary>
public sealed record SystemDiagnosticReport(
    DateTimeOffset CheckedAt,
    IReadOnlyList<DiagnosticCheck> Checks)
{
    /// <summary>全部检查项通过才算通过（且至少有一项检查）。</summary>
    public bool Passed => Checks.Count > 0 && Checks.All(x => x.Passed);

    /// <summary>把各检查项拼成可读的多行文本，供 MessageBox / 文本框展示。</summary>
    public string ToDisplayText() => string.Join(
        Environment.NewLine,
        Checks.Select(x => $"{(x.Passed ? "通过" : "失败")}｜{x.Name}：{x.Message}"));
}
