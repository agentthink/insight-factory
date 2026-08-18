using System.Collections.ObjectModel;
using System.IO;
using VisionForge.Contracts;
using VisionForge.Vision;

namespace VisionForge.Services;

/// <summary>管理内置方案、插件扫描及对应历史 Schema。</summary>
public sealed class ProcessorCatalogService
{
    private readonly VisionProcessorRegistry registry = new();
    private readonly InspectionHistoryService historyService;
    private readonly string pluginsDirectory;

    public ProcessorCatalogService(
        InspectionHistoryService historyService,
        string pluginsDirectory,
        IVisionProcessor builtInProcessor)
    {
        this.historyService = historyService ?? throw new ArgumentNullException(nameof(historyService));
        this.pluginsDirectory = Path.GetFullPath(pluginsDirectory);
        RegisterHistory(builtInProcessor);
        registry.RegisterBuiltIn(builtInProcessor);
    }

    public event Action? Changed;

    public ObservableCollection<IVisionProcessor> Processors => registry.Processors;

    public IReadOnlyDictionary<string, string> DisplayNames =>
        registry.Processors.ToDictionary(x => x.Key, x => x.Name);

    public IVisionProcessor? Find(string key) =>
        registry.Processors.FirstOrDefault(x =>
            string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));

    public ProcessorScanSummary Scan()
    {
        Directory.CreateDirectory(pluginsDirectory);
        PluginScanResult result = registry.Scan(pluginsDirectory, TryRegisterHistory);
        if (result.AddedProcessors.Count > 0) Changed?.Invoke();
        if (result.Failures.Count > 0)
            ApplicationLogService.Error("插件扫描失败：" + string.Join(" | ", result.Failures));
        return new ProcessorScanSummary(
            registry.Processors.Count,
            result.AddedProcessors.Count,
            result.Failures);
    }

    private Exception? TryRegisterHistory(IVisionProcessor processor)
    {
        try
        {
            RegisterHistory(processor);
            return null;
        }
        catch (Exception exception)
        {
            historyService.UnregisterProcessor(processor.Key);
            return new InvalidOperationException($"历史 Schema 初始化失败：{exception.Message}", exception);
        }
    }

    private void RegisterHistory(IVisionProcessor processor)
    {
        historyService.RegisterProcessor(processor.Key, processor.ResultColumns);
        historyService.Initialize();
    }
}

public sealed record ProcessorScanSummary(
    int Total,
    int Added,
    IReadOnlyList<string> Failures);
