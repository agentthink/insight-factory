using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using VisionForge.Commands;
using VisionForge.Contracts;
using VisionForge.Models;
using VisionForge.Services;

namespace VisionForge.ViewModels;

/// <summary>历史查询、导出及 NG 证据管理。</summary>
public sealed class HistoryViewModel : ViewModelBase, IDisposable
{
    private const string AllResults = "全部";
    private const string AllProcessors = "全部方案";
    private readonly InspectionHistoryService historyService;
    private readonly NgImageStorageService ngImageStorageService;
    private readonly ProcessorCatalogService processorCatalog;
    private readonly AuditLogService auditLog;
    private readonly int retentionDays;
    private readonly Action<string> reportStatus;
    private string resultFilter = AllResults;
    private string processorFilter = AllProcessors;
    private string batchFilter = string.Empty;
    private string productFilter = string.Empty;
    private string summary = "暂无数据";
    private DateTime? startDate;
    private DateTime? endDate;
    private InspectionRecord? selectedRecord;

    public HistoryViewModel(
        InspectionHistoryService historyService,
        NgImageStorageService ngImageStorageService,
        ProcessorCatalogService processorCatalog,
        AuditLogService auditLog,
        int retentionDays,
        Action<string> reportStatus)
    {
        this.historyService = historyService;
        this.ngImageStorageService = ngImageStorageService;
        this.processorCatalog = processorCatalog;
        this.auditLog = auditLog;
        this.retentionDays = retentionDays;
        this.reportStatus = reportStatus;
        processorCatalog.Changed += RefreshProcessorOptions;

        RefreshHistoryCommand = new RelayCommand(Search);
        ExportHistoryCommand = new RelayCommand(
            Export,
            () => Records.Count > 0 && SelectedSchema is not null);
        OpenNgImageCommand = new RelayCommand(OpenNgImage,
            () => !string.IsNullOrWhiteSpace(SelectedRecord?.NgImagePath));
        CleanupNgImagesCommand = new RelayCommand(CleanupNgImages);
        RefreshProcessorOptions();
    }

    public event EventHandler? ColumnsChanged;
    public ObservableCollection<InspectionRecord> Records { get; } = new();
    public ObservableCollection<string> ProcessorOptions { get; } = new();
    public IReadOnlyList<string> ResultFilters { get; } = [AllResults, "OK", "NG"];
    public RelayCommand RefreshHistoryCommand { get; }
    public RelayCommand ExportHistoryCommand { get; }
    public RelayCommand OpenNgImageCommand { get; }
    public RelayCommand CleanupNgImagesCommand { get; }
    public IReadOnlyDictionary<string, string> ProcessorDisplayNames => processorCatalog.DisplayNames;

    public string ResultFilter { get => resultFilter; set => SetProperty(ref resultFilter, value); }
    public string BatchFilter { get => batchFilter; set => SetProperty(ref batchFilter, value); }
    public string ProductFilter { get => productFilter; set => SetProperty(ref productFilter, value); }
    public string Summary { get => summary; private set => SetProperty(ref summary, value); }
    public DateTime? StartDate { get => startDate; set => SetProperty(ref startDate, value); }
    public DateTime? EndDate { get => endDate; set => SetProperty(ref endDate, value); }

    public string ProcessorFilter
    {
        get => processorFilter;
        set
        {
            if (!SetProperty(ref processorFilter, value)) return;
            ColumnsChanged?.Invoke(this, EventArgs.Empty);
            ExportHistoryCommand.RaiseCanExecuteChanged();
        }
    }

    public InspectionRecord? SelectedRecord
    {
        get => selectedRecord;
        set
        {
            if (SetProperty(ref selectedRecord, value)) OpenNgImageCommand.RaiseCanExecuteChanged();
        }
    }

    public IReadOnlyList<ProcessorColumn>? SelectedSchema =>
        ProcessorFilter == AllProcessors
            ? null
            : processorCatalog.Processors.FirstOrDefault(x => x.Name == ProcessorFilter)?.ResultColumns;

    private void RefreshProcessorOptions()
    {
        string selection = ProcessorFilter;
        ProcessorOptions.Clear();
        ProcessorOptions.Add(AllProcessors);
        foreach (IVisionProcessor processor in processorCatalog.Processors)
            ProcessorOptions.Add(processor.Name);
        ProcessorFilter = ProcessorOptions.Contains(selection) ? selection : AllProcessors;
        OnPropertyChanged(nameof(ProcessorDisplayNames));
        ColumnsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Search()
    {
        try
        {
            DateTimeOffset? from = StartDate.HasValue ? new DateTimeOffset(StartDate.Value.Date) : null;
            DateTimeOffset? to = EndDate.HasValue ? new DateTimeOffset(EndDate.Value.Date.AddDays(1)) : null;
            if (from.HasValue && to.HasValue && from >= to)
                throw new ArgumentException("历史查询的开始日期不能晚于结束日期。");

            string? processorKey = ProcessorFilter == AllProcessors
                ? null
                : processorCatalog.Processors.FirstOrDefault(x => x.Name == ProcessorFilter)?.Key;
            string? judgement = ResultFilter is "OK" or "NG" ? ResultFilter : null;
            IReadOnlyList<InspectionRecord> records = historyService.Query(
                processorKey, judgement, BatchFilter, ProductFilter, from: from, toExclusive: to);
            Records.Clear();
            foreach (InspectionRecord record in records) Records.Add(record);

            InspectionStatistics statistics = InspectionStatisticsService.Calculate(records);
            string ngBreakdown = statistics.NgCodeCounts.Count == 0
                ? "无NG"
                : string.Join("，", statistics.NgCodeCounts.Select(x => $"{x.Key} {x.Value}"));
            Summary = $"当前筛选：总数 {statistics.Total}　OK {statistics.Ok}　NG {statistics.Ng}　" +
                      $"合格率 {statistics.OkRate:F1}%　NG分布：{ngBreakdown}";
            ExportHistoryCommand.RaiseCanExecuteChanged();
        }
        catch (Exception exception) { reportStatus($"查询历史失败：{exception.Message}"); }
    }

    private void OpenNgImage()
    {
        string? path = SelectedRecord?.NgImagePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            reportStatus("所选记录没有可用的NG证据图。");
            return;
        }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception exception) { reportStatus($"打开NG图片失败：{exception.Message}"); }
    }

    private void CleanupNgImages()
    {
        MessageBoxResult confirmation = MessageBox.Show(
            $"将永久删除超过{retentionDays}天、且数据库没有引用的孤立NG图片。\n" +
            "数据库仍在使用的证据图不会删除。是否继续？",
            "清理NG图片", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes) return;
        try
        {
            NgImageCleanupResult result = ngImageStorageService.CleanupOrphans(
                historyService.GetReferencedNgImagePaths(),
                DateTimeOffset.Now.AddDays(-retentionDays));
            auditLog.Record("NG_IMAGE_CLEANUP", "SUCCESS",
                $"files={result.DeletedFiles}; bytes={result.DeletedBytes}; directories={result.DeletedDirectories}");
            reportStatus($"NG图片清理完成：删除{result.DeletedFiles}个孤立文件，" +
                         $"释放{result.DeletedBytes / 1024.0 / 1024.0:F2}MB，" +
                         $"移除{result.DeletedDirectories}个空目录。");
        }
        catch (Exception exception)
        {
            reportStatus($"NG图片清理失败：{exception.Message}");
            ApplicationLogService.Error("NG图片清理失败。", exception);
        }
    }

    private void Export()
    {
        if (SelectedSchema is null)
        {
            reportStatus("请先选择具体检测方案，再导出包含方案结果列的CSV。");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "导出检测历史",
            Filter = "CSV文件|*.csv",
            DefaultExt = ".csv",
            FileName = $"检测历史_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            InspectionCsvExportService.Export(
                dialog.FileName, Records, SelectedSchema, ProcessorDisplayNames);
            reportStatus($"已导出{Records.Count}条记录。");
        }
        catch (Exception exception) { reportStatus($"导出失败：{exception.Message}"); }
    }

    public void Dispose() => processorCatalog.Changed -= RefreshProcessorOptions;
}
