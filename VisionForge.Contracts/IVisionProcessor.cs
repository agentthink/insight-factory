using OpenCvSharp;

namespace VisionForge.Contracts;

/// <summary>
/// 视觉检测处理器契约。
/// 所有内置与插件检测流程都实现此接口；主程序只通过接口调用，
/// 与具体算法完全解耦，从而支持打包后往 Plugins 目录放入新 DLL 即可扩展。
/// </summary>
public interface IVisionProcessor
{
    /// <summary>检测方式名称，用于主界面下拉框显示（需保证唯一，作为去重键）。</summary>
    string Name { get; }

    /// <summary>
    /// 检测方案标识（ASCII 安全，如 "ContourVisionProcessor"）。
    /// 主机用它与历史表名（inspection_records_{Key}）、配方/结果字典键保持一致。
    /// 应与类名一致，保持唯一且稳定（改名会导致旧表无法对应）。
    /// </summary>
    string Key { get; }

    /// <summary>检测方式说明，用于主界面悬停提示。</summary>
    string? Description { get; }

    /// <summary>
    /// 本方案特有的结果字段声明。每个字段会展开为该方案历史表中的真实列，
    /// 同时也驱动 CSV 表头与历史 DataGrid 的动态列。公共字段（时间/批次/结果…）由主机统一处理，
    /// 不需要在此声明。值与这些列名一一对应，由 <see cref="InspectionResult.ExtraValues"/> 提供。
    /// </summary>
    IReadOnlyList<ProcessorColumn> ResultColumns { get; }

    /// <summary>本方案自有的可编辑配方字段，主程序据此动态生成配方界面。</summary>
    IReadOnlyList<RecipeFieldDefinition> RecipeFields { get; }

    /// <summary>
    /// 对输入图像执行检测，返回业务判定结果与三张调试图（灰度 / 二值 / 标注）。
    /// 实现方需自行释放中间 Mat，仅在返回的 VisionProcessingResult 中保留需要展示的三张图。
    /// 方案特有结果请放入返回的 <see cref="InspectionResult.ExtraValues"/>（键与 ResultColumns 对应）。
    /// </summary>
    VisionProcessingResult Process(Mat source, RecipeParameters parameters);
}
