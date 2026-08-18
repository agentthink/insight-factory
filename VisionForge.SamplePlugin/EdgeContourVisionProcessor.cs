using System.Diagnostics;
using System.Globalization;
using System.Linq;
using OpenCvSharp;
using VisionForge.Contracts;

namespace VisionForge.SamplePlugin;

/// <summary>
/// 示例插件：基于 Canny 边缘检测的检测流程。
/// 与主程序内置的"轮廓尺寸检测"并列，演示插件化扩展能力——
/// 编译后把本 DLL 放进主程序输出目录的 Plugins/ 文件夹，主界面下拉框即可选择，无需重编译主程序。
/// </summary>
public sealed class EdgeContourVisionProcessor : IVisionProcessor
{
    public string Name => "边缘轮廓检测(示例插件)";
    public string Key => "EdgeContourVisionProcessor";
    public string? Description => "Canny 边缘 → 轮廓提取 → 数量/面积判定，演示插件化扩展能力。";

    // 本方案特有结果字段（比内置轮廓检测少，仅数量与最大面积）
    public IReadOnlyList<ProcessorColumn> ResultColumns => new[]
    {
        new ProcessorColumn("target_count", "目标数量", ProcessorColumnType.Integer),
        new ProcessorColumn("maximum_area", "最大面积px²", ProcessorColumnType.Real)
    };

    public IReadOnlyList<RecipeFieldDefinition> RecipeFields { get; } =
    [
        new("threshold", "Canny高阈值", RecipeFieldType.Integer, "128", 1, 255),
        new("minimum_contour_area", "最小轮廓面积", RecipeFieldType.Real, "100", 0),
        new("expected_count", "期望数量", RecipeFieldType.Integer, "1", 1),
        new("minimum_ok_area", "合格面积下限", RecipeFieldType.Real, "500", 0),
        new("maximum_ok_area", "合格面积上限", RecipeFieldType.Real, "10000", 0),
        new("is_roi_enabled", "启用ROI", RecipeFieldType.Boolean, "false"),
        new("roi_x", "ROI X", RecipeFieldType.Integer, "0", 0),
        new("roi_y", "ROI Y", RecipeFieldType.Integer, "0", 0),
        new("roi_width", "ROI 宽度", RecipeFieldType.Integer, "0", 0),
        new("roi_height", "ROI 高度", RecipeFieldType.Integer, "0", 0)
    ];

    public VisionProcessingResult Process(Mat source, RecipeParameters parameters)
    {
        if (source.Empty())
            throw new ArgumentException("待检测图像为空。", nameof(source));
        parameters.Validate(RecipeFields);
        int threshold = parameters.GetInt32("threshold");
        double minimumContourArea = parameters.GetDouble("minimum_contour_area");
        int expectedCount = parameters.GetInt32("expected_count");
        double minimumOkArea = parameters.GetDouble("minimum_ok_area");
        double maximumOkArea = parameters.GetDouble("maximum_ok_area");
        var stopwatch = Stopwatch.StartNew();

        var gray = new Mat();
        var binary = Mat.Zeros(source.Rows, source.Cols, MatType.CV_8UC1).ToMat();
        var annotated = source.Clone();

        try
        {
            if (source.Channels() == 1) source.CopyTo(gray);
            else Cv2.CvtColor(source, gray, ColorConversionCodes.BGR2GRAY);

            // Canny 边缘检测（示例：以阈值为上限，下限取阈值-40）
            Cv2.Canny(gray, binary, Math.Max(0, threshold - 40), threshold);

            if (parameters.GetBoolean("is_roi_enabled"))
            {
                int rx = parameters.GetInt32("roi_x"), ry = parameters.GetInt32("roi_y");
                int rw = Math.Min(parameters.GetInt32("roi_width"), source.Width - rx);
                int rh = Math.Min(parameters.GetInt32("roi_height"), source.Height - ry);
                if (rw > 0 && rh > 0)
                    Cv2.Rectangle(annotated, new Rect(rx, ry, rw, rh), new Scalar(255, 255, 0), 2);
            }

            Cv2.FindContours(binary, out Point[][] contours, out _,
                RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            var valid = contours
                .Select(c => Cv2.ContourArea(c))
                .Where(area => area >= minimumContourArea)
                .OrderByDescending(a => a)
                .ToArray();

            foreach (Point[] contour in contours)
            {
                if (Cv2.ContourArea(contour) < minimumContourArea) continue;
                Cv2.DrawContours(annotated, new[] { contour }, -1, new Scalar(0, 200, 0), 2);
            }

            bool isOk = valid.Length == expectedCount
                        && (valid.Length == 0 || (valid[0] >= minimumOkArea && valid[0] <= maximumOkArea));
            string code = !isOk
                ? (valid.Length != expectedCount ? "COUNT_NG" : "AREA_NG")
                : "OK";
            string reason = isOk
                ? "边缘轮廓数量与面积均符合当前参数。"
                : (valid.Length != expectedCount
                    ? $"目标数量不符：期望{expectedCount}个，实际{valid.Length}个。"
                    : $"最大目标面积{valid[0]:F0}px²，超出合格范围。");

            double maxArea = valid.Length > 0 ? valid[0] : 0;
            var result = new InspectionResult
            {
                IsOk = isOk,
                JudgementCode = code,
                JudgementReason = reason,
                ProcessingTimeMs = stopwatch.Elapsed.TotalMilliseconds,
                DisplayText = isOk
                    ? string.Format(CultureInfo.InvariantCulture, "边缘轮廓 {0} 个，最大面积 {1:F0}px²", valid.Length, maxArea)
                    : reason,
                ExtraValues = new Dictionary<string, object?>
                {
                    ["target_count"] = valid.Length,
                    ["maximum_area"] = maxArea
                }
            };

            Cv2.PutText(annotated, isOk ? "OK" : "NG", new Point(18, 40),
                HersheyFonts.HersheySimplex, 1.2,
                isOk ? new Scalar(0, 200, 0) : new Scalar(0, 0, 255), 3);

            return new VisionProcessingResult(result, gray, binary, annotated);
        }
        catch
        {
            gray.Dispose();
            binary.Dispose();
            annotated.Dispose();
            throw;
        }
    }
}
