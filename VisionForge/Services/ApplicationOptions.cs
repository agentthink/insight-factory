using System.IO;

namespace VisionForge.Services;

/// <summary>集中保存应用路径及少量运行默认值。</summary>
public sealed record ApplicationOptions(
    string DataRoot,
    string PluginsDirectory,
    string DefaultRecipePath,
    int NgImageRetentionDays = 7)
{
    public string HistoryDatabasePath => Path.Combine(DataRoot, "Data", "inspection.db");
    public string NgImageDirectory => Path.Combine(DataRoot, "NGImages");
    public string AuditDirectory => Path.Combine(DataRoot, "Logs", "Audit");
    public string RecipeDirectory => Path.Combine(DataRoot, "Recipes");
    public string PlcDirectory => Path.Combine(DataRoot, "PLC");

    public static ApplicationOptions CreateDefault(string? dataRoot = null)
    {
        string root = dataRoot ?? ResolveDataRoot();
        return new ApplicationOptions(
            Path.GetFullPath(root),
            Path.Combine(AppContext.BaseDirectory, "Plugins"),
            Path.Combine(AppContext.BaseDirectory, "recipes", "默认圆形零件.json"));
    }

    private static string ResolveDataRoot()
    {
        string preferred = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VisionForge");
        try
        {
            Directory.CreateDirectory(preferred);
            return preferred;
        }
        catch (Exception)
        {
            string fallback = Path.Combine(Path.GetTempPath(), "VisionForge");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}
