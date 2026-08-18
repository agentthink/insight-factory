using OpenCvSharp;

namespace VisionForge.Contracts;

/// <summary>
/// 视觉处理返回结果：业务判定 + 三张调试/标注图像（灰度 / 二值 / 标注）。
/// 三张 Mat 由调用方在释放检测结果时一并释放。
/// </summary>
public sealed class VisionProcessingResult : IDisposable
{
    public VisionProcessingResult(InspectionResult result, Mat gray, Mat binary, Mat annotated)
    {
        Result = result;
        Gray = gray;        // 灰度图
        Binary = binary;    // 二值化图（前景/背景分割结果）
        Annotated = annotated; // 标注图（叠加轮廓/ROI/中心等可视化）
    }

    public InspectionResult Result { get; }   // 业务判定与度量结果
    public Mat Gray { get; }                  // 灰度图像（只读引用）
    public Mat Binary { get; }                // 二值图像（只读引用）
    public Mat Annotated { get; }             // 标注图像（只读引用）

    // 释放三张 Mat 占用的非托管内存，防止 OpenCV 资源泄漏
    public void Dispose()
    {
        Gray.Dispose();
        Binary.Dispose();
        Annotated.Dispose();
    }
}
