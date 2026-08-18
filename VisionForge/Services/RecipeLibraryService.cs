using System.IO;
using VisionForge.Models;

namespace VisionForge.Services;

/// <summary>集中管理固定目录内的 JSON 配方。</summary>
public sealed class RecipeLibraryService
{
    private readonly string directory;
    private readonly VisionRecipeService recipeService;

    public RecipeLibraryService(string directory, VisionRecipeService? recipeService = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.directory = Path.GetFullPath(directory);
        this.recipeService = recipeService ?? new VisionRecipeService();
        Directory.CreateDirectory(this.directory);
    }

    public RecipeLibraryScanResult Scan()
    {
        Directory.CreateDirectory(directory);
        var items = new List<RecipeLibraryItem>();
        var failures = new List<string>();
        foreach (string path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                VisionRecipe recipe = recipeService.Load(path);
                items.Add(ToItem(path, recipe));
            }
            catch (Exception exception)
            {
                failures.Add($"{Path.GetFileName(path)}：{exception.Message}");
            }
        }

        return new RecipeLibraryScanResult(
            items.OrderBy(x => x.ProcessorKey, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.RecipeName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray(),
            failures);
    }

    public bool SeedDefault(string defaultRecipePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultRecipePath);
        if (Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly).Any()) return false;
        VisionRecipe recipe = recipeService.Load(defaultRecipePath);
        Create(recipe.ProcessorKey, recipe.Parameters);
        return true;
    }

    public RecipeLibraryItem Create(string processorKey, RecipeParameters parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processorKey);
        parameters.ValidateMetadata();
        ValidateRecipeName(parameters.RecipeName);
        EnsureUniqueName(processorKey, parameters.RecipeName);
        string path = ResolveFileName(CreateFileName(processorKey, parameters.RecipeName));
        if (File.Exists(path))
            throw new InvalidOperationException($"检测方案 {processorKey} 已存在名为“{parameters.RecipeName}”的配方。");
        recipeService.Save(path, processorKey, parameters);
        return ToItem(path, new VisionRecipe(processorKey, parameters));
    }

    public RecipeLibraryItem Update(RecipeLibraryItem item, RecipeParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(item);
        parameters.ValidateMetadata();
        if (!string.Equals(parameters.RecipeName, item.RecipeName, StringComparison.Ordinal))
            throw new InvalidOperationException("已保存配方的名称不能修改。");
        string path = ResolveFileName(item.FileName);
        if (!File.Exists(path)) throw new FileNotFoundException("配方文件不存在。", item.FileName);
        VisionRecipe current = recipeService.Load(path);
        if (!string.Equals(current.ProcessorKey, item.ProcessorKey, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(current.Parameters.RecipeName, item.RecipeName, StringComparison.Ordinal))
            throw new InvalidOperationException("配方文件身份已变化，请刷新配方库后重试。");
        recipeService.Save(path, item.ProcessorKey, parameters);
        return ToItem(path, new VisionRecipe(item.ProcessorKey, parameters));
    }

    public VisionRecipe Load(RecipeLibraryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string path = ResolveFileName(item.FileName);
        VisionRecipe recipe = recipeService.Load(path, item.ProcessorKey);
        if (!string.Equals(recipe.Parameters.RecipeName, item.RecipeName, StringComparison.Ordinal))
            throw new InvalidOperationException("配方文件身份已变化，请刷新配方库后重试。");
        return recipe;
    }

    private void EnsureUniqueName(string processorKey, string recipeName)
    {
        RecipeLibraryItem? duplicate = Scan().Items.FirstOrDefault(x =>
            string.Equals(x.ProcessorKey, processorKey, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.RecipeName, recipeName, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null)
            throw new InvalidOperationException($"当前检测方案已存在名为“{recipeName}”的配方。");
    }

    private string ResolveFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.IsPathRooted(fileName) ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(fileName), ".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("配方文件必须位于固定配方库目录内。");
        string path = Path.GetFullPath(Path.Combine(directory, fileName));
        if (!string.Equals(Path.GetDirectoryName(path), directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("配方文件必须位于固定配方库目录内。");
        return path;
    }

    private static string CreateFileName(string processorKey, string recipeName) =>
        $"{processorKey}__{recipeName}.json";

    private static void ValidateRecipeName(string recipeName)
    {
        string trimmed = recipeName.Trim();
        if (!string.Equals(trimmed, recipeName, StringComparison.Ordinal))
            throw new ArgumentException("配方名称首尾不能包含空格。", nameof(recipeName));
        if (recipeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            recipeName.EndsWith('.') || recipeName.EndsWith(' '))
            throw new ArgumentException("配方名称包含文件名不允许的字符。", nameof(recipeName));
    }

    private static RecipeLibraryItem ToItem(string path, VisionRecipe recipe) => new(
        Path.GetFileName(path),
        recipe.ProcessorKey,
        recipe.Parameters.RecipeName,
        recipe.Parameters.RecipeVersion,
        File.GetLastWriteTime(path));
}
