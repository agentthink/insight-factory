using System.Diagnostics;
using System.Globalization;
using VisionForge.Contracts;
using OpenCvSharp;

namespace VisionForge.Vision;

/// <summary>
/// 内置视觉检测处理器（同时作为第一个"插件"示例）：
/// 灰度→去噪→ROI阈值分割→形态学→轮廓提取→多维规格判定。
/// 实现 IVisionProcessor 后，既随主程序编译内置，也可被插件框架统一管理。
/// </summary>
public sealed class ContourVisionProcessor : IVisionProcessor
{
    public string Name => "轮廓尺寸检测";
    public string Key => "ContourVisionProcessor";
    public string? Description => "灰度→阈值→形态学→轮廓→数量/面积/圆度/尺寸/长宽比/位置多维判定。";

    // 本方案特有结果字段：展开为历史表 inspection_records_ContourVisionProcessor 的真实列
    public IReadOnlyList<ProcessorColumn> ResultColumns => new[]
    {
        new ProcessorColumn("target_count", "目标数量", ProcessorColumnType.Integer),
        new ProcessorColumn("maximum_area", "最大面积px²", ProcessorColumnType.Real),
        new ProcessorColumn("circularity", "圆度", ProcessorColumnType.Real),
        new ProcessorColumn("center_x", "中心X", ProcessorColumnType.Integer),
        new ProcessorColumn("center_y", "中心Y", ProcessorColumnType.Integer),
        new ProcessorColumn("width", "宽度px", ProcessorColumnType.Integer),
        new ProcessorColumn("height", "高度px", ProcessorColumnType.Integer),
        new ProcessorColumn("aspect_ratio", "长宽比", ProcessorColumnType.Real),
        new ProcessorColumn("center_offset", "中心偏移px", ProcessorColumnType.Real),
        new ProcessorColumn("pixel_size_mm", "像素当量mm/px", ProcessorColumnType.Real),
        new ProcessorColumn("area_mm2", "面积mm²", ProcessorColumnType.Real),
        new ProcessorColumn("width_mm", "宽度mm", ProcessorColumnType.Real),
        new ProcessorColumn("height_mm", "高度mm", ProcessorColumnType.Real)
    };

    public IReadOnlyList<RecipeFieldDefinition> RecipeFields { get; } =
    [
        new("threshold", "阈值(0-255)", RecipeFieldType.Integer, "128", 0, 255),
        new("minimum_contour_area", "最小轮廓面积", RecipeFieldType.Real, "100", 0),
        new("minimum_circularity", "最小圆度(0-1)", RecipeFieldType.Real, "0.8", 0, 1),
        new("expected_count", "期望数量", RecipeFieldType.Integer, "1", 1),
        new("minimum_ok_area", "合格面积下限", RecipeFieldType.Real, "500", 0),
        new("maximum_ok_area", "合格面积上限", RecipeFieldType.Real, "10000", 0),
        new("is_roi_enabled", "启用ROI", RecipeFieldType.Boolean, "false"),
        new("roi_x", "ROI X", RecipeFieldType.Integer, "0", 0),
        new("roi_y", "ROI Y", RecipeFieldType.Integer, "0", 0),
        new("roi_width", "ROI 宽度", RecipeFieldType.Integer, "0", 0),
        new("roi_height", "ROI 高度", RecipeFieldType.Integer, "0", 0),
        new("minimum_width", "最小宽度", RecipeFieldType.Integer, "0", 0),
        new("maximum_width", "最大宽度", RecipeFieldType.Integer, "100000", 0),
        new("minimum_height", "最小高度", RecipeFieldType.Integer, "0", 0),
        new("maximum_height", "最大高度", RecipeFieldType.Integer, "100000", 0),
        new("minimum_aspect_ratio", "最小长宽比", RecipeFieldType.Real, "0", 0),
        new("maximum_aspect_ratio", "最大长宽比", RecipeFieldType.Real, "100000", 0),
        new("expected_center_x", "期望中心X(-1禁用)", RecipeFieldType.Integer, "-1", -1),
        new("expected_center_y", "期望中心Y(-1禁用)", RecipeFieldType.Integer, "-1", -1),
        new("center_tolerance", "中心容差(px)", RecipeFieldType.Integer, "0", 0),
        new("is_dark_object", "深色目标(反向二值)", RecipeFieldType.Boolean, "true"),
        new("use_adaptive_threshold", "自适应阈值", RecipeFieldType.Boolean, "false"),
        new("adaptive_block_size", "自适应窗口(奇数≥3)", RecipeFieldType.Integer, "31", 3),
        new("adaptive_constant", "自适应常数", RecipeFieldType.Real, "5"),
        new("pixel_size_mm", "像素当量 mm/px", RecipeFieldType.Real, "0", 0)
    ];

    public VisionProcessingResult Process(Mat source, RecipeParameters parameters)
    {
        // 1. 入参校验
        if (source.Empty())
            throw new ArgumentException("待检测图像为空。", nameof(source));

        parameters.Validate(RecipeFields);
        ContourRecipe recipe = ContourRecipe.From(parameters);
        var stopwatch = Stopwatch.StartNew();

        // 初始化中间图像
        var gray = new Mat();
        var binary = Mat.Zeros(source.Rows, source.Cols, MatType.CV_8UC1).ToMat();
        var annotated = source.Clone(); // 用于标注的可视化图像

        try
        {
            // 2. 灰度化 + 高斯模糊降噪（5×5 核）
            if (source.Channels() == 1)
                source.CopyTo(gray);
            else
                Cv2.CvtColor(source, gray, ColorConversionCodes.BGR2GRAY);

            Cv2.GaussianBlur(gray, gray, new Size(5, 5), 0);

            // 3. ROI 阈值分割 + 形态学处理
            Rect region = CreateProcessingRegion(source, recipe);
            using (var grayRegion = new Mat(gray, region))           // ROI 灰度视图
            using (var binaryRegion = new Mat(binary, region))       // ROI 二值视图
            using (var temporaryBinary = new Mat())
            using (Mat kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(3, 3)))
            {
                // 暗目标→反二值化，亮目标→正向二值化
                ThresholdTypes thresholdType = recipe.IsDarkObject
                    ? ThresholdTypes.BinaryInv
                    : ThresholdTypes.Binary;
                if (recipe.UseAdaptiveThreshold)
                {
                    // 自适应阈值：适合光照不均场景
                    Cv2.AdaptiveThreshold(grayRegion, temporaryBinary, 255,
                        AdaptiveThresholdTypes.GaussianC, thresholdType,
                        recipe.AdaptiveBlockSize, recipe.AdaptiveConstant);
                }
                else
                {
                    // 固定全局阈值
                    Cv2.Threshold(grayRegion, temporaryBinary, recipe.Threshold, 255,
                        thresholdType);
                }
                // 开运算去噪点 → 闭运算补孔洞（3×3 椭圆核）
                Cv2.MorphologyEx(temporaryBinary, temporaryBinary, MorphTypes.Open, kernel);
                Cv2.MorphologyEx(temporaryBinary, temporaryBinary, MorphTypes.Close, kernel);
                temporaryBinary.CopyTo(binaryRegion);
            }

            // 启用 ROI 时画黄色矩形标注
            if (recipe.IsRoiEnabled)
                Cv2.Rectangle(annotated, region, new Scalar(255, 255, 0), 2);

            // 4. 查找外轮廓，按面积过滤噪点并降序排列
            Cv2.FindContours(binary, out Point[][] contours, out _,
                RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            var valid = contours
                .Select(CreateMeasurement)                               // 计算几何特征
                .Where(x => x.Area >= recipe.MinimumContourArea)     // 去除面积过小的噪点
                .OrderByDescending(x => x.Area)                          // 按面积降序
                .ToArray();

            // 5. 在标注图上绘制：绿色轮廓、橙色外接矩形、红色十字中心
            foreach (ContourMeasurement measurement in valid)
            {
                Cv2.DrawContours(annotated, new[] { measurement.Contour }, -1,
                    new Scalar(0, 200, 0), 2);
                Cv2.Rectangle(annotated, measurement.Bounds, new Scalar(255, 120, 0), 2);
                Cv2.DrawMarker(annotated, measurement.Center, new Scalar(0, 0, 255),
                    MarkerTypes.Cross, 18, 2);
            }

            // 6. 多维规格判定，生成 OK/NG 结果
            InspectionResult result = BuildResult(valid, recipe, stopwatch.Elapsed.TotalMilliseconds);
            Scalar color = result.IsOk ? new Scalar(0, 200, 0) : new Scalar(0, 0, 255);
            Cv2.PutText(annotated, result.IsOk ? "OK" : "NG", new Point(18, 40),
                HersheyFonts.HersheySimplex, 1.2, color, 3);

            return new VisionProcessingResult(result, gray, binary, annotated);
        }
        catch
        {
            // 异常时释放中间 Mat，防止内存泄漏
            gray.Dispose();
            binary.Dispose();
            annotated.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 获取处理区域：未启用 ROI 则返回全图，启用则校验越界后返回指定矩形
    /// </summary>
    private static Rect CreateProcessingRegion(Mat source, ContourRecipe parameters)
    {
        if (!parameters.IsRoiEnabled) return new Rect(0, 0, source.Width, source.Height);

        // long 类型避免大坐标加法溢出
        long right = (long)parameters.RoiX + parameters.RoiWidth; // 右边界的 X 坐标
        long bottom = (long)parameters.RoiY + parameters.RoiHeight; // 下边界的 Y 坐标

        // 检查右下角是否超出图像尺寸
        if (right > source.Width || bottom > source.Height)
            throw new ArgumentException(
                $"ROI({parameters.RoiX},{parameters.RoiY},{parameters.RoiWidth},{parameters.RoiHeight})" +
                $"超出图像范围{source.Width}×{source.Height}。 ");

        return new Rect(parameters.RoiX, parameters.RoiY, parameters.RoiWidth, parameters.RoiHeight);
    }

    /// <summary>
    /// 计算单个轮廓的几何特征：面积、圆度、外接矩形、质心
    /// </summary>
    private static ContourMeasurement CreateMeasurement(Point[] contour)
    {
        double area = Cv2.ContourArea(contour);
        double perimeter = Cv2.ArcLength(contour, true);

        // 圆度 = 4π × 面积 / 周长²，正圆 = 1.0，越不规则值越小
        double circularity = perimeter <= double.Epsilon
            ? 0
            : 4 * Math.PI * area / (perimeter * perimeter);

        Rect bounds = Cv2.BoundingRect(contour);

        // 质心：通过图像矩计算；退化时回退到外接矩形中心
        Moments moments = Cv2.Moments(contour);
        Point center = Math.Abs(moments.M00) <= double.Epsilon
            ? new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)
            : new Point((int)(moments.M10 / moments.M00), (int)(moments.M01 / moments.M00));

        return new ContourMeasurement(contour, area, circularity, bounds, center);
    }

    /// <summary>
    /// 按优先级逐项判定：数量→空目标→面积→圆度→尺寸→长宽比→位置，命中即返回对应 NG 码
    /// </summary>
    private static InspectionResult BuildResult(
        IReadOnlyList<ContourMeasurement> valid,
        ContourRecipe parameters,
        double elapsedMs)
    {
        ContourMeasurement? largest = valid.Count > 0 ? valid[0] : null;

        // 数量判定
        if (valid.Count != parameters.ExpectedCount)
            return Create(false, "COUNT_NG",
                $"目标数量不符：期望{parameters.ExpectedCount}个，实际{valid.Count}个。",
                valid.Count, largest, elapsedMs, parameters);

        // 空目标兜底
        if (largest is null)
            return Create(false, "NO_TARGET", "没有找到有效目标。", 0, null, elapsedMs, parameters);

        // 面积判定
        if (largest.Area < parameters.MinimumOkArea || largest.Area > parameters.MaximumOkArea)
            return Create(false, "AREA_NG",
                $"最大目标面积{largest.Area:F0}px²，超出合格范围。",
                valid.Count, largest, elapsedMs, parameters);

        // 圆度判定
        if (largest.Circularity < parameters.MinimumCircularity)
            return Create(false, "CIRCULARITY_NG",
                $"目标圆度{largest.Circularity:F3}，低于下限{parameters.MinimumCircularity:F3}。",
                valid.Count, largest, elapsedMs, parameters);

        // 尺寸（宽 × 高）判定
        if (largest.Bounds.Width < parameters.MinimumWidth || largest.Bounds.Width > parameters.MaximumWidth ||
            largest.Bounds.Height < parameters.MinimumHeight || largest.Bounds.Height > parameters.MaximumHeight)
            return Create(false, "SIZE_NG",
                $"目标尺寸{largest.Bounds.Width}×{largest.Bounds.Height}px，超出宽高合格范围。",
                valid.Count, largest, elapsedMs, parameters);

        // 长宽比判定（防止除零）
        double aspectRatio = largest.Bounds.Height == 0
            ? 0
            : (double)largest.Bounds.Width / largest.Bounds.Height;
        if (aspectRatio < parameters.MinimumAspectRatio || aspectRatio > parameters.MaximumAspectRatio)
            return Create(false, "ASPECT_RATIO_NG",
                $"目标长宽比{aspectRatio:F3}，超出范围" +
                $"{parameters.MinimumAspectRatio:F3}～{parameters.MaximumAspectRatio:F3}。",
                valid.Count, largest, elapsedMs, parameters);

        // 位置偏移判定（可选开关）
        if (parameters.IsCenterCheckEnabled)
        {
            double offset = Math.Sqrt(
                Math.Pow(largest.Center.X - parameters.ExpectedCenterX, 2) +
                Math.Pow(largest.Center.Y - parameters.ExpectedCenterY, 2));
            if (offset > parameters.CenterTolerance)
                return Create(false, "POSITION_NG",
                    $"目标中心偏移{offset:F1}px，超过容差{parameters.CenterTolerance}px。",
                    valid.Count, largest, elapsedMs, parameters);
        }

        // 全部通过
        return Create(true, "OK", "目标数量、面积、圆度、尺寸、长宽比和位置均符合当前参数。",
            valid.Count, largest, elapsedMs, parameters);
    }

    /// <summary>
    /// 构造检测结果：像素特征 + 毫米换算写入 ExtraValues（对应本方案历史表的列），
    /// 并把人类可读摘要写入 DisplayText。
    /// </summary>
    private static InspectionResult Create(
        bool isOk, string code, string reason, int count,
        ContourMeasurement? measurement, double elapsedMs, ContourRecipe parameters)
    {
        double area = measurement?.Area ?? 0;
        double circularity = measurement?.Circularity ?? 0;
        int centerX = measurement?.Center.X ?? 0;
        int centerY = measurement?.Center.Y ?? 0;
        int width = measurement?.Bounds.Width ?? 0;
        int height = measurement?.Bounds.Height ?? 0;
        double aspectRatio = measurement is null || measurement.Bounds.Height == 0
            ? 0
            : (double)measurement.Bounds.Width / measurement.Bounds.Height;
        double centerOffset = measurement is null || !parameters.IsCenterCheckEnabled
            ? 0
            : Math.Sqrt(
                Math.Pow(measurement.Center.X - parameters.ExpectedCenterX, 2) +
                Math.Pow(measurement.Center.Y - parameters.ExpectedCenterY, 2));
        double pixelSizeMm = parameters.PixelSizeMm;
        double areaMm2 = area * pixelSizeMm * pixelSizeMm;
        double widthMm = width * pixelSizeMm;
        double heightMm = height * pixelSizeMm;

        return new InspectionResult
        {
            IsOk = isOk,
            JudgementCode = code,
            JudgementReason = reason,
            ProcessingTimeMs = elapsedMs,
            DisplayText = isOk
                ? string.Format(CultureInfo.InvariantCulture,
                    "圆度 {0:F3}　面积 {1:F0}px²　{2}",
                    circularity, area,
                    pixelSizeMm > 0
                        ? string.Format(CultureInfo.InvariantCulture, "尺寸 {0:F3}×{1:F3}mm", widthMm, heightMm)
                        : string.Format(CultureInfo.InvariantCulture, "尺寸 {0}×{1}px", width, height))
                : reason,
            ExtraValues = new Dictionary<string, object?>
            {
                ["target_count"] = count,
                ["maximum_area"] = area,
                ["circularity"] = circularity,
                ["center_x"] = centerX,
                ["center_y"] = centerY,
                ["width"] = width,
                ["height"] = height,
                ["aspect_ratio"] = aspectRatio,
                ["center_offset"] = centerOffset,
                ["pixel_size_mm"] = pixelSizeMm,
                ["area_mm2"] = areaMm2,
                ["width_mm"] = widthMm,
                ["height_mm"] = heightMm
            }
        };
    }

    private sealed record ContourRecipe(
        int Threshold,
        double MinimumContourArea,
        double MinimumCircularity,
        int ExpectedCount,
        double MinimumOkArea,
        double MaximumOkArea,
        bool IsRoiEnabled,
        int RoiX,
        int RoiY,
        int RoiWidth,
        int RoiHeight,
        int MinimumWidth,
        int MaximumWidth,
        int MinimumHeight,
        int MaximumHeight,
        double MinimumAspectRatio,
        double MaximumAspectRatio,
        int ExpectedCenterX,
        int ExpectedCenterY,
        int CenterTolerance,
        bool IsDarkObject,
        bool UseAdaptiveThreshold,
        int AdaptiveBlockSize,
        double AdaptiveConstant,
        double PixelSizeMm)
    {
        public bool IsCenterCheckEnabled => ExpectedCenterX >= 0 && ExpectedCenterY >= 0;

        public static ContourRecipe From(RecipeParameters values)
        {
            var recipe = new ContourRecipe(
                values.GetInt32("threshold"),
                values.GetDouble("minimum_contour_area"),
                values.GetDouble("minimum_circularity"),
                values.GetInt32("expected_count"),
                values.GetDouble("minimum_ok_area"),
                values.GetDouble("maximum_ok_area"),
                values.GetBoolean("is_roi_enabled"),
                values.GetInt32("roi_x"),
                values.GetInt32("roi_y"),
                values.GetInt32("roi_width"),
                values.GetInt32("roi_height"),
                values.GetInt32("minimum_width"),
                values.GetInt32("maximum_width"),
                values.GetInt32("minimum_height"),
                values.GetInt32("maximum_height"),
                values.GetDouble("minimum_aspect_ratio"),
                values.GetDouble("maximum_aspect_ratio"),
                values.GetInt32("expected_center_x"),
                values.GetInt32("expected_center_y"),
                values.GetInt32("center_tolerance"),
                values.GetBoolean("is_dark_object"),
                values.GetBoolean("use_adaptive_threshold"),
                values.GetInt32("adaptive_block_size"),
                values.GetDouble("adaptive_constant"),
                values.GetDouble("pixel_size_mm"));

            if (recipe.MinimumOkArea <= 0 || recipe.MaximumOkArea < recipe.MinimumOkArea)
                throw new ArgumentException("合格面积范围无效。");
            if (recipe.IsRoiEnabled && (recipe.RoiWidth <= 0 || recipe.RoiHeight <= 0))
                throw new ArgumentException("启用ROI后，宽高必须大于0。");
            if (recipe.MaximumWidth < recipe.MinimumWidth || recipe.MaximumHeight < recipe.MinimumHeight)
                throw new ArgumentException("宽高合格范围无效。");
            if (recipe.MaximumAspectRatio < recipe.MinimumAspectRatio)
                throw new ArgumentException("长宽比合格范围无效。");
            if ((recipe.ExpectedCenterX == -1) != (recipe.ExpectedCenterY == -1))
                throw new ArgumentException("期望中心X和Y必须同时启用或同时禁用。");
            if (recipe.AdaptiveBlockSize % 2 == 0)
                throw new ArgumentException("自适应阈值窗口必须是奇数。");
            return recipe;
        }
    }

    /// <summary>单轮廓测量结果：轮廓点集、面积、圆度、外接矩形、质心。</summary>
    private sealed record ContourMeasurement(
        Point[] Contour, double Area, double Circularity, Rect Bounds, Point Center);
}
