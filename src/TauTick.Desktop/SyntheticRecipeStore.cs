using System.Text.Json;
using TauTick.MarketData;

namespace TauTick.Desktop;

internal sealed record RecipeFile(string Path, SyntheticRecipe? Recipe, string? Problem = null)
{
    internal string Label => Recipe is { } recipe ? FormattableString.Invariant(
        $"Synthetic · Seed {recipe.Seed} · {recipe.FirstDay:yyyy-MM-dd} – {recipe.LastDay:yyyy-MM-dd}") : "Invalid recipe";

    public override string ToString() => Recipe is { } recipe
        ? $"{recipe.Instrument} · {Label} · {recipe.LastDay.DayNumber - recipe.FirstDay.DayNumber + 1} {(recipe.FirstDay == recipe.LastDay ? "day" : "days")}"
        : $"{System.IO.Path.GetFileName(Path)} · {Problem}";
}

internal sealed class SyntheticRecipeStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };

    public string DirectoryPath { get; } = directory;

    internal static SyntheticRecipeStore ForProfile(string root) => new(Path.Combine(root, "SyntheticRecipes"));

    internal IReadOnlyList<RecipeFile> List(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        string[] paths;
        try { paths = Directory.GetFiles(DirectoryPath, "*.json"); }
        catch (DirectoryNotFoundException) when (!File.Exists(DirectoryPath)) { return []; }
        var results = new List<RecipeFile>();
        foreach (var path in paths.Order(StringComparer.Ordinal))
        {
            stop.ThrowIfCancellationRequested();
            try { results.Add(new(path, Read(path))); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                results.Add(new(path, null, ex.Message));
            }
        }
        return results;
    }

    // Only move the managed copy. Users can recover it with Open recipe.
    internal void Remove(RecipeFile entry)
    {
        if (Path.GetDirectoryName(entry.Path) != DirectoryPath) throw new InvalidDataException("Unknown recipe path.");
        var removed = Directory.CreateDirectory(Path.Combine(DirectoryPath, "Removed"));
        File.Move(entry.Path, Path.Combine(removed.FullName, $"{Guid.NewGuid():N}-{Path.GetFileName(entry.Path)}"));
    }

    public string Save(SyntheticRecipe recipe, CancellationToken stop)
    {
        string name = FormattableString.Invariant(
            $"{recipe.Instrument}-v{recipe.GeneratorVersion}-{recipe.FirstDay:yyyy-MM-dd}_{recipe.LastDay:yyyy-MM-dd}-seed{recipe.Seed}.json");
        Directory.CreateDirectory(DirectoryPath);
        string path = Path.Combine(DirectoryPath, name);
        stop.ThrowIfCancellationRequested();
        if (File.Exists(path))
        {
            if (Read(path) == recipe) return path;
            throw new InvalidDataException("A different recipe already uses that name. Check the saved recipes.");
        }
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, recipe, Json);
            stop.ThrowIfCancellationRequested();
            File.Move(temporary, path);
            return path;
        }
        finally { File.Delete(temporary); }
    }

    public static SyntheticRecipe Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Read(file);
    }

    internal static SyntheticRecipe Read(Stream file)
    {
        try
        {
            return JsonSerializer.Deserialize<SyntheticRecipe>(file, Json)
                ?? throw new InvalidDataException("The selected recipe is empty.");
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Select a TauTick recipe with a generator version, seed, instrument and ISO dates.", error);
        }
    }
}
