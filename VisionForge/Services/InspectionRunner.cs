using OpenCvSharp;
using VisionForge.Contracts;
using VisionForge.Models;

namespace VisionForge.Services;

/// <summary>串行完成算法执行、NG 证据图、历史记录和检测审计。</summary>
public sealed class InspectionRunner : IDisposable
{
    private readonly InspectionHistoryService historyService;
    private readonly NgImageStorageService ngImageStorageService;
    private readonly AuditLogService auditLog;
    private readonly SemaphoreSlim gate = new(1, 1);

    public InspectionRunner(
        InspectionHistoryService historyService,
        NgImageStorageService ngImageStorageService,
        AuditLogService auditLog)
    {
        this.historyService = historyService ?? throw new ArgumentNullException(nameof(historyService));
        this.ngImageStorageService = ngImageStorageService ?? throw new ArgumentNullException(nameof(ngImageStorageService));
        this.auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
    }

    public async Task<InspectionExecution> RunAsync(
        IVisionProcessor processor,
        Mat image,
        RecipeParameters parameters,
        InspectionContext context,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(context);

        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using Mat copy = image.Clone();
            VisionProcessingResult processingResult = await Task.Run(
                () => processor.Process(copy, parameters), token).ConfigureAwait(false);
            try
            {
                DateTimeOffset inspectedAt = DateTimeOffset.Now;
                InspectionResult result = processingResult.Result;
                string? ngPath = result.IsOk
                    ? null
                    : ngImageStorageService.Save(processingResult.Annotated, inspectedAt);

                historyService.Save(processor.Key, new InspectionRecord
                {
                    ProcessorKey = processor.Key,
                    InspectedAt = inspectedAt,
                    BatchNumber = Normalize(context.BatchNumber, "DEFAULT"),
                    ProductModel = Normalize(context.ProductModel, "DEFAULT"),
                    OperatorName = Normalize(context.OperatorName, "未填写"),
                    RecipeName = Normalize(parameters.RecipeName, "默认配方"),
                    RecipeVersion = Normalize(parameters.RecipeVersion, "1.0"),
                    PlcCycleId = context.PlcCycleId,
                    Result = result.IsOk ? "OK" : "NG",
                    JudgementCode = result.JudgementCode,
                    JudgementReason = result.JudgementReason,
                    ProcessingTimeMs = result.ProcessingTimeMs,
                    NgImagePath = ngPath,
                    ExtraValues = result.ExtraValues
                });

                auditLog.Record(
                    "INSPECTION",
                    result.IsOk ? "OK" : "NG",
                    $"scheme={processor.Key}; batch={context.BatchNumber}; product={context.ProductModel}; " +
                    $"recipe={parameters.RecipeName} v{parameters.RecipeVersion}; " +
                    $"cycle={context.PlcCycleId ?? "MANUAL"}; code={result.JudgementCode}");
                return new InspectionExecution(processingResult, true, null);
            }
            catch (Exception exception)
            {
                ApplicationLogService.Error("检测完成，但追溯数据保存失败。", exception);
                return new InspectionExecution(processingResult, false, exception.Message);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static string Normalize(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    public void Dispose() => gate.Dispose();
}

public sealed record InspectionContext(
    string? BatchNumber,
    string? ProductModel,
    string? OperatorName,
    string? PlcCycleId);

public sealed record InspectionExecution(
    VisionProcessingResult ProcessingResult,
    bool HistorySaved,
    string? HistoryError);
