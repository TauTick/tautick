using System.Text.Json;
using TauTick.MarketData;

namespace TauTick.ReplayInspector;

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

    public string Save(SyntheticRecipe recipe, CancellationToken stop)
    {
        string name = FormattableString.Invariant(
            $"{recipe.Instrument}-v{recipe.GeneratorVersion}-{recipe.FirstDay:yyyy-MM-dd}_{recipe.LastDay:yyyy-MM-dd}-seed{recipe.Seed}.json");
        Directory.CreateDirectory(DirectoryPath);
        string path = Path.Combine(DirectoryPath, name);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, recipe, Json);
            stop.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            return path;
        }
        finally { File.Delete(temporary); }
    }

    public static SyntheticRecipe Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            return JsonSerializer.Deserialize<SyntheticRecipe>(file, Json)
                ?? throw new InvalidDataException("The selected recipe is empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Select a TauTick recipe with a generator version, seed, instrument and ISO dates.", error);
        }
    }
}
