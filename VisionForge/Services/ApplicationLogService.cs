using System.Globalization;
using System.IO;

namespace VisionForge.Services;

/// <summary>
/// 静态应用日志：记录程序级运行信息（INFO/ERROR）。
/// 写入失败被静默吞掉，绝不允许日志写入引发第二次异常或导致程序退出。
/// </summary>
public static class ApplicationLogService
{
    private static readonly object Sync = new();

    public static string LogDirectory { get; } = ResolveLogDirectory();

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}{Environment.NewLine}{exception}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(LogDirectory);
                string path = Path.Combine(LogDirectory,
                    $"application-{DateTime.Now:yyyy-MM-dd}.log");
                File.AppendAllText(path,
                    $"{DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture)} " +
                    $"[{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 日志写入绝不能引发第二次异常或导致应用退出。
        }
    }

    private static string ResolveLogDirectory()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
            return Path.Combine(local, "VisionForge", "Logs");
        return Path.Combine(Path.GetTempPath(), "VisionForge", "Logs");
    }
}
