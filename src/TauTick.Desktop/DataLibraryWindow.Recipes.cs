using Avalonia.Platform.Storage;
using TauTick.MarketData;

namespace TauTick.Desktop;

internal sealed partial class DataLibraryWindow
{
    internal RecipeFile? SelectedRecipe { get; private set; }

    private void ConnectRecipes()
    {
        Synthetic.Click += async (_, _) =>
        {
            Recordings.IsVisible = false;
            Recipes.IsVisible = true;
            await RefreshRecipes();
            if (!closed) Generate.Focus();
        };
        Back.Click += (_, _) => BackToRecordings();
        Generate.Click += async (_, _) =>
        {
            var dialog = new SyntheticRecipeDialog();
            if (await dialog.ShowDialog<SyntheticRecipe?>(this) is { } recipe)
                await RefreshRecipes((store, stop) => store.Save(recipe, stop));
        };
        ImportRecipe.Click += async (_, _) =>
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new()
                {
                    Title = "Open synthetic recipe",
                    FileTypeFilter = [new("TauTick recipe") { Patterns = ["*.json"] }]
                });
                if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
                    await RefreshRecipes((store, stop) => store.Save(SyntheticRecipeStore.Read(path), stop));
            }
            catch (Exception ex) { RecipeStatus.Text = $"Cannot open recipe. {ex.Message}"; }
        };
        RecipeList.SelectionChanged += (_, _) =>
        {
            ChooseDate.IsEnabled = RecipeList.SelectedItem is RecipeFile { Recipe: not null };
            RemoveRecipe.IsEnabled = RecipeList.SelectedItem != null;
        };
        RemoveRecipe.Click += async (_, _) =>
        {
            if (RecipeList.SelectedItem is RecipeFile file)
                await RefreshRecipes((store, stop) => { stop.ThrowIfCancellationRequested(); store.Remove(file); return null; });
        };
        ChooseDate.Click += (_, _) =>
        {
            if (RecipeList.SelectedItem is not RecipeFile { Recipe: not null } file) return;
            SelectedRecipe = file;
            Close();
        };
    }

    private void BackToRecordings()
    {
        Recipes.IsVisible = false;
        Recordings.IsVisible = true;
        Synthetic.Focus();
    }

    private async Task RefreshRecipes(Func<SyntheticRecipeStore, CancellationToken, string?>? change = null)
    {
        if (closed || active != null) return;
        using var operation = new CancellationTokenSource();
        active = operation;
        var stop = operation.Token;
        RecipeStatus.Text = "Reading recipes…";
        Recipes.IsEnabled = false;
        try
        {
            var (items, selected) = await Task.Run(() =>
            {
                var store = SyntheticRecipeStore.ForProfile(root);
                var path = change?.Invoke(store, stop);
                return (store.List(stop), path);
            }, stop);
            if (closed) return;
            RecipeList.ItemsSource = items;
            RecipeList.SelectedItem = items.FirstOrDefault(item => item.Path == selected) ?? items.FirstOrDefault();
            if (RecipeList.SelectedItem is { } item) RecipeList.ScrollIntoView(item);
            RecipeStatus.Text = change != null && selected == null
                ? "Moved to SyntheticRecipes/Removed. Open the recipe again to restore it."
                : items.Count == 0 ? "No saved recipes yet." : "Select a recipe and choose a date to open a chart.";
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { RecipeStatus.Text = "Canceled."; }
        catch (Exception ex) { RecipeStatus.Text = $"Cannot update recipes. {ex.Message}"; }
        finally
        {
            active = null;
            Recipes.IsEnabled = true;
        }
    }
}
