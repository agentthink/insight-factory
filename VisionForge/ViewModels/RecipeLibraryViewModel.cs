using System.Collections.ObjectModel;
using VisionForge.Commands;
using VisionForge.Contracts;
using VisionForge.Models;
using VisionForge.Services;

namespace VisionForge.ViewModels;

/// <summary>配方库列表、新建、选择和保存流程。</summary>
public sealed class RecipeLibraryViewModel : ViewModelBase, IDisposable
{
    private readonly RecipeLibraryService libraryService;
    private readonly ProcessorCatalogService processorCatalog;
    private readonly RecipeEditorViewModel editor;
    private readonly Func<IVisionProcessor?> getSelectedProcessor;
    private readonly AuditLogService auditLog;
    private readonly Action<string> reportStatus;
    private RecipeLibraryRowViewModel? selectedItem;
    private bool isCreating;
    private bool selectedRecipeLoaded;

    public RecipeLibraryViewModel(
        RecipeLibraryService libraryService,
        ProcessorCatalogService processorCatalog,
        RecipeEditorViewModel editor,
        Func<IVisionProcessor?> getSelectedProcessor,
        AuditLogService auditLog,
        Action<string> reportStatus)
    {
        this.libraryService = libraryService;
        this.processorCatalog = processorCatalog;
        this.editor = editor;
        this.getSelectedProcessor = getSelectedProcessor;
        this.auditLog = auditLog;
        this.reportStatus = reportStatus;
        NewCommand = new RelayCommand(New, () => getSelectedProcessor() is not null);
        SaveCommand = new RelayCommand(Save, () => isCreating || selectedRecipeLoaded);
        RefreshCommand = new RelayCommand(Refresh);
        processorCatalog.Changed += OnProcessorCatalogChanged;
        Refresh();
    }

    public ObservableCollection<RecipeLibraryRowViewModel> Items { get; } = new();
    public RelayCommand NewCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public bool IsRecipeNameReadOnly => !isCreating;

    public RecipeLibraryRowViewModel? SelectedItem
    {
        get => selectedItem;
        set
        {
            RecipeLibraryRowViewModel? previous = selectedItem;
            if (!SetProperty(ref selectedItem, value)) return;
            if (value is null)
            {
                selectedRecipeLoaded = false;
                SaveCommand.RaiseCanExecuteChanged();
                return;
            }
            if (!LoadSelected(value)) SetSelectedSilently(previous);
        }
    }

    public void OnProcessorChanged()
    {
        NewCommand.RaiseCanExecuteChanged();
        isCreating = false;
        selectedRecipeLoaded = false;
        SetSelectedSilently(null);
        OnPropertyChanged(nameof(IsRecipeNameReadOnly));
        SaveCommand.RaiseCanExecuteChanged();
    }

    private void New()
    {
        IVisionProcessor? processor = getSelectedProcessor();
        if (processor is null)
        {
            reportStatus("请先选择检测方案。");
            return;
        }
        SetSelectedSilently(null);
        editor.Configure(processor.RecipeFields);
        editor.RecipeName = string.Empty;
        isCreating = true;
        selectedRecipeLoaded = false;
        OnPropertyChanged(nameof(IsRecipeNameReadOnly));
        SaveCommand.RaiseCanExecuteChanged();
        reportStatus($"正在为“{processor.Name}”新建配方，请填写名称和参数后保存。");
    }

    private void Save()
    {
        try
        {
            IVisionProcessor processor = getSelectedProcessor()
                ?? throw new InvalidOperationException("请先选择检测方案。");
            RecipeParameters parameters = editor.Read();
            RecipeLibraryItem saved;
            if (isCreating)
            {
                saved = libraryService.Create(processor.Key, parameters);
            }
            else
            {
                RecipeLibraryRowViewModel row = selectedItem
                    ?? throw new InvalidOperationException("请先从配方库选择要修改的配方。");
                if (!string.Equals(processor.Key, row.Item.ProcessorKey, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("当前检测方案与所选配方不一致。");
                saved = libraryService.Update(row.Item, parameters);
            }

            auditLog.Record("RECIPE_SAVE", "SUCCESS",
                $"name={parameters.RecipeName}; version={parameters.RecipeVersion}; file={saved.FileName}");
            isCreating = false;
            selectedRecipeLoaded = true;
            ReloadItems(saved.FileName);
            OnPropertyChanged(nameof(IsRecipeNameReadOnly));
            SaveCommand.RaiseCanExecuteChanged();
            reportStatus($"配方已保存：{saved.RecipeName}");
        }
        catch (Exception exception)
        {
            reportStatus($"保存配方失败：{exception.Message}");
        }
    }

    private bool LoadSelected(RecipeLibraryRowViewModel row)
    {
        selectedRecipeLoaded = false;
        SaveCommand.RaiseCanExecuteChanged();
        try
        {
            VisionRecipe recipe = libraryService.Load(row.Item);
            IVisionProcessor processor = processorCatalog.Find(recipe.ProcessorKey)
                ?? throw new InvalidOperationException($"检测方案 {recipe.ProcessorKey} 尚未加载，无法编辑该配方。");
            IVisionProcessor current = getSelectedProcessor()
                ?? throw new InvalidOperationException("当前相机未绑定可用检测方案。");
            if (!string.Equals(current.Key, recipe.ProcessorKey, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("配方方案与当前相机绑定方案不一致，请先选择绑定该方案的相机。");
            recipe.Parameters.Validate(processor.RecipeFields);
            editor.Apply(recipe.Parameters);

            isCreating = false;
            selectedRecipeLoaded = true;
            OnPropertyChanged(nameof(IsRecipeNameReadOnly));
            SaveCommand.RaiseCanExecuteChanged();
            auditLog.Record("RECIPE_LOAD", "SUCCESS",
                $"name={recipe.Parameters.RecipeName}; version={recipe.Parameters.RecipeVersion}; file={row.Item.FileName}");
            reportStatus($"配方已加载：{recipe.Parameters.RecipeName}");
            return true;
        }
        catch (Exception exception)
        {
            reportStatus($"加载配方失败：{exception.Message}");
            return false;
        }
    }

    private void Refresh()
    {
        string? selectedFileName = selectedItem?.Item.FileName;
        ReloadItems(selectedFileName);
    }

    private void ReloadItems(string? selectedFileName)
    {
        RecipeLibraryScanResult result = libraryService.Scan();
        Items.Clear();
        foreach (RecipeLibraryItem item in result.Items)
        {
            string processorName = processorCatalog.Find(item.ProcessorKey)?.Name ?? item.ProcessorKey;
            Items.Add(new RecipeLibraryRowViewModel(item, processorName));
        }
        RecipeLibraryRowViewModel? selection = Items.FirstOrDefault(x =>
            string.Equals(x.Item.FileName, selectedFileName, StringComparison.OrdinalIgnoreCase));
        SetSelectedSilently(selection);
        if (selectedFileName is not null && selection is null)
        {
            selectedRecipeLoaded = false;
            SaveCommand.RaiseCanExecuteChanged();
        }
        if (result.Failures.Count > 0)
            reportStatus("部分配方无法读取：" + string.Join("；", result.Failures));
    }

    private void SetSelectedSilently(RecipeLibraryRowViewModel? value)
    {
        selectedItem = value;
        OnPropertyChanged(nameof(SelectedItem));
    }

    private void OnProcessorCatalogChanged() => ReloadItems(selectedItem?.Item.FileName);

    public void Dispose() => processorCatalog.Changed -= OnProcessorCatalogChanged;
}

public sealed class RecipeLibraryRowViewModel
{
    public RecipeLibraryRowViewModel(RecipeLibraryItem item, string processorName)
    {
        Item = item;
        ProcessorName = processorName;
    }

    internal RecipeLibraryItem Item { get; }
    public string RecipeName => Item.RecipeName;
    public string ProcessorName { get; }
    public string RecipeVersion => Item.RecipeVersion;
    public DateTime LastModified => Item.LastModified;
}
