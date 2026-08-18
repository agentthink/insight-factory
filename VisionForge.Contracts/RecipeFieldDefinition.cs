using System.Globalization;

namespace VisionForge.Contracts;

public enum RecipeFieldType
{
    Text,
    Integer,
    Real,
    Boolean,
    Enum
}

/// <summary>检测方案声明的单个可编辑配方字段。</summary>
public sealed record RecipeFieldDefinition(
    string Name,
    string DisplayName,
    RecipeFieldType Type,
    string DefaultValue,
    double? Minimum = null,
    double? Maximum = null,
    IReadOnlyList<string>? Options = null,
    string? Description = null)
{
    public void ValidateValue(string value)
    {
        value ??= string.Empty;
        switch (Type)
        {
            case RecipeFieldType.Text:
                return;
            case RecipeFieldType.Integer:
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int integer))
                    throw new ArgumentException($"{DisplayName}必须是整数。");
                ValidateRange(integer);
                return;
            case RecipeFieldType.Real:
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double real) || !double.IsFinite(real))
                    throw new ArgumentException($"{DisplayName}必须是有限数字，小数使用英文句点。");
                ValidateRange(real);
                return;
            case RecipeFieldType.Boolean:
                if (!bool.TryParse(value, out _)) throw new ArgumentException($"{DisplayName}必须是布尔值。");
                return;
            case RecipeFieldType.Enum:
                if (Options is null || Options.Count == 0)
                    throw new ArgumentException($"{DisplayName}没有声明可选项。");
                if (!Options.Contains(value, StringComparer.Ordinal))
                    throw new ArgumentException($"{DisplayName}的值不在允许范围内。");
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(Type));
        }
    }

    private void ValidateRange(double value)
    {
        if (Minimum.HasValue && value < Minimum.Value)
            throw new ArgumentOutOfRangeException(Name, $"{DisplayName}不能小于{Minimum.Value}。");
        if (Maximum.HasValue && value > Maximum.Value)
            throw new ArgumentOutOfRangeException(Name, $"{DisplayName}不能大于{Maximum.Value}。");
    }
}
