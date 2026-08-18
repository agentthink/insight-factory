using VisionForge.Contracts;
using VisionForge.Models;
using VisionForge.Services;
using VisionForge.Vision;
using VisionForge.ViewModels;
using Microsoft.Data.Sqlite;
using OpenCvSharp;
using Xunit;

namespace VisionForge.Tests;

public sealed class CoreFlowTests
{
    [Fact]
    public void Recipe_editor_builds_fields_from_processor_schema()
    {
        var fields = new RecipeFieldDefinition[]
        {
            new("threshold", "阈值", RecipeFieldType.Integer, "128", 0, 255),
            new("enabled", "启用", RecipeFieldType.Boolean, "true")
        };
        var editor = new RecipeEditorViewModel();
        editor.Configure(fields);
        Assert.Equal(2, editor.Fields.Count);
        Assert.Equal("128", editor.Read().Values["threshold"]);
        Assert.True(editor.Fields.Single(x => x.Definition.Name == "enabled").BooleanValue);
    }

    [Fact]
    public void Recipe_editor_modifications_are_read_immediately()
    {
        var editor = new RecipeEditorViewModel();
        editor.Configure([new RecipeFieldDefinition("mode", "模式", RecipeFieldType.Enum, "Fast", Options: ["Fast", "Accurate"])]);
        editor.Fields.Single().Value = "Accurate";
        Assert.Equal("Accurate", editor.Read().Values["mode"]);
    }

    [Fact]
    public void Application_options_derive_all_data_paths_from_one_root()
    {
        string root = Path.Combine(Path.GetTempPath(), $"options-{Guid.NewGuid():N}");
        ApplicationOptions options = ApplicationOptions.CreateDefault(root);
        Assert.Equal(Path.Combine(root, "Data", "inspection.db"), options.HistoryDatabasePath);
        Assert.Equal(Path.Combine(root, "NGImages"), options.NgImageDirectory);
        Assert.Equal(Path.Combine(root, "Logs", "Audit"), options.AuditDirectory);
        Assert.Equal(Path.Combine(root, "Recipes"), options.RecipeDirectory);
    }

    [Fact]
    public void Main_view_model_composes_independent_feature_models()
    {
        string root = Path.Combine(Path.GetTempPath(), $"main-vm-{Guid.NewGuid():N}");
        string plugins = Path.Combine(root, "plugins");
        Directory.CreateDirectory(plugins);
        try
        {
            var options = new ApplicationOptions(
                root,
                plugins,
                Path.Combine(root, "default-recipe.json"));
            using var viewModel = MainViewModelFactory.Create(options);
            Assert.NotNull(viewModel.Inspection);
            Assert.NotNull(viewModel.History);
            Assert.NotNull(viewModel.Plc);
            Assert.NotNull(viewModel.Diagnostics);
            Assert.Single(viewModel.Inspection.AvailableProcessors);
        }
        finally
        {
            try { Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Recipe_round_trips_processor_and_dynamic_values()
    {
        string path = Path.Combine(Path.GetTempPath(), $"recipe-{Guid.NewGuid():N}.json");
        try
        {
            var parameters = new RecipeParameters(
                "测试", "1", new Dictionary<string, string> { ["enabled_formats"] = "QR_CODE" });
            var service = new VisionRecipeService();
            service.Save(path, "BarcodeVisionProcessor", parameters);
            VisionRecipe loaded = service.Load(path);
            Assert.Equal("BarcodeVisionProcessor", loaded.ProcessorKey);
            Assert.Equal("QR_CODE", loaded.Parameters.Values["enabled_formats"]);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Recipe_load_rejects_a_different_processor()
    {
        string path = Path.Combine(Path.GetTempPath(), $"recipe-{Guid.NewGuid():N}.json");
        try
        {
            var service = new VisionRecipeService();
            service.Save(path, "BarcodeVisionProcessor", new RecipeParameters("测试", "1", new Dictionary<string, string>()));
            Assert.Throws<InvalidOperationException>(() => service.Load(path, "ContourVisionProcessor"));
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Recipe_library_seeds_default_only_when_empty()
    {
        string root = CreateTemporaryDirectory("recipe-library");
        try
        {
            string defaultPath = Path.Combine(root, "default.json");
            var writer = new VisionRecipeService();
            writer.Save(defaultPath, "ContourVisionProcessor",
                new RecipeParameters("默认圆形零件", "1.0", new Dictionary<string, string>()));
            var library = new RecipeLibraryService(Path.Combine(root, "library"), writer);

            Assert.True(library.SeedDefault(defaultPath));
            Assert.False(library.SeedDefault(defaultPath));
            RecipeLibraryItem item = Assert.Single(library.Scan().Items);
            Assert.Equal("默认圆形零件", item.RecipeName);
        }
        finally { TryDeleteDirectory(root); }
    }

    [Fact]
    public void Recipe_library_enforces_names_per_processor()
    {
        string root = CreateTemporaryDirectory("recipe-library");
        try
        {
            var library = new RecipeLibraryService(root);
            var parameters = new RecipeParameters("同名配方", "1", new Dictionary<string, string>());
            library.Create("ProcessorA", parameters);
            Assert.Throws<InvalidOperationException>(() => library.Create("ProcessorA", parameters));
            library.Create("ProcessorB", parameters);
            Assert.Equal(2, library.Scan().Items.Count);
        }
        finally { TryDeleteDirectory(root); }
    }

    [Fact]
    public void Recipe_library_updates_original_file_and_locks_name()
    {
        string root = CreateTemporaryDirectory("recipe-library");
        try
        {
            var library = new RecipeLibraryService(root);
            RecipeLibraryItem original = library.Create("ProcessorA",
                new RecipeParameters("配方A", "1", new Dictionary<string, string> { ["value"] = "old" }));
            RecipeLibraryItem updated = library.Update(original,
                new RecipeParameters("配方A", "2", new Dictionary<string, string> { ["value"] = "new" }));
            Assert.Equal(original.FileName, updated.FileName);
            Assert.Equal("2", library.Load(updated).Parameters.RecipeVersion);
            Assert.Throws<InvalidOperationException>(() => library.Update(updated,
                new RecipeParameters("改名", "2", new Dictionary<string, string>())));
        }
        finally { TryDeleteDirectory(root); }
    }

    [Fact]
    public void Recipe_library_rejects_outside_paths_and_reports_invalid_json()
    {
        string root = CreateTemporaryDirectory("recipe-library");
        try
        {
            var library = new RecipeLibraryService(root);
            File.WriteAllText(Path.Combine(root, "broken.json"), "not-json");
            RecipeLibraryScanResult scan = library.Scan();
            Assert.Empty(scan.Items);
            Assert.Single(scan.Failures);
            Assert.Throws<InvalidOperationException>(() => library.Load(new RecipeLibraryItem(
                "..\\outside.json", "ProcessorA", "越界", "1", DateTime.Now)));
        }
        finally { TryDeleteDirectory(root); }
    }

    [Fact]
    public void Recipe_library_selection_switches_processor_and_failed_load_preserves_editor()
    {
        string root = CreateTemporaryDirectory("recipe-library-vm");
        string plugins = Path.Combine(root, "plugins");
        Directory.CreateDirectory(plugins);
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "VisionForge.SamplePlugin.dll"),
                Path.Combine(plugins, "sample.dll"));
            var history = new InspectionHistoryService(Path.Combine(root, "history.db"));
            var catalog = new ProcessorCatalogService(history, plugins, new ContourVisionProcessor());
            catalog.Scan();
            IVisionProcessor contour = catalog.Find("ContourVisionProcessor")!;
            IVisionProcessor edge = catalog.Find("EdgeContourVisionProcessor")!;
            var service = new RecipeLibraryService(Path.Combine(root, "recipes"));
            service.Create(edge.Key, CreateRecipeFor(edge, "边缘配方"));
            service.Create(contour.Key, new RecipeParameters(
                "损坏字段配方", "1", new Dictionary<string, string>()));

            IVisionProcessor current = contour;
            var editor = new RecipeEditorViewModel();
            editor.Configure(contour.RecipeFields);
            string status = string.Empty;
            using var viewModel = new RecipeLibraryViewModel(
                service,
                catalog,
                editor,
                () => current,
                new AuditLogService(Path.Combine(root, "audit")),
                message => status = message);

            viewModel.SelectedItem = viewModel.Items.Single(x => x.RecipeName == "边缘配方");
            Assert.Equal(contour.Key, current.Key);
            Assert.Contains("当前相机绑定方案不一致", status);
            Assert.Equal("默认配方", editor.RecipeName);

            viewModel.SelectedItem = viewModel.Items.Single(x => x.RecipeName == "损坏字段配方");
            Assert.Equal(contour.Key, current.Key);
            Assert.Equal("默认配方", editor.RecipeName);
            Assert.StartsWith("加载配方失败：", status);
        }
        finally { TryDeleteDirectory(root); }
    }

    [Fact]
    public void Processor_contract_rejects_reserved_schema_column()
    {
        Assert.Throws<ArgumentException>(() => ProcessorContractValidator.Validate(
            "Test", "Test", [new ProcessorColumn("result", "结果", ProcessorColumnType.Text)], [], []));
    }

    [Theory]
    [InlineData("123", "列名")]
    [InlineData("select", "列名")]
    public void Processor_contract_rejects_invalid_sql_column_names(string column, string displayName)
    {
        Assert.Throws<ArgumentException>(() => ProcessorContractValidator.Validate(
            "Test", "Test", [new ProcessorColumn(column, displayName, ProcessorColumnType.Text)], [], []));
    }

    [Fact]
    public void Processor_contract_rejects_case_insensitive_duplicate_keys()
    {
        Assert.Throws<ArgumentException>(() => ProcessorContractValidator.Validate("test", "Test", [], [], ["Test"]));
    }

    [Fact]
    public void History_adds_new_columns_and_round_trips_values()
    {
        string path = Path.Combine(Path.GetTempPath(), $"history-{Guid.NewGuid():N}.db");
        try
        {
            var history = new InspectionHistoryService(path);
            history.RegisterProcessor("Test", [new ProcessorColumn("count", "数量", ProcessorColumnType.Integer)]);
            history.Initialize();
            history.RegisterProcessor("Test", [new ProcessorColumn("count", "数量", ProcessorColumnType.Integer), new ProcessorColumn("extra", "扩展", ProcessorColumnType.Real)]);
            history.Initialize();
            history.Save("Test", new InspectionRecord { InspectedAt = DateTimeOffset.Now, ExtraValues = new Dictionary<string, object?> { ["count"] = 1 } });
            InspectionRecord record = Assert.Single(history.Query("Test"));
            Assert.Equal("Test", record.ProcessorKey);
            Assert.Equal(1L, record.ExtraValues!["count"]);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void History_migrates_legacy_processor_key_column_without_losing_records()
    {
        string path = Path.Combine(Path.GetTempPath(), $"history-legacy-{Guid.NewGuid():N}.db");
        try
        {
            using (var connection = new SqliteConnection($"Data Source={path}"))
            {
                connection.Open();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE inspection_records_Test (id INTEGER PRIMARY KEY, processor_key TEXT NOT NULL, inspected_at TEXT NOT NULL, batch_number TEXT NOT NULL, product_model TEXT NOT NULL, operator_name TEXT NOT NULL, recipe_name TEXT NOT NULL, recipe_version TEXT NOT NULL, plc_cycle_id TEXT, result TEXT NOT NULL, judgement_code TEXT NOT NULL, judgement_reason TEXT NOT NULL, processing_time_ms REAL NOT NULL, ng_image_path TEXT); INSERT INTO inspection_records_Test VALUES (1, 'Test', '2026-01-01T00:00:00.0000000+00:00', 'B', 'P', 'O', 'R', '1', NULL, 'OK', 'OK', 'ok', 1.0, NULL);";
                command.ExecuteNonQuery();
            }
            var history = new InspectionHistoryService(path);
            history.RegisterProcessor("Test", []);
            history.Initialize();
            InspectionRecord record = Assert.Single(history.Query("Test"));
            Assert.Equal("Test", record.ProcessorKey);
            Assert.Equal("B", record.BatchNumber);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Csv_escapes_quotes_commas_and_newlines()
    {
        string path = Path.Combine(Path.GetTempPath(), $"history-{Guid.NewGuid():N}.csv");
        try
        {
            InspectionCsvExportService.Export(path, [new InspectionRecord
            {
                ProcessorKey = "Test", InspectedAt = DateTimeOffset.Now,
                JudgementReason = "a,\"b\"\nline"
            }]);
            Assert.Contains("\"a,\"\"b\"\"\nline\"", File.ReadAllText(path));
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Csv_exports_processor_result_fields_as_independent_columns()
    {
        string path = Path.Combine(Path.GetTempPath(), $"history-{Guid.NewGuid():N}.csv");
        try
        {
            var columns = new[] { new ProcessorColumn("score", "得分", ProcessorColumnType.Real) };
            InspectionCsvExportService.Export(path, [new InspectionRecord
            {
                ProcessorKey = "Test",
                InspectedAt = DateTimeOffset.Now,
                ExtraValues = new Dictionary<string, object?> { ["score"] = 98.5 }
            }], columns);
            string[] lines = File.ReadAllLines(path);
            Assert.EndsWith(",得分", lines[0]);
            Assert.EndsWith(",98.5000", lines[1]);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Plugin_scan_retries_a_dll_after_initial_load_failure()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"plugins-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string pluginPath = Path.Combine(directory, "retry.dll");
        try
        {
            File.WriteAllText(pluginPath, "not a dll");
            var registry = new VisionProcessorRegistry();
            PluginScanResult failed = registry.Scan(directory);
            Assert.Empty(failed.AddedProcessors);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "VisionForge.SamplePlugin.dll"), pluginPath, true);
            PluginScanResult retried = registry.Scan(directory);
            Assert.Single(retried.AddedProcessors);
        }
        finally
        {
            try { Directory.Delete(directory, true); }
            catch (IOException) { }
        }
    }


    [Fact]
    public async Task Inspection_runner_persists_complete_inspection_context()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"runner-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var history = new InspectionHistoryService(Path.Combine(directory, "history.db"));
            history.RegisterProcessor("TestProcessor", []);
            history.Initialize();
            using var runner = new InspectionRunner(
                history,
                new NgImageStorageService(Path.Combine(directory, "ng")),
                new AuditLogService(Path.Combine(directory, "audit")));
            using var source = new Mat(8, 8, MatType.CV_8UC3, Scalar.Black);

            InspectionExecution execution = await runner.RunAsync(
                new SuccessfulProcessor(),
                source,
                CreateRecipe(),
                new InspectionContext(" B001 ", " P001 ", " 张三 ", "46"));
            using (execution.ProcessingResult)
            {
                Assert.True(execution.HistorySaved);
                Assert.Null(execution.HistoryError);
            }

            InspectionRecord record = Assert.Single(history.Query("TestProcessor"));
            Assert.Equal("B001", record.BatchNumber);
            Assert.Equal("P001", record.ProductModel);
            Assert.Equal("张三", record.OperatorName);
            Assert.Equal("46", record.PlcCycleId);
            Assert.Equal("OK", record.Result);
            Assert.Single(Directory.EnumerateFiles(Path.Combine(directory, "audit"), "*.jsonl"));
        }
        finally
        {
            try { Directory.Delete(directory, true); }
            catch (IOException) { }
        }
    }

    private static RecipeParameters CreateRecipe() =>
        new("测试", "1", new Dictionary<string, string>());

    private static RecipeParameters CreateRecipeFor(IVisionProcessor processor, string name) =>
        new(name, "1", processor.RecipeFields.ToDictionary(x => x.Name, x => x.DefaultValue));

    private static string CreateTemporaryDirectory(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, true); }
        catch (IOException) { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
    }


    private sealed class SuccessfulProcessor : IVisionProcessor
    {
        public string Name => "测试方案";
        public string Key => "TestProcessor";
        public string? Description => null;
        public IReadOnlyList<ProcessorColumn> ResultColumns => [];
        public IReadOnlyList<RecipeFieldDefinition> RecipeFields => [];

        public VisionProcessingResult Process(Mat source, RecipeParameters parameters) => new(
            new InspectionResult
            {
                IsOk = true,
                JudgementCode = "OK",
                JudgementReason = "测试通过",
                ProcessingTimeMs = 1
            },
            source.Clone(),
            source.Clone(),
            source.Clone());
    }
}
