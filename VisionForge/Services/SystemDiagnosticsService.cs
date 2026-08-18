using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using OpenCvSharp;
using VisionForge.Models;

namespace VisionForge.Services;

/// <summary>系统与部署依赖自检。</summary>
public sealed class SystemDiagnosticsService
{
    private readonly string dataRoot;
    private readonly string defaultRecipePath;
    private readonly InspectionHistoryService historyService;
    private readonly VisionRecipeService recipeService = new();
    public SystemDiagnosticsService(string dataRoot, string defaultRecipePath, InspectionHistoryService historyService)
    { this.dataRoot = Path.GetFullPath(dataRoot); this.defaultRecipePath = Path.GetFullPath(defaultRecipePath); this.historyService = historyService ?? throw new ArgumentNullException(nameof(historyService)); }

    public SystemDiagnosticReport Run() => new(DateTimeOffset.Now,
    [ Execute("数据目录", CheckDataDirectory), Execute("SQLite数据库", CheckDatabase), Execute("OpenCV运行库", CheckOpenCv), Execute("海康 MVS 运行环境", CheckHikMvs), Execute("默认视觉配方", CheckDefaultRecipe) ]);

    private string CheckDataDirectory()
    {
        Directory.CreateDirectory(dataRoot); string path = Path.Combine(dataRoot, $".write-test-{Guid.NewGuid():N}.tmp");
        try { File.WriteAllText(path, "VisionForge"); if (new FileInfo(path).Length == 0) throw new IOException("测试文件写入后为空。"); return $"可写：{dataRoot}"; }
        finally { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    }
    private string CheckDatabase() { InspectionStatistics summary = historyService.GetSummary(); return $"连接正常，已有{summary.Total}条检测记录。"; }
    private static string CheckOpenCv()
    {
        using var source = new Mat(new Size(32, 32), MatType.CV_8UC3, Scalar.White); using var gray = new Mat(); Cv2.CvtColor(source, gray, ColorConversionCodes.BGR2GRAY);
        if (gray.Empty() || gray.Channels() != 1) throw new InvalidOperationException("OpenCV灰度转换结果无效。"); return $"OpenCvSharp {Cv2.GetVersionString()}加载正常。";
    }
    private string CheckDefaultRecipe() { VisionRecipe recipe = recipeService.Load(defaultRecipePath); return $"“{recipe.Parameters.RecipeName}” v{recipe.Parameters.RecipeVersion}有效。"; }
    private static string CheckHikMvs()
    {
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("当前进程不是 x64，不能加载海康 MVS x64 SDK。");
        string? directory = Environment.GetEnvironmentVariable("HIK_MVS_SDK_DIR"); if (string.IsNullOrWhiteSpace(directory)) throw new InvalidOperationException("未设置 HIK_MVS_SDK_DIR。");
        string managed = Path.Combine(directory, "MvCameraControl.Net.dll"); if (!File.Exists(managed)) throw new FileNotFoundException("未找到官方托管程序集。", managed);
        Version version = AssemblyName.GetAssemblyName(managed).Version ?? throw new InvalidDataException("无法读取 MVS 托管程序集版本。");
        if (version.Major != 4 || version.Minor != 8 || version.Build != 1) throw new InvalidOperationException($"MVS 托管程序集版本不符合 SDK 4.8.1.x：{version}。");
        if (!NativeLibrary.TryLoad("MvCameraControl.dll", out IntPtr native)) throw new DllNotFoundException("MVS 原生运行库 MvCameraControl.dll 无法加载；请检查 MVS 5.0.2 x64 安装和 PATH。");
        NativeLibrary.Free(native); return $"x64；托管程序集 {version}；原生运行库可加载。";
    }
    private static DiagnosticCheck Execute(string name, Func<string> action)
    { try { return new DiagnosticCheck(name, true, action()); } catch (Exception exception) { return new DiagnosticCheck(name, false, exception.Message); } }
}
