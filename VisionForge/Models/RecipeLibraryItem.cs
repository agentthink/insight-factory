namespace VisionForge.Models;

/// <summary>固定配方库中的只读文件索引，不向界面暴露绝对路径。</summary>
public sealed record RecipeLibraryItem(
    string FileName,
    string ProcessorKey,
    string RecipeName,
    string RecipeVersion,
    DateTime LastModified);

public sealed record RecipeLibraryScanResult(
    IReadOnlyList<RecipeLibraryItem> Items,
    IReadOnlyList<string> Failures);
