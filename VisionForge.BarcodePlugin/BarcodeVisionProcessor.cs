using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenCvSharp;
using VisionForge.Contracts;
using ZXing;
using ZXing.Common;

namespace VisionForge.BarcodePlugin;

/// <summary>
/// 插件范例：条形码 / 二维码识别。
/// 复用通用视觉接口 <see cref="IVisionProcessor"/>，演示"非轮廓类"算法（读码）如何套进同一套插件框架。
/// 依赖 ZXing.Net（托管库），编译后本插件 DLL 与 zxing.dll 都被拷到主程序 Plugins/ 目录，
/// 由注册表的 Resolving 回退逻辑负责加载，主程序无需任何改动。
/// 解码时直接把 Mat 像素交给 ZXing 的 RGBLuminanceSource，避免引入 System.Drawing / OpenCvSharp.Extensions 依赖。
/// </summary>
public sealed class BarcodeVisionProcessor : IVisionProcessor
{
    /// <summary>下拉框显示名称（去重键，需唯一）。</summary>
    public string Name => "条码/二维码识别";

    /// <summary>检测方案标识，对应历史表 inspection_records_BarcodeVisionProcessor。</summary>
    public string Key => "BarcodeVisionProcessor";

    /// <summary>主界面悬停说明。</summary>
    public string? Description => "基于 ZXing.Net 的二维码与一维码读取，演示非轮廓类算法插件。";

    // 本方案特有结果字段：展开为历史表真实列，CSV / DataGrid 均独立显示
    public IReadOnlyList<ProcessorColumn> ResultColumns => new[]
    {
        new ProcessorColumn("barcode_format", "条码格式", ProcessorColumnType.Text),
        new ProcessorColumn("barcode_content", "解码内容", ProcessorColumnType.Text),
        new ProcessorColumn("target_count", "识别数量", ProcessorColumnType.Integer)
    };

    public IReadOnlyList<RecipeFieldDefinition> RecipeFields { get; } =
    [
        new("enabled_formats", "允许识别的格式", RecipeFieldType.Text,
            "QR_CODE,DATA_MATRIX,CODE_128,CODE_39,CODE_93,EAN_13,EAN_8,UPC_A,UPC_E",
            Description: "使用英文逗号分隔 ZXing 格式名。"),
         new("expected_code_count", "期望码数量", RecipeFieldType.Integer,
        "1", Minimum: 1, Maximum: 50,
        Description: "画面中必须识别到的条码/二维码数量。")
    ];

    public VisionProcessingResult Process(Mat source, RecipeParameters parameters)
    {
        if (source.Empty())
            throw new ArgumentException("待检测图像为空。", nameof(source));
        parameters.Validate(RecipeFields);

        var stopwatch = Stopwatch.StartNew();
        var gray = new Mat();
        var binary = new Mat();
        var annotated = source.Clone();
        var bgr = new Mat();

        try
        {
            if (source.Channels() == 1) source.CopyTo(gray);
            else Cv2.CvtColor(source, gray, ColorConversionCodes.BGR2GRAY);
            gray.CopyTo(binary);

            // 统一转成 3 通道 BGR 交给 ZXing，避免依赖 Bitmap / OpenCvSharp.Extensions，
            // 让插件只携带 zxing 一个私有托管依赖。
            if (source.Channels() == 1) Cv2.CvtColor(source, bgr, ColorConversionCodes.GRAY2BGR);
            else if (source.Channels() == 3) source.CopyTo(bgr);
            else Cv2.CvtColor(source, bgr, ColorConversionCodes.BGRA2BGR);

            int bytes = (int)(bgr.Total() * bgr.ElemSize());
            byte[] pixels = new byte[bytes];
            Marshal.Copy(bgr.Data, pixels, 0, bytes);

            var luminance = new RGBLuminanceSource(pixels, bgr.Width, bgr.Height, RGBLuminanceSource.BitmapFormat.BGR24);
            var binarizer = new HybridBinarizer(luminance);
            var binaryBitmap = new BinaryBitmap(binarizer);
            var reader = new MultiFormatReader();
            var hints = new Dictionary<DecodeHintType, object>
            {
                { DecodeHintType.TRY_HARDER, true },
                { DecodeHintType.ALSO_INVERTED, true },
                { DecodeHintType.POSSIBLE_FORMATS, new List<BarcodeFormat>
                    {
                        BarcodeFormat.QR_CODE,
                        BarcodeFormat.DATA_MATRIX,
                        BarcodeFormat.CODE_128,
                        BarcodeFormat.CODE_39,
                        BarcodeFormat.CODE_93,
                        BarcodeFormat.EAN_13,
                        BarcodeFormat.EAN_8,
                        BarcodeFormat.UPC_A,
                        BarcodeFormat.UPC_E
                    } }
            };

            // 动态配方字段 enabled_formats 使用逗号分隔格式名，页面可直接编辑并在本次检测生效。
            string enabledFormats = parameters.GetString("enabled_formats");
            if (!string.IsNullOrWhiteSpace(enabledFormats))
            {
                var allowed = enabledFormats
                    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(name => Enum.TryParse<BarcodeFormat>(name.Trim(), true, out var f) ? f : (BarcodeFormat?)null)
                    .Where(f => f.HasValue)
                    .Select(f => f!.Value)
                    .ToList();
                if (allowed.Count > 0) hints[DecodeHintType.POSSIBLE_FORMATS] = allowed;
            }

            Result? zr = null;
            try { zr = reader.decode(binaryBitmap, hints); }
            catch (ReaderException) { /* 未识别到条码，按失败处理 */ }

            bool ok = zr is not null;
            string content = zr?.Text ?? string.Empty;
            string fmt = zr?.BarcodeFormat.ToString() ?? string.Empty;

            if (ok)
            {
                string label = $"[{fmt}] {content}";
                if (label.Length > 60) label = label.Substring(0, 57) + "...";
                Cv2.PutText(annotated, label, new Point(14, 34),
                    HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 200, 255), 2);
                Cv2.PutText(annotated, "OK", new Point(14, annotated.Rows - 20),
                    HersheyFonts.HersheySimplex, 1.0, new Scalar(0, 200, 0), 3);
            }
            else
            {
                Cv2.PutText(annotated, "未识别到条码", new Point(14, 34),
                    HersheyFonts.HersheySimplex, 0.8, new Scalar(0, 0, 255), 2);
                Cv2.PutText(annotated, "NG", new Point(14, annotated.Rows - 20),
                    HersheyFonts.HersheySimplex, 1.0, new Scalar(0, 0, 255), 3);
            }

            var result = new InspectionResult
            {
                IsOk = ok,
                JudgementCode = ok ? "OK" : "NO_CODE",
                JudgementReason = ok ? $"识别成功：{fmt} - {content}" : "未识别到任何条码/二维码。",
                ProcessingTimeMs = stopwatch.Elapsed.TotalMilliseconds,
                DisplayText = ok ? $"[{fmt}] {content}" : "未识别到条码",
                ExtraValues = ok
                    ? new Dictionary<string, object?>
                    {
                        ["barcode_format"] = fmt,
                        ["barcode_content"] = content,
                        ["target_count"] = 1
                    }
                    : new Dictionary<string, object?> { ["target_count"] = 0 }
            };

            return new VisionProcessingResult(result, gray, binary, annotated);
        }
        catch
        {
            gray.Dispose();
            binary.Dispose();
            annotated.Dispose();
            throw;
        }
        finally
        {
            bgr.Dispose();
        }
    }
}
