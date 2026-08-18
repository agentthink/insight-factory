using System.Globalization;

namespace VisionForge.Contracts;

/// <summary>配方公共元数据和检测方案自有值。</summary>
public sealed record RecipeParameters(
    string RecipeName,
    string RecipeVersion,
    IReadOnlyDictionary<string, string> Values)
{
    public void ValidateMetadata()
    {
        if (string.IsNullOrWhiteSpace(RecipeName) || RecipeName.Trim().Length > 80)
            throw new ArgumentException("配方名称不能为空且不能超过80个字符。", nameof(RecipeName));
        if (string.IsNullOrWhiteSpace(RecipeVersion) || RecipeVersion.Trim().Length > 30)
            throw new ArgumentException("配方版本不能为空且不能超过30个字符。", nameof(RecipeVersion));
    }

    public string GetString(string name) => Get(name);
    public int GetInt32(string name) => int.Parse(Get(name), NumberStyles.Integer, CultureInfo.InvariantCulture);
    public double GetDouble(string name) => double.Parse(Get(name), NumberStyles.Float, CultureInfo.InvariantCulture);
    public bool GetBoolean(string name) => bool.Parse(Get(name));

    public void Validate(IReadOnlyList<RecipeFieldDefinition> fields)
    {
        ValidateMetadata();
        var expected = fields.ToDictionary(x => x.Name, StringComparer.Ordinal);
        foreach (RecipeFieldDefinition field in fields)
        {
            if (!Values.TryGetValue(field.Name, out string? value))
                throw new ArgumentException($"配方缺少字段：{field.DisplayName}");
            field.ValidateValue(value);
        }
        foreach (string name in Values.Keys)
            if (!expected.ContainsKey(name)) throw new ArgumentException($"配方包含未声明字段：{name}");
    }

    private string Get(string name) => Values.TryGetValue(name, out string? value)
        ? value
        : throw new KeyNotFoundException($"配方缺少字段：{name}");
}
