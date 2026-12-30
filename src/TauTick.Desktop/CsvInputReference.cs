using System.Security.Cryptography;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Desktop;

public sealed record SyntheticDayReference(DateOnly Date, string Revision);

/// <summary>Reference to the exact bytes accepted by an import, never embedded market data.</summary>
public sealed record CsvInputReference(string Path, string Sha256, long Length, string? Symbol = null, uint? InstrumentId = null)
{
    // A JSON file identifies the recipe. A completed-event cursor belongs to just one generated day.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SyntheticDayReference? SyntheticDay { get; init; }

    internal bool MatchesReplay(CsvInputReference other) => SyntheticDay is { } day
        ? other.SyntheticDay == day : other.SyntheticDay == null && MatchesContent(other);

    // Even a reader that ignores Recordings cannot verify the first path as the entire chart.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CsvInputReference[]? Recordings { get; init; }

    // Older multi-file anchors fingerprinted each receive day independently.
    // Once upgraded, incompatible bindings must stay incompatible on restart.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UsesSharedHistory { get; init; }

    // Include empty days at the edges without widening the set of verified paths.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RecordingDates? CalendarDates { get; init; }

    internal static CsvInputReference Selection(CsvInputReference[] recordings)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in recordings) hash.AppendData(Convert.FromHexString(file.Sha256));
        return new(recordings[0].Path, Convert.ToHexStringLower(hash.GetHashAndReset()), recordings.Sum(r => r.Length))
            { Recordings = recordings };
    }

    internal bool IsValid => ValidFile && (SyntheticDay is null ||
        Recordings is null && CalendarDates is null && !UsesSharedHistory && Symbol == SyntheticRecipe.Symbol &&
        InstrumentId == SyntheticRecipe.InstrumentId && !string.IsNullOrWhiteSpace(SyntheticDay.Revision)) &&
        (Recordings is null ||
        Recordings.Length >= 2 && Symbol is not null && InstrumentId.HasValue &&
        Recordings.All(r => r is { Recordings: null, SyntheticDay: null, ValidFile: true }) && Path == Recordings[0].Path &&
        MatchesContent(Selection(Recordings)));

    private bool ValidFile => !string.IsNullOrWhiteSpace(Path) && System.IO.Path.IsPathFullyQualified(Path) &&
        Length >= 0 && Sha256 is { Length: 64 } && Sha256.All(Uri.IsHexDigit);
    internal bool MatchesContent(CsvInputReference other) =>
        Length == other.Length && string.Equals(Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase);
}

internal static class CsvInputSnapshot
{
    public static async Task<(T Result, CsvInputReference? Input)> ReadAsync<T>(
        CsvFile file, Func<Stream, Task<T>> read, CsvInputReference? expected, CancellationToken token)
    {
        await using var input = await file.OpenReadAsync().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (file.LocalPath is null)
            return (await read(input).ConfigureAwait(false), null);

        await using var snapshot = CreateTemporaryFile();
        var digest = await CopyAndHashAsync(input, snapshot, token).ConfigureAwait(false);
        var reference = new CsvInputReference(System.IO.Path.GetFullPath(file.LocalPath), digest, snapshot.Length);
        if (expected is not null && !reference.MatchesContent(expected))
            throw new ChangedCsvInputException();
        return (await read(snapshot).ConfigureAwait(false), reference);
    }

    internal static async Task CopyVerifiedRecordingAsync(string path, string revision, FileStream snapshot, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (await CopyAndHashAsync(file, snapshot, token).ConfigureAwait(false) != revision)
            throw new InvalidDataException("The recording changed. Open the file again.");
    }

    internal static async Task CopyVerifiedRecordingAsync(IReadOnlyList<string> paths, string revision, FileStream snapshot, CancellationToken token)
    {
        for (int i = 0; i < paths.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await CopyVerifiedRecordingAsync(paths[i], revision, snapshot, token).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (i + 1 < paths.Count && ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // A different member can supply the same revision. Discard all bytes from this attempt.
                snapshot.SetLength(0);
                snapshot.Position = 0;
            }
        }
        throw new InvalidDataException("No group member has a recording for replay.");
    }

    internal static FileStream CreateTemporaryFile()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            $"tautick-import-{Guid.NewGuid():N}.tmp"), options);
    }

    // Hash the bytes copied for the decoder, then rewind that private stream for import or replay.
    internal static async Task<string> CopyAndHashAsync(Stream input, FileStream snapshot, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            hash.AppendData(buffer, 0, count);
            await snapshot.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
        snapshot.Position = 0;
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

internal sealed class ChangedCsvInputException : IOException;
