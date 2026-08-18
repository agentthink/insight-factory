using System.Text.RegularExpressions;
using VisionForge.Contracts;

namespace VisionForge.Vision;

public static class ProcessorContractValidator
{
    private static readonly Regex Identifier = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);
    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "from", "where", "table", "index", "insert", "update", "delete", "create", "drop", "alter", "join", "group", "order", "by", "limit", "null"
    };
    private static readonly HashSet<string> ReservedColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "inspected_at", "batch_number", "product_model", "operator_name", "recipe_name",
        "recipe_version", "plc_cycle_id", "result", "judgement_code", "judgement_reason",
        "processing_time_ms", "ng_image_path"
    };

    public static void Validate(
        string key,
        string name,
        IReadOnlyList<ProcessorColumn>? resultColumns,
        IReadOnlyList<RecipeFieldDefinition>? recipeFields,
        IEnumerable<string> existingKeys)
    {
        if (string.IsNullOrWhiteSpace(key) || !Identifier.IsMatch(key))
            throw new ArgumentException("处理器 Key 只能包含 ASCII 字母、数字和下划线。", nameof(key));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("处理器 Name 不能为空。", nameof(name));
        if (existingKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"处理器 Key 已存在：{key}", nameof(key));

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ProcessorColumn column in resultColumns ?? Array.Empty<ProcessorColumn>())
        {
            if (string.IsNullOrWhiteSpace(column.Name) || !Identifier.IsMatch(column.Name))
                throw new ArgumentException($"Schema 列名不合法：{column.Name}");
            if (SqlKeywords.Contains(column.Name)) throw new ArgumentException($"Schema 列名不能使用 SQLite 关键字：{column.Name}");
            if (!names.Add(column.Name)) throw new ArgumentException($"Schema 存在重复列名：{column.Name}");
            if (ReservedColumns.Contains(column.Name)) throw new ArgumentException($"Schema 列名与公共列冲突：{column.Name}");
            if (string.IsNullOrWhiteSpace(column.DisplayName)) throw new ArgumentException($"Schema 列 {column.Name} 缺少显示名称。");
        }

        names.Clear();
        foreach (RecipeFieldDefinition field in recipeFields ?? Array.Empty<RecipeFieldDefinition>())
        {
            if (string.IsNullOrWhiteSpace(field.Name) || !Identifier.IsMatch(field.Name))
                throw new ArgumentException($"配方字段名不合法：{field.Name}");
            if (!names.Add(field.Name)) throw new ArgumentException($"配方存在重复字段名：{field.Name}");
            if (string.IsNullOrWhiteSpace(field.DisplayName))
                throw new ArgumentException($"配方字段 {field.Name} 缺少显示名称。");
            if (field.Minimum.HasValue && field.Maximum.HasValue && field.Minimum > field.Maximum)
                throw new ArgumentException($"配方字段 {field.Name} 的范围无效。");
            field.ValidateValue(field.DefaultValue);
        }
    }
}
