using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

/// <summary>End of observed file indexing is independent of the chosen contract’s published exchange time.</summary>
public sealed record CachedRecording(RecordedDay Day, ulong? LastFileIndexNanoseconds)
{
    public ulong? FirstFileIndexNanoseconds { get; init; }
    public bool AllRecordsIndexed { get; init; }
    [System.Text.Json.Serialization.JsonRequired]
    public ulong? FirstSelectedEventNanoseconds { get; init; }
    [System.Text.Json.Serialization.JsonRequired]
    public ulong? LastSelectedEventNanoseconds { get; init; }
}

public sealed class RecordedDayCache(string directory)
{
    // Initial same-channel notices can move the first crossing and all dependent corrections.
    public const int CalculationVersion = 9;

    public async Task<(RecordedDay Day, bool CacheHit)> OpenAsync(Stream input, string? symbol, CancellationToken stop, uint? instrumentId = null)
    {
        var (recording, hit) = await OpenRecordingAsync(input, symbol, stop, instrumentId).ConfigureAwait(false);
        return (recording.Day, hit);
    }

    public async Task<(CachedRecording Recording, bool CacheHit)> OpenRecordingAsync(Stream input, string? symbol,
        CancellationToken stop, uint? instrumentId = null, string? expectedRevision = null)
    {
        string revision = await IdentifyAsync(input, stop).ConfigureAwait(false);
        if (expectedRevision is not null && !string.Equals(expectedRevision, revision, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Recording changed. Select the complete set again to accept the current files.");
        string prefix = Path.Combine(directory, $"v{CalculationVersion}-{revision}-");
        string singleContract = prefix + "single.json";
        string? named = (symbol, instrumentId) switch
        {
            (null, null) => null,
            (null, { } id) => prefix + FormattableString.Invariant($"id-{id}.json"),
            _ => prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                instrumentId.HasValue ? FormattableString.Invariant($"{symbol}/{instrumentId}") : symbol!))) + ".json"
        };
        Directory.CreateDirectory(directory);
        // A uniquely mapped recording has one entry regardless of whether the caller
        // typed its symbol. A blank request must never pick a named multi-contract entry.
        string path = named is null || File.Exists(singleContract) ? singleContract : named;
        if (File.Exists(path))
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var recording = await JsonSerializer.DeserializeAsync<CachedRecording>(file, cancellationToken: stop).ConfigureAwait(false);
                if (recording?.Day is { } day && day.Revision == revision && (symbol is null || day.Symbol == symbol)
                    && (instrumentId is null || day.InstrumentId == instrumentId))
                    return (recording, true);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or OverflowException)
            {
                // Rebuild an unreadable entry using the recording.
            }
        }

        stop.ThrowIfCancellationRequested();
        // A local file can change between the cache lookup and decoding. Hash the bytes
        // consumed by the streaming importer before publishing under the lookup revision.
        using var digest = SHA256.Create();
        using var verified = new CryptoStream(input, digest, CryptoStreamMode.Read, leaveOpen: true);
        var reader = new DatabentoMboReader(verified, symbol, cancellation: stop, instrumentId: instrumentId);
        var imported = RecordedDay.Import(reader, reader.DayStartUtc, revision, stop);
        if (verified.ReadByte() != -1 || Convert.ToHexStringLower(digest.Hash!) != revision)
            throw new InvalidDataException("Recording changed during import. Open the recording again.");
        var entry = new CachedRecording(imported, reader.LastFileIndexNanoseconds)
        {
            FirstFileIndexNanoseconds = reader.FirstFileIndexNanoseconds,
            FirstSelectedEventNanoseconds = reader.FirstSelectedEventNanoseconds,
            LastSelectedEventNanoseconds = reader.LastSelectedEventNanoseconds,
            AllRecordsIndexed = reader.AllRecordsIndexed
        };
        path = reader.HasSingleContract ? singleContract : named!;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(output, entry, cancellationToken: stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            return (entry, false);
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
