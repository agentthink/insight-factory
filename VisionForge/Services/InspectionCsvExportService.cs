using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using VisionForge.Contracts;
using VisionForge.Models;

namespace VisionForge.Services;

/// <summary>
/// 检测历史 CSV 导出。表头由「公共列 + 当前筛选方案的特有列」动态拼接，
/// 每个方案字段都是独立的一列（而非塞进一个 JSON），便于 Excel 直接筛选/排序/透视。
/// </summary>
public static class InspectionCsvExportService
{
    /// <summary>
    /// 导出历史记录。
    /// </summary>
    /// <param name="path">目标 CSV 路径（UTF-8 BOM）。</param>
    /// <param name="records">记录集合（已按筛选条件过滤）。</param>
    /// <param name="extraColumns">
    /// 当前筛选方案的特有列声明；为 null（如"全部方案"视图）时只导出公共列。
    /// 顺序即 CSV 中特有列的先后。
    /// </param>
    /// <param name="processorNames">可选：处理器 Key→显示名 映射，用于将"检测方案"列显示为更易读的名称。</param>
    public static void Export(
        string path,
        IEnumerable<InspectionRecord> records,
        IReadOnlyList<ProcessorColumn>? extraColumns = null,
        IReadOnlyDictionary<string, string>? processorNames = null)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));

        // 表头：公共列 + 方案特有列
        var headers = InspectionHistoryService.CommonCsvHeaders
            .Concat((extraColumns ?? Enumerable.Empty<ProcessorColumn>()).Select(c => c.DisplayName))
            .ToArray();
        writer.WriteLine(string.Join(',', headers.Select(Escape)));

        foreach (InspectionRecord item in records)
        {
            var values = new List<string>(headers.Length);

            // 公共列（"检测方案"列映射为显示名）
            string scheme = item.ProcessorKey;
            if (processorNames is { } names && names.TryGetValue(scheme, out var display))
                scheme = display;
            values.Add(scheme);
            values.Add(item.InspectedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            values.Add(item.BatchNumber);
            values.Add(item.ProductModel);
            values.Add(item.OperatorName);
            values.Add(item.RecipeName);
            values.Add(item.RecipeVersion);
            values.Add(item.PlcCycleId ?? string.Empty);
            values.Add(item.Result);
            values.Add(item.JudgementCode);
            values.Add(item.JudgementReason);
            values.Add(item.ProcessingTimeMs.ToString("F3", CultureInfo.InvariantCulture));
            values.Add(item.NgImagePath ?? string.Empty);

            // 方案特有列
            if (extraColumns is not null)
            {
                foreach (ProcessorColumn col in extraColumns)
                {
                    object? v = item.ExtraValues != null && item.ExtraValues.TryGetValue(col.Name, out var val)
                        ? val : null;
                    values.Add(FormatValue(v, col.Type));
                }
            }

            writer.WriteLine(string.Join(',', values.Select(Escape)));
        }
    }

    private static string FormatValue(object? value, ProcessorColumnType type)
    {
        if (value is null) return string.Empty;
        return type switch
        {
            ProcessorColumnType.Real when value is double d => d.ToString("F4", CultureInfo.InvariantCulture),
            ProcessorColumnType.Integer when value is long l => l.ToString(CultureInfo.InvariantCulture),
            ProcessorColumnType.Integer when value is int i => i.ToString(CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
    }

    private static string Escape(string value) =>
        value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
            ? '"' + value.Replace("\"", "\"\"") + '"'
            : value;
}
