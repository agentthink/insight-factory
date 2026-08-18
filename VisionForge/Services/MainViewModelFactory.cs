using VisionForge.Camera;
using VisionForge.ViewModels;
using VisionForge.Vision;
using VisionForge.Plc;

namespace VisionForge.Services;

/// <summary>应用唯一的组合入口，集中创建共享服务并管理其生命周期。</summary>
public static class MainViewModelFactory
{
    public static MainViewModel Create(
        ApplicationOptions? options = null,
        ICameraFactory? cameraFactory = null,
        Func<ICamera, string, CameraAcquisitionService>? createAcquisitionService = null)
    {
        var session = new ApplicationSession(
            options ?? ApplicationOptions.CreateDefault(),
            cameraFactory ?? new DefaultCameraFactory(new MvsHikCameraSessionFactory()),
            createAcquisitionService);
        return new MainViewModel(
            session.Inspection,
            session.History,
            session.Plc,
            session.Diagnostics,
            session);
    }

    private sealed class ApplicationSession : IDisposable
    {
        private readonly CancellationTokenSource lifetimeCancellation = new();
        private readonly InspectionRunner inspectionRunner;
        private bool disposed;

        public ApplicationSession(
            ApplicationOptions options,
            ICameraFactory cameraFactory,
            Func<ICamera, string, CameraAcquisitionService>? createAcquisitionService)
        {
            var historyService = new InspectionHistoryService(options.HistoryDatabasePath);
            var ngImageStorage = new NgImageStorageService(options.NgImageDirectory);
            var auditLog = new AuditLogService(options.AuditDirectory);
            var processorCatalog = new ProcessorCatalogService(
                historyService,
                options.PluginsDirectory,
                new ContourVisionProcessor());
            var recipeLibrary = new RecipeLibraryService(
                options.RecipeDirectory,
                new VisionRecipeService());
            var cameraConfiguration = new CameraConfigurationService();
            try { recipeLibrary.SeedDefault(options.DefaultRecipePath); }
            catch (Exception exception) { ApplicationLogService.Error("初始化默认配方失败。", exception); }

            inspectionRunner = new InspectionRunner(historyService, ngImageStorage, auditLog);
            Inspection = new InspectionWorkspaceViewModel(
                processorCatalog,
                inspectionRunner,
                cameraFactory,
                cameraConfiguration,
                recipeLibrary,
                auditLog,
                lifetimeCancellation.Token,
                createAcquisitionService);
            History = new HistoryViewModel(
                historyService,
                ngImageStorage,
                processorCatalog,
                auditLog,
                options.NgImageRetentionDays,
                message => Inspection.StatusText = message);
            Plc = new PlcViewModel(new PlcSessionService(new HslPlcDeviceFactory()), new PlcStorageService(options.PlcDirectory), auditLog);
            Diagnostics = new DiagnosticsViewModel(
                new SystemDiagnosticsService(
                    options.DataRoot,
                    options.DefaultRecipePath,
                    historyService),
                message => Inspection.StatusText = message);

            Inspection.ReportPluginScan(processorCatalog.Scan());
        }

        public InspectionWorkspaceViewModel Inspection { get; }
        public HistoryViewModel History { get; }
        public PlcViewModel Plc { get; }
        public DiagnosticsViewModel Diagnostics { get; }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            lifetimeCancellation.Cancel();
            Plc.Dispose();
            History.Dispose();
            Inspection.Dispose();
            inspectionRunner.Dispose();
            lifetimeCancellation.Dispose();
        }
    }
}
