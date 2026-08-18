using System.Collections.ObjectModel;
using System.Windows;
using VisionForge.Contracts;

namespace VisionForge.ViewModels;

/// <summary>根据当前检测方案声明动态生成并读取配方字段。</summary>
public sealed class RecipeEditorViewModel : ViewModelBase
{
    private IReadOnlyList<RecipeFieldDefinition> definitions = [];
    private string recipeName = "默认配方";
    private string recipeVersion = "1.0";

    public ObservableCollection<RecipeFieldViewModel> Fields { get; } = new();
    public string RecipeName { get => recipeName; set => SetProperty(ref recipeName, value); }
    public string RecipeVersion { get => recipeVersion; set => SetProperty(ref recipeVersion, value); }

    public void Configure(IReadOnlyList<RecipeFieldDefinition> fields)
    {
        definitions = fields ?? [];
        RecipeName = "默认配方";
        RecipeVersion = "1.0";
        Fields.Clear();
        foreach (RecipeFieldDefinition field in definitions)
            Fields.Add(new RecipeFieldViewModel(field, field.DefaultValue));
    }

    public RecipeParameters Read()
    {
        var values = Fields.ToDictionary(x => x.Definition.Name, x => x.Value, StringComparer.Ordinal);
        var recipe = new RecipeParameters(RecipeName, RecipeVersion, values);
        recipe.Validate(definitions);
        return recipe;
    }

    public void Apply(RecipeParameters recipe)
    {
        recipe.Validate(definitions);
        RecipeName = recipe.RecipeName;
        RecipeVersion = recipe.RecipeVersion;
        foreach (RecipeFieldViewModel field in Fields)
            field.Value = recipe.Values[field.Definition.Name];
    }

    public bool TrySetRoi(int x, int y, int width, int height)
    {
        Dictionary<string, RecipeFieldViewModel> fields = Fields.ToDictionary(
            item => item.Definition.Name, StringComparer.Ordinal);
        string[] required = ["is_roi_enabled", "roi_x", "roi_y", "roi_width", "roi_height"];
        if (required.Any(name => !fields.ContainsKey(name))) return false;
        fields["is_roi_enabled"].BooleanValue = true;
        fields["roi_x"].Value = x.ToString(System.Globalization.CultureInfo.InvariantCulture);
        fields["roi_y"].Value = y.ToString(System.Globalization.CultureInfo.InvariantCulture);
        fields["roi_width"].Value = width.ToString(System.Globalization.CultureInfo.InvariantCulture);
        fields["roi_height"].Value = height.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }
}

public sealed class RecipeFieldViewModel : ViewModelBase
{
    private string value;

    public RecipeFieldViewModel(RecipeFieldDefinition definition, string value)
    {
        Definition = definition;
        this.value = value;
    }

    public RecipeFieldDefinition Definition { get; }
    public IReadOnlyList<string> Options => Definition.Options ?? [];
    public Visibility TextVisibility => Definition.Type is RecipeFieldType.Text or RecipeFieldType.Integer or RecipeFieldType.Real
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BooleanVisibility => Definition.Type == RecipeFieldType.Boolean
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EnumVisibility => Definition.Type == RecipeFieldType.Enum
        ? Visibility.Visible : Visibility.Collapsed;

    public string Value
    {
        get => value;
        set
        {
            if (!SetProperty(ref this.value, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(BooleanValue));
        }
    }

    public bool BooleanValue
    {
        get => bool.TryParse(Value, out bool result) && result;
        set => Value = value.ToString().ToLowerInvariant();
    }
}
