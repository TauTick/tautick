using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed class RecordedDayCache(string directory)
{
    // Change when bar rules, coverage or the replay-boundary calculation changes.
    public const int CalculationVersion = 2;

    public async Task<(RecordedDay Day, bool CacheHit)> OpenAsync(Stream input, string? symbol, CancellationToken stop)
    {
        string revision = await IdentifyAsync(input, stop).ConfigureAwait(false);
        string prefix = Path.Combine(directory, $"v{CalculationVersion}-{revision}-");
        string singleContract = prefix + "single.json";
        string? named = symbol is null ? null : prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(symbol))) + ".json";
        Directory.CreateDirectory(directory);
        // A uniquely mapped recording has one entry regardless of whether the caller
        // typed its symbol. A blank request must never pick a named multi-contract entry.
        string path = named is null || File.Exists(singleContract) ? singleContract : named;
        if (File.Exists(path))
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var day = await JsonSerializer.DeserializeAsync<RecordedDay>(file, cancellationToken: stop).ConfigureAwait(false);
                if (day?.Revision == revision && (symbol is null || day.Symbol == symbol))
                    return (day, true);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or OverflowException)
            {
                // Rebuild an unreadable entry using the recording.
            }
        }

        stop.ThrowIfCancellationRequested();
        var reader = new DatabentoMboReader(input, symbol, cancellation: stop);
        var imported = RecordedDay.Import(reader, reader.DayStartUtc, revision, stop);
        path = reader.HasSingleContract ? singleContract : named!;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(output, imported, cancellationToken: stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            return (imported, false);
        }
        finally { File.Delete(temporary); }
    }

    public static async Task<string> IdentifyAsync(Stream input, CancellationToken stop)
    {
        input.Position = 0;
        string revision = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, stop).ConfigureAwait(false));
        input.Position = 0;
        return revision;
    }
}
