using System.Globalization;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using TauTick.MarketData;

namespace TauTick.ReplayInspector;

public partial class InspectorWindow
{
    private readonly SyntheticRecipeStore recipes;

    private void ConfigureSyntheticControls()
    {
        GenerateSynthetic.Click += async (_, _) =>
        {
            var recipe = await new SyntheticRecipeDialog().ShowDialog<SyntheticRecipe?>(this);
            if (recipe is not null && !closing) await GenerateAsync(recipe);
        };
        PickRecipe.Click += async (_, _) => await PickRecipeAsync();
        FirstDay.Click += async (_, _) =>
        {
            if (daySource is GeneratedInspectorDay current) await OpenDateAsync(current.Recipe.FirstDay);
        };
        LastDay.Click += async (_, _) =>
        {
            if (daySource is GeneratedInspectorDay current) await OpenDateAsync(current.Recipe.LastDay);
        };
        OpenDate.Click += async (_, _) => await OpenEnteredDateAsync();
        BrowseDate.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await OpenEnteredDateAsync(); }
        };
    }

    internal Task GenerateAsync(SyntheticRecipe recipe) =>
        StartDayLoad("generated day", () => new GeneratedInspectorDay(recipe, recipe.FirstDay), saveRecipe: true);

    internal Task OpenRecipeAsync(string path) => StartDayLoad(Path.GetFileName(path), () =>
    {
        var recipe = SyntheticRecipeStore.Read(path);
        return new GeneratedInspectorDay(recipe, recipe.FirstDay);
    });

    private async Task PickRecipeAsync()
    {
        try
        {
            var folder = Directory.Exists(recipes.DirectoryPath)
                ? await StorageProvider.TryGetFolderFromPathAsync(recipes.DirectoryPath) : null;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open synthetic recipe",
                SuggestedStartLocation = folder,
                FileTypeFilter = [new("Synthetic recipes") { Patterns = ["*.json"] }]
            });
            if (files.Count == 0 || closing) return;
            string path = files[0].TryGetLocalPath() ?? throw new IOException("Select a local recipe file.");
            await OpenRecipeAsync(path);
        }
        catch (Exception error) { notice = error.Message; }
    }

    private void SetRecipeNavigation(GeneratedInspectorDay? generated)
    {
        RecipeNavigation.IsVisible = generated is not null;
        if (generated is null) return;
        var recipe = generated.Recipe;
        int count = recipe.LastDay.DayNumber - recipe.FirstDay.DayNumber + 1;
        RecipeRange.Text = FormattableString.Invariant(
            $"{recipe.FirstDay:yyyy-MM-dd} – {recipe.LastDay:yyyy-MM-dd} UTC  ·  {count} {(count == 1 ? "day" : "days")}  ·  Seed {recipe.Seed}");
        BrowseDate.Text = generated.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private Task OpenEnteredDateAsync()
    {
        if (DateOnly.TryParseExact(BrowseDate.Text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            return OpenDateAsync(date);
        CancelDayLoad();
        notice = "Enter the UTC day as YYYY-MM-DD.";
        Refresh();
        return Task.CompletedTask;
    }

    private Task OpenDateAsync(DateOnly date) => daySource is GeneratedInspectorDay current
        ? StartDayLoad(FormattableString.Invariant($"{date:yyyy-MM-dd} UTC"), () => new GeneratedInspectorDay(current.Recipe, date))
        : Task.CompletedTask;
}
