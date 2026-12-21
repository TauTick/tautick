using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed record RecordingHeader(string Path, RecordedContract[] Contracts, ulong DeclaredStart, ulong? DeclaredEnd)
{
    internal uint? UniqueInstrument(string symbol)
    {
        var match = Array.Find(Contracts, c => c.Symbol == symbol);
        return match != null && Contracts.Count(c => c.Symbol == symbol || c.Id == match.Id) == 1 ? match.Id : null;
    }
}
internal sealed record SourceStamp(long Length, long ModifiedTicks)
{
    public static SourceStamp Read(string path)
    {
        // Inspect the recording behind a symbolic link. Both values must refer to
        // the same open file, without reading any of its contents.
        using var handle = File.OpenHandle(path);
        return new(RandomAccess.GetLength(handle), File.GetLastWriteTimeUtc(handle).Ticks);
    }
}
internal sealed record Verification(SourceStamp? Stamp, string Revision, DateTimeOffset VerifiedUtc);
internal sealed record Recording(RecordingHeader Header, Verification? Verification, SourceStamp? RegisteredStamp = null);
// Stored with the clock and covered by the catalog checksum. The first publication
// in each interval routes narrow queries without opening execution files.
// Older v2 clocks have only the minute index.
internal sealed record RecordingFacts(IReadOnlyList<TradeCoverageRange> Coverage, Dictionary<ulong, long> FirstPrint,
    HistoryBoundary Boundary, ulong? FirstIndex, ulong? LastIndex, bool AllIndexed, ulong? FirstActivity, ulong? LastActivity,
    Dictionary<ulong, long>? FirstPrint15 = null, Dictionary<ulong, long>? FirstCorrection15 = null);

internal sealed record MinuteIndex(int FirstFinalBlock);
internal sealed record Entry(byte[] Digest, RecordingFacts? Facts, bool Damaged = false, MinuteIndex? Minutes = null);

internal sealed partial class HistoryCatalog : IDisposable
{
    private readonly SqliteConnection connection;

    public HistoryCatalog(string root)
    {
        Directory.CreateDirectory(root);
        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "history.sqlite"),
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS recordings (
                    path TEXT PRIMARY KEY, day INTEGER NOT NULL, header TEXT NOT NULL,
                    registered_stamp TEXT NOT NULL, verification TEXT);
                CREATE INDEX IF NOT EXISTS by_day ON recordings(day);
                CREATE TABLE IF NOT EXISTS definition_evidence (
                    directory TEXT NOT NULL, symbol TEXT NOT NULL, instrument INTEGER NOT NULL,
                    evidence BLOB NOT NULL, digest BLOB NOT NULL,
                    PRIMARY KEY(directory, symbol, instrument));
                CREATE TABLE IF NOT EXISTS entries (
                    name TEXT PRIMARY KEY, revision TEXT NOT NULL, symbol TEXT NOT NULL,
                    instrument INTEGER NOT NULL, series TEXT NOT NULL, digest BLOB NOT NULL,
                    coverage TEXT NOT NULL, coverage_hash BLOB NOT NULL, damaged INTEGER NOT NULL DEFAULT 0);
                """;
            command.ExecuteNonQuery();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Register(RecordingHeader header, Verification? verification = null)
    {
        // A rescan must never bless a new length/timestamp with an old digest.
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO recordings VALUES ($path, $day, $header, $stamp, $verification)
            ON CONFLICT(path) DO UPDATE SET day=excluded.day, header=excluded.header,
                registered_stamp=excluded.registered_stamp,
                verification=CASE WHEN excluded.verification IS NULL AND recordings.header=excluded.header
                    THEN recordings.verification ELSE excluded.verification END
            """;
        command.Parameters.AddWithValue("$path", header.Path);
        command.Parameters.AddWithValue("$day", (long)(header.DeclaredStart / HistoryProjection.Day));
        command.Parameters.AddWithValue("$header", JsonSerializer.Serialize(header));
        command.Parameters.AddWithValue("$stamp", JsonSerializer.Serialize(verification?.Stamp ?? SourceStamp.Read(header.Path)));
        command.Parameters.AddWithValue("$verification", verification == null ? DBNull.Value : JsonSerializer.Serialize(verification));
        command.ExecuteNonQuery();
    }

    public void RequireReverification(string path, string? revision = null)
    {
        // Keep the last verified revision for offline reads. Only a successful hash and
        // header check can restore the metadata shortcut, even across a process restart.
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE recordings SET registered_stamp='null', verification=json_set(verification, '$.Stamp', NULL)
            WHERE path=$path AND ($revision IS NULL OR json_extract(verification, '$.Revision')=$revision)
            """;
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$revision", (object?)revision ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public long HeaderBytesRead { get; private set; }

    public Recording[] Select(HistoryRequest request, ulong from, ulong to, Action<string> unavailable,
        CancellationToken cancellation)
    {
        long first = (long)(from / HistoryProjection.Day);
        long last = (long)((to - 1) / HistoryProjection.Day);
        string? selected = request.SourcePath is null ? null : Path.GetFullPath(request.SourcePath);
        if (request.AsOf is { } cursor)
        {
            if (cursor.ExplicitSource)
                selected = Path.GetFullPath(cursor.Origin.Path);
            using var lookup = connection.CreateCommand();
            lookup.CommandText = "SELECT day FROM recordings WHERE path=$path";
            lookup.Parameters.AddWithValue("$path", Path.GetFullPath(cursor.Origin.Path));
            last = (long?)lookup.ExecuteScalar()
                ?? throw new FileNotFoundException($"Unregistered cursor recording: {cursor.Origin.Path}");
            if (cursor.FirstDay is { } start)
            {
                long selectedStart = start.DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber;
                if (selectedStart > last)
                    throw new ArgumentException("The selected start day is after the cursor recording.");
                first = Math.Min(first, selectedStart);
            }
            first = Math.Min(first, last);
        }
        else if (request.ThroughDay is { } through)
            last = through.DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber;
        else if (selected == null && request.AsOfRecord == null
            && (to - 1) % HistoryProjection.Day >= HistoryProjection.Day - HistoryProjection.Minute)
            last++; // The final UTC minute can receive prints in the next daily extract.

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT header,verification,registered_stamp FROM recordings
            WHERE day BETWEEN $first AND $last ORDER BY day,path
            """;
        command.Parameters.AddWithValue("$first", first);
        command.Parameters.AddWithValue("$last", last);
        using var rows = command.ExecuteReader();
        var candidates = new List<Recording>();
        while (rows.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            var header = JsonSerializer.Deserialize<RecordingHeader>(rows.GetString(0))!;
            if (selected != null && selected != header.Path)
                continue;
            candidates.Add(new(header, rows.IsDBNull(1) ? null : JsonSerializer.Deserialize<Verification>(rows.GetString(1)),
                JsonSerializer.Deserialize<SourceStamp>(rows.GetString(2))));
        }
        rows.Close();

        bool MapsSymbol(RecordingHeader header) => header.Contracts.Any(c => c.Symbol == request.Symbol);
        var recordings = new List<Recording>();
        foreach (var candidate in candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            if (MapsSymbol(candidate.Header))
                recordings.Add(candidate);
            else if (RefreshCandidate(candidate, request.CheckIntegrity, unavailable) is { } current)
            {
                // A former non-match may now contribute or introduce an overlap.
                Register(current);
                if (MapsSymbol(current))
                    recordings.Add(new(current, null));
            }
        }

        // A stale header can also cause a false conflict. Recheck only the candidates
        // involved, keeping the full revision check in HistoryLoad for selected files.
        var overlaps = recordings.GroupBy(Day).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        bool incompatible = !CompatibleMappings(recordings, request.Symbol);
        for (int i = recordings.Count - 1; i >= 0; i--)
        {
            var recording = recordings[i];
            bool overlap = overlaps.Contains(Day(recording));
            if (!overlap && !incompatible)
                continue;
            cancellation.ThrowIfCancellationRequested();
            if (RefreshCandidate(recording, request.CheckIntegrity, unavailable) is not { } current)
                continue;
            if (overlap && !MapsSymbol(current))
            {
                Register(current);
                recordings.RemoveAt(i);
            }
            else if (!current.Contracts.SequenceEqual(recording.Header.Contracts))
            {
                // Never pair a refreshed mapping with an earlier revision. If the
                // symbol disappeared entirely, fail the mapping check instead of
                // silently dropping that day from the selection.
                recordings[i] = new(current, null);
            }
        }
        if (recordings.Count == 0)
            throw new FileNotFoundException($"No registered recording for {request.Symbol} in the selected range.");
        var duplicates = recordings.GroupBy(Day).Where(g => g.Count() > 1).SelectMany(g => g).ToArray();
        if (duplicates.Length > 0)
            throw new InvalidDataException($"Overlapping daily recordings for {request.Symbol}: {Names(duplicates)}.");
        if (request.AsOf != null && recordings[^1].Header.Path != Path.GetFullPath(request.AsOf.Origin.Path))
            throw new InvalidDataException($"Cursor recording does not map {request.Symbol}: {request.AsOf.Origin.Path}");
        if (!CompatibleMappings(recordings, request.Symbol))
            throw new InvalidDataException($"Incompatible mappings for {request.Symbol}: {Names(recordings)}.");
        return recordings.ToArray();

        static ulong Day(Recording recording) => recording.Header.DeclaredStart / HistoryProjection.Day;
        static string Names(IEnumerable<Recording> inputs) => string.Join(", ", inputs.Select(r => r.Header.Path));
    }

    private static bool CompatibleMappings(IEnumerable<Recording> recordings, string symbol)
    {
        uint? instrument = null;
        foreach (var recording in recordings)
        {
            if (recording.Header.UniqueInstrument(symbol) is not { } id || instrument != null && instrument != id)
                return false;
            instrument = id;
        }
        return true;
    }

    private RecordingHeader? RefreshCandidate(Recording candidate, bool check, Action<string> unavailable)
    {
        var header = candidate.Header;
        SourceStamp current;
        try
        {
            current = SourceStamp.Read(header.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Even a previously unrelated symbol can now overlap the selection.
            if (check)
                throw new IOException($"Cannot verify candidate recording: {header.Path}", ex);
            unavailable(header.Path);
            return null;
        }
        if (!check && current == candidate.RegisteredStamp)
            return null;
        RecordingHeader actual;
        try
        {
            using var file = File.OpenRead(header.Path);
            actual = LocalMarketData.ReadHeader(header.Path, file);
            HeaderBytesRead += file.Position;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or DatabentoDotNet.Dbn.DbnException or ZstdSharp.ZstdException)
        {
            RequireReverification(header.Path);
            throw new InvalidDataException($"Cannot read candidate header {header.Path}: {ex.Message}", ex);
        }
        if (actual.DeclaredStart / HistoryProjection.Day != header.DeclaredStart / HistoryProjection.Day
            || SourceStamp.Read(header.Path) != current)
        {
            RequireReverification(header.Path);
            throw new InvalidDataException($"Recording {header.Path} changed UTC day or changed during inspection. Register again.");
        }
        return actual;
    }

    public Entry? Find(FileKey key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT digest,CAST(coverage AS BLOB),coverage_hash,damaged FROM entries WHERE name=$name";
        command.Parameters.AddWithValue("$name", key.Name);
        using var row = command.ExecuteReader();
        if (!row.Read())
            return null;
        var coverage = (byte[])row[1];
        if (row.GetBoolean(3) || !SHA256.HashData(coverage).SequenceEqual((byte[])row[2]))
            return new((byte[])row[0], null, Damaged: true);
        if (key.Series == "m1")
            return new((byte[])row[0], null, Minutes: JsonSerializer.Deserialize<MinuteIndex>(coverage));
        var facts = JsonSerializer.Deserialize<RecordingFacts>(coverage);
        return new((byte[])row[0], facts, Damaged: key.Series == "clock" && facts?.Boundary == null);
    }

    public void Quarantine(FileKey key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE entries SET damaged=1 WHERE name=$name";
        command.Parameters.AddWithValue("$name", key.Name);
        command.ExecuteNonQuery();
    }

    public void Publish(string root, List<(HistoryWriter Writer, byte[] Digest)> files,
        RecordingFacts facts, CancellationToken cancellation)
    {
        string metadata = JsonSerializer.Serialize(facts);
        using var transaction = connection.BeginTransaction();
        foreach (var (writer, digest) in files)
        {
            cancellation.ThrowIfCancellationRequested();
            var key = writer.Key;
            File.Move(writer.TemporaryPath, Path.Combine(root, key.Name), overwrite: true);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT OR REPLACE INTO entries VALUES ($name,$rev,$symbol,$id,$series,$digest,$coverage,$hash,0)";
            command.Parameters.AddWithValue("$name", key.Name);
            command.Parameters.AddWithValue("$rev", key.Revision);
            command.Parameters.AddWithValue("$symbol", key.Symbol);
            command.Parameters.AddWithValue("$id", key.Instrument);
            command.Parameters.AddWithValue("$series", key.Series);
            command.Parameters.AddWithValue("$digest", digest);
            var ranges = key.Series == "clock" ? metadata : JsonSerializer.Serialize(writer.Minutes);
            command.Parameters.AddWithValue("$coverage", ranges);
            command.Parameters.AddWithValue("$hash", SHA256.HashData(Encoding.UTF8.GetBytes(ranges)));
            command.ExecuteNonQuery();
        }
        cancellation.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public void Dispose() => connection.Dispose();
}
