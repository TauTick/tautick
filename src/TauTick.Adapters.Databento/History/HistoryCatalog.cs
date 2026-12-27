using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DbnException = DatabentoDotNet.Dbn.DbnException;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Adapters.Databento;

public sealed record RecordingHeader(string Path, RecordedContract[] Contracts, ulong DeclaredStart, ulong? DeclaredEnd)
{
    internal uint? UniqueInstrument(string symbol)
    {
        var match = Array.Find(Contracts, c => c.Symbol == symbol);
        return match != null && Contracts.Count(c => c.Symbol == symbol || c.Id == match.Id) == 1 ? match.Id : null;
    }
}
internal sealed record Verification(SourceStamp? Stamp, string Revision, DateTimeOffset VerifiedUtc, long Observation = 0,
    FileChangeTime? ChangeTime = null)
{
    // A selection can predate a concurrent check. Bind every digest to the
    // handle that supplied its bytes, independent of the selected catalog row.
    public static Verification FromHash(FileSnapshot opened, string revision, long observation) =>
        new(opened.Stamp, revision, DateTimeOffset.UtcNow, observation, opened.ChangeTime);

    // Legacy rows remain usable offline but need one online verification.
    public FileSnapshot? Snapshot() => Stamp == null ? null : new(Stamp.Length, Stamp.ModifiedTicks, Stamp.Identity, ChangeTime);
    public bool Matches(FileSnapshot live) => Snapshot() == live;
}
internal sealed record Recording(RecordingHeader Header, Verification? Verification, FileSnapshot? RegisteredStamp = null,
    string Reason = "Verified research selection")
{
    public InstrumentIdentity? PinnedContract { get; init; }
    public decimal? PinnedTickConstraint { get; init; }
    internal bool HasAlternative { get; init; }
    // Only during portable reopen. All paths supplied here have already
    // been hashed and map this identical compressed revision.
    internal Recording[]? VerifiedCopies { get; init; }
}
// Stored with the clock and covered by the catalog checksum. The first publication
// in each interval routes narrow queries without opening execution files.
// Older v2 clocks have only the minute index.
internal sealed record RecordingFacts(IReadOnlyList<TradeCoverageRange> Coverage, Dictionary<ulong, long> FirstPrint,
    HistoryBoundary Boundary, ulong? FirstIndex, ulong? LastIndex, bool AllIndexed, ulong? FirstActivity, ulong? LastActivity,
    Dictionary<ulong, long>? FirstPrint15 = null, Dictionary<ulong, long>? FirstCorrection15 = null,
    HistoryClock? FinalClock = null)
{
    public bool HasPrints(string series, long record, ulong from, ulong to) =>
        series == "trades" && FirstPrint15 != null
            ? HistoryProjection.HasVisiblePrints(FirstPrint15, record, from, to, HistoryProjection.FifteenSeconds)
            : HistoryProjection.HasVisiblePrints(FirstPrint, record, from, to);
}

// The final minute versions need their own coverage and publication context
// even if the much larger event clock has been evicted. Older entries lack it.
internal sealed record MinuteIndex(int FirstFinalBlock, RecordingFacts? Overview = null);
internal sealed record Entry(byte[] Digest, RecordingFacts? Facts, bool Damaged = false, MinuteIndex? Minutes = null, long Generation = 0);

internal sealed partial class HistoryCatalog : IDisposable
{
    private readonly SqliteConnection connection;
    private readonly string directory;
    private readonly HistoryLease held = new();
    public HistoryCache Cache { get; }

    public HistoryCatalog(string root, bool readOnly = false)
    {
        directory = root;
        Cache = HistoryCache.For(root);
        if (!readOnly) Directory.CreateDirectory(root);
        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "history.sqlite"),
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            if (readOnly) return;
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS recordings (
                    path TEXT PRIMARY KEY, day INTEGER NOT NULL, header TEXT NOT NULL,
                    registered_stamp TEXT NOT NULL, verification TEXT);
                CREATE INDEX IF NOT EXISTS by_day ON recordings(day);
                CREATE TABLE IF NOT EXISTS recording_observations (
                    path TEXT PRIMARY KEY, version INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS previous_recordings (
                    revision TEXT PRIMARY KEY, header TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS recording_revisions (
                    revision TEXT NOT NULL, path TEXT NOT NULL, verification TEXT, PRIMARY KEY(path,revision));
                CREATE TABLE IF NOT EXISTS cleared_entries (
                    name TEXT PRIMARY KEY, revision TEXT NOT NULL, symbol TEXT NOT NULL,
                    instrument INTEGER NOT NULL, series TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS definition_evidence (
                    directory TEXT NOT NULL, symbol TEXT NOT NULL, instrument INTEGER NOT NULL,
                    evidence BLOB NOT NULL, digest BLOB NOT NULL,
                    PRIMARY KEY(directory, symbol, instrument));
                CREATE TABLE IF NOT EXISTS pinned_ranges (
                    pin TEXT PRIMARY KEY, revision TEXT NOT NULL, selection TEXT NOT NULL, inputs TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS pin_files (
                    pin TEXT NOT NULL, file TEXT NOT NULL, PRIMARY KEY(pin,file));
                CREATE TABLE IF NOT EXISTS retired (id TEXT PRIMARY KEY);
                CREATE TABLE IF NOT EXISTS retired_evidence (
                    id TEXT PRIMARY KEY, name TEXT NOT NULL, digest BLOB NOT NULL);
                CREATE TABLE IF NOT EXISTS staging (id TEXT PRIMARY KEY, name TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS replacing (
                    id TEXT PRIMARY KEY, previous TEXT NOT NULL, incoming TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS publishing (
                    name TEXT PRIMARY KEY, revision TEXT NOT NULL, symbol TEXT NOT NULL,
                    instrument INTEGER NOT NULL, series TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS entries (
                    name TEXT PRIMARY KEY, revision TEXT NOT NULL, symbol TEXT NOT NULL,
                    instrument INTEGER NOT NULL, series TEXT NOT NULL, digest BLOB NOT NULL,
                    coverage TEXT NOT NULL, coverage_hash BLOB NOT NULL, damaged INTEGER NOT NULL DEFAULT 0);
                """;
            command.ExecuteNonQuery();
            if (OperatingSystem.IsWindows()) InitializeWindowsPaths();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Keep the original spelling in headers, pins and cursor digests. The extra
    // index maps Windows lookups to those existing keys, including non-ASCII
    // names which SQLite's built-in NOCASE collation does not fold.
    private void InitializeWindowsPaths()
    {
        connection.CreateFunction("path_key", (string? path) => path == null ? null : LocalMarketData.PathKey(path),
            isDeterministic: true);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE name='windows_recording_paths'";
        if (command.ExecuteScalar() != null) return;
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS windows_recording_paths (key TEXT PRIMARY KEY, path TEXT NOT NULL UNIQUE);
            INSERT OR IGNORE INTO windows_recording_paths
                SELECT path_key(path),path FROM recordings ORDER BY verification IS NULL,rowid;
            INSERT OR IGNORE INTO windows_recording_paths
                SELECT path_key(path),path FROM recording_observations WHERE path<>'';
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    // Older catalogs could contain multiple spellings. Offer one candidate
    // while leaving exact, previously issued cursor selections addressable.
    private static readonly string CurrentRecordings = OperatingSystem.IsWindows()
        ? "(SELECT r.* FROM recordings r JOIN windows_recording_paths USING (path))" : "recordings";

    // Claim a new spelling only under the same write lock as the observation.
    private string RecordingPath(string path, SqliteTransaction? claim = null)
    {
        if (!OperatingSystem.IsWindows()) return path;
        using var command = connection.CreateCommand();
        command.Transaction = claim;
        command.Parameters.AddWithValue("$key", LocalMarketData.PathKey(path));
        if (claim != null)
        {
            command.CommandText = "INSERT OR IGNORE INTO windows_recording_paths VALUES ($key,$path)";
            command.Parameters.AddWithValue("$path", path);
            command.ExecuteNonQuery();
        }
        command.CommandText = "SELECT path FROM windows_recording_paths WHERE key=$key";
        return command.ExecuteScalar() as string ?? path;
    }

    // Reserve an order before opening the input. The empty key is the catalog-wide
    // counter. A rejected candidate also supersedes earlier observations, even
    // if the first registration of a relocated recording is still in flight.
    // No database lock is held during the hash, decode or a progress callback.
    public long BeginObservation()
    {
        // With concurrent pane restores, an implicit commit during disposal
        // of the RETURNING reader can fail with SQLITE_BUSY. Commit explicitly
        // so the provider's normal busy retry applies outside reader disposal.
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO recording_observations VALUES ('',1)
            ON CONFLICT(path) DO UPDATE SET version=version+1 RETURNING version
            """;
        long version = (long)command.ExecuteScalar()!;
        transaction.Commit();
        return version;
    }

    // Include rejections, even on a header-only registration with no prior
    // verification. Later callers must not join a hash from before that check.
    public long LatestObservation(string path)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT version FROM recording_observations WHERE path=$path";
        command.Parameters.AddWithValue("$path", RecordingPath(path));
        return (long?)command.ExecuteScalar() ?? 0;
    }

    public Verification? RegisteredVerification(string path)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT verification FROM recordings WHERE path=$path";
        command.Parameters.AddWithValue("$path", RecordingPath(path));
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<Verification>(json) : null;
    }

    // Metadata can support an existing verification only while the live
    // catalog still identifies the requested revision at this path.
    public Verification? CurrentVerification(Recording input, FileSnapshot? binding = null)
    {
        if (RegisteredVerification(input.Header.Path) is not { Stamp: not null } current ||
            current.Revision != input.Verification!.Revision) return null;
        try
        {
            var live = FileSnapshot.Read(input.Header.Path);
            if (binding != null && binding != live)
            {
                RequireReverification(input.Header.Path, input.Verification.Observation, input.Verification.Revision);
                return null;
            }
            return current.Matches(live) ? current : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private bool Accept(SqliteTransaction transaction, string path, long observation, string? scannedHeader = null)
    {
        // A metadata-only rescan of an identical header cannot supersede a
        // concurrent digest check. It has no evidence about the payload.
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO recording_observations VALUES ($path,$version)
            ON CONFLICT(path) DO UPDATE SET version=CASE
                WHEN $header=(SELECT header FROM recordings WHERE path=$path) THEN version
                ELSE excluded.version END
            WHERE version<=excluded.version
            """;
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$version", observation);
        command.Parameters.AddWithValue("$header", (object?)scannedHeader ?? DBNull.Value);
        return command.ExecuteNonQuery() != 0;
    }

    public RecordingHeader Register(RecordingHeader header, Verification verification) =>
        Register(header, verification.Observation, verification.Snapshot()!.Value, verification);

    public RecordingHeader Register(RecordingHeader header, long observation, FileSnapshot stamp, Verification? verification = null)
    {
        using var transaction = connection.BeginTransaction();
        header = Register(transaction, header, observation, stamp, verification).Header;
        transaction.Commit();
        return header;
    }

    private (RecordingHeader Header, bool Accepted) Register(SqliteTransaction transaction, RecordingHeader header, long observation, FileSnapshot stamp,
        Verification? verification = null)
    {
        // Only pair the header with metadata from the file actually inspected.
        string path = RecordingPath(header.Path, transaction);
        if (header.Path != path) header = header with { Path = path };
        string json = JsonSerializer.Serialize(header);
        if (!Accept(transaction, header.Path, observation, verification == null ? json : null)) return (header, false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR REPLACE INTO recording_revisions
            SELECT json_extract(verification,'$.Revision'),path,
                CASE WHEN json_extract(verification,'$.RejectedPayload') IS NULL THEN verification END FROM recordings
            WHERE path=$path AND verification IS NOT NULL AND
                (header<>$header OR ($verification IS NOT NULL AND
                    json_extract(verification,'$.Revision')<>json_extract($verification,'$.Revision')));
            INSERT OR IGNORE INTO previous_recordings
            SELECT json_extract(verification,'$.Revision'),header FROM recordings
            WHERE path=$path AND verification IS NOT NULL AND json_extract(verification,'$.RejectedPayload') IS NULL AND
                (header<>$header OR ($verification IS NOT NULL AND
                    json_extract(verification,'$.Revision')<>json_extract($verification,'$.Revision')));
            INSERT INTO recordings VALUES ($path, $day, $header, $stamp, $verification)
            ON CONFLICT(path) DO UPDATE SET day=excluded.day, header=excluded.header,
                registered_stamp=excluded.registered_stamp,
                verification=CASE WHEN excluded.verification IS NULL AND recordings.header=excluded.header
                    THEN recordings.verification ELSE excluded.verification END
            """;
        command.Parameters.AddWithValue("$path", header.Path);
        command.Parameters.AddWithValue("$day", (long)(header.DeclaredStart / HistoryProjection.Day));
        command.Parameters.AddWithValue("$header", json);
        command.Parameters.AddWithValue("$stamp", JsonSerializer.Serialize(stamp));
        command.Parameters.AddWithValue("$verification", verification == null ? DBNull.Value : JsonSerializer.Serialize(verification));
        command.ExecuteNonQuery();
        return (header, true);
    }

    public void RequireReverification(string path, long observation, string? revision = null, string? observedRevision = null,
        string? rejectedPayload = null)
    {
        // Keep the prior digest for offline reads. Reinstating an invalidated
        // verification requires a readable payload or a completed preparation.
        using var transaction = connection.BeginTransaction();
        RequireReverification(transaction, RecordingPath(path, transaction), observation, revision, observedRevision, rejectedPayload);
        transaction.Commit();
    }

    private void RequireReverification(SqliteTransaction transaction, string path, long observation,
        string? revision, string? observedRevision = null, string? rejectedPayload = null)
    {
        if (!Accept(transaction, path, observation)) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE recordings SET registered_stamp='null', verification=CASE
                WHEN json_extract(verification,'$.Revision')=$rejected
                THEN json_set(verification,'$.Stamp',NULL,'$.RejectedPayload',1)
                ELSE json_set(verification,'$.Stamp',NULL) END
            WHERE path=$path AND ($revision IS NULL OR json_extract(verification, '$.Revision')=$revision)
              AND ($observed IS NULL OR json_extract(verification, '$.Revision') IS NOT $observed)
            """;
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$revision", (object?)revision ?? DBNull.Value);
        command.Parameters.AddWithValue("$observed", (object?)observedRevision ?? DBNull.Value);
        command.Parameters.AddWithValue("$rejected", (object?)rejectedPayload ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public long HeaderBytesRead { get; private set; }

    public Recording[] Select(HistoryRequest request, string series, HistoryWindow window, Action<string> unavailable,
        Func<Recording, (Recording Input, bool Online)> inspect, IReadOnlySet<string> rejected, bool requireUnique,
        CancellationToken cancellation)
    {
        ulong to = window.To;
        long first = window.FirstReceiveDay;
        long last = (long)((to - 1) / HistoryProjection.Day);
        string FullPath(string path) => RecordingPath(Path.GetFullPath(path));
        string? selected = request.SourcePath is null ? null : FullPath(request.SourcePath);
        var saved = request.AsOf?.Selection?.Origins;
        if (saved != null && (saved.Count == 0 || saved.Any(o => o == null || string.IsNullOrWhiteSpace(o.Path)
            || string.IsNullOrWhiteSpace(o.Revision)) || saved[^1] != request.AsOf!.Origin))
            throw new ArgumentException("Expected a complete ordered cursor selection ending at the cursor recording.");
        var required = saved?.Select(o => o.Path).ToHashSet(StringComparer.Ordinal)
            ?? request.SourcePaths?.Select(FullPath).ToHashSet(StringComparer.Ordinal);
        if (saved != null && required!.Count != saved.Count)
            throw new ArgumentException("Expected distinct cursor recording paths.");
        // Selection can fail before the per-recording reader gets to verify
        // this path. Preserve the identity supplied by the cursor in that case.
        string Describe(string path)
        {
            if (saved != null)
                for (int i = 0; i < saved.Count; i++)
                    if (saved[i].Path == path) return $"segment {i} SHA-256 {saved[i].Revision} at {path}";
            return path;
        }

        if (request.AsOf is { } cursor)
        {
            if (cursor.ExplicitSource)
                selected = Path.GetFullPath(cursor.Origin.Path);
            using var lookup = connection.CreateCommand();
            lookup.CommandText = "SELECT day FROM recordings WHERE path=$path";
            lookup.Parameters.AddWithValue("$path", Path.GetFullPath(cursor.Origin.Path));
            last = (long?)lookup.ExecuteScalar()
                ?? throw new FileNotFoundException($"Unregistered cursor recording: {Describe(cursor.Origin.Path)}");
            if (cursor.FirstDay is { } start)
            {
                long selectedStart = start.DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber;
                if (selectedStart > last)
                    throw new ArgumentException($"The selected start day is after the cursor recording: {Describe(cursor.Origin.Path)}.");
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
        command.CommandText = $"""
            SELECT header,verification,registered_stamp FROM {(request.AsOf == null ? CurrentRecordings : "recordings")}
            WHERE day BETWEEN $first AND $last
              AND ($selected IS NULL OR path=$selected)
              AND ($paths IS NULL OR path IN (SELECT value FROM json_each($paths)))
            ORDER BY day,path
            """;
        command.Parameters.AddWithValue("$selected", (object?)selected ?? DBNull.Value);
        command.Parameters.AddWithValue("$paths", required == null ? DBNull.Value : JsonSerializer.Serialize(required));
        // A re-registration can move the final path ahead of another inspected
        // day. Resolve the exact paths before trusting either date bound.
        bool exact = requireUnique && saved != null;
        command.Parameters.AddWithValue("$first", exact ? long.MinValue : first);
        command.Parameters.AddWithValue("$last", exact ? long.MaxValue : last);
        using var rows = command.ExecuteReader();
        using var selection = new HistoryLease();
        var headerKeys = new Dictionary<RecordingHeader, string>();
        var candidates = new List<Recording>();
        while (rows.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            string json = rows.GetString(0);
            var header = Cache.Acquire(json, () => JsonSerializer.Deserialize<RecordingHeader>(json)!,
                _ => json.Length * 5L, selection, "header");
            headerKeys.Add(header, json);
            candidates.Add(new(header, rows.IsDBNull(1) ? null : JsonSerializer.Deserialize<Verification>(rows.GetString(1)),
                JsonSerializer.Deserialize<FileSnapshot?>(rows.GetString(2))));
        }
        rows.Close();

        if (required != null && !required.SetEquals(candidates.Select(c => c.Header.Path)))
            throw new FileNotFoundException($"Required recording unavailable in selection: {NamesMissing()}");
        string NamesMissing() => string.Join(", ", required!.Except(candidates.Select(c => c.Header.Path)).Select(Describe));

        if (requireUnique && saved != null &&
            (!saved.Select(o => o.Path).SequenceEqual(candidates.Select(c => c.Header.Path))
             || candidates.Any(c => (long)Day(c) < first || (long)Day(c) > last)))
        {
            // Order alone cannot distinguish the path that moved from the ones
            // it crossed. Compare by original identity on this failure path.
            var byPath = candidates.ToDictionary(c => c.Header.Path, StringComparer.Ordinal);
            for (int i = saved.Count - 1; i >= 0; i--)
            {
                cancellation.ThrowIfCancellationRequested();
                var origin = saved[i];
                var candidate = byPath[origin.Path];
                long day = (long)Day(candidate);
                if (candidates[i].Header.Path == origin.Path && day >= first && day <= last)
                    continue;
                Recording current;
                try { current = inspect(candidate).Input; }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or DbnException or ZstdException)
                {
                    throw new InvalidDataException($"Cannot verify {Describe(origin.Path)}. {ex.Message}", ex);
                }
                if (current.Verification!.Revision != origin.Revision)
                    throw new InvalidDataException($"Required recording changed: {Describe(origin.Path)}.");
            }
            throw new InvalidDataException("Cursor recording order or date range does not match the inspected selection.");
        }

        RecordingHeader? Refresh(Recording input)
        {
            try { return RefreshCandidate(input, request.CheckIntegrity, unavailable); }
            catch (Exception ex) when (saved != null && requireUnique && ex is IOException or InvalidDataException)
            {
                throw new InvalidDataException($"Cannot verify {Describe(input.Header.Path)}. {ex.Message}", ex);
            }
        }

        bool MapsSymbol(RecordingHeader header) => header.Contracts.Any(c => c.Symbol == request.Symbol);
        var recordings = new List<Recording>();
        foreach (var candidate in candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            if (MapsSymbol(candidate.Header))
                recordings.Add(candidate);
            else if (Refresh(candidate) is { } current)
            {
                // A former non-match may now contribute or introduce an overlap.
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
            if (Refresh(recording) is not { } current)
                continue;
            if (overlap && !MapsSymbol(current))
            {
                recordings.RemoveAt(i);
            }
            else if (!current.Contracts.SequenceEqual(recording.Header.Contracts)
                || current.DeclaredStart != recording.Header.DeclaredStart || current.DeclaredEnd != recording.Header.DeclaredEnd)
            {
                // Never pair a refreshed mapping with an earlier revision. If the
                // symbol disappeared entirely, fail the mapping check instead of
                // silently dropping that day from the selection.
                recordings[i] = new(current, null);
            }
        }
        if (recordings.Count == 0 && saved == null)
            throw new FileNotFoundException($"No registered recording for {request.Symbol} in the selected range.");
        if (required != null && !required.SetEquals(recordings.Select(r => r.Header.Path)))
            throw new InvalidDataException($"A selected recording does not map {request.Symbol}: {Names(candidates)}.");
        // A better prepared alternative with a different instrument ID must
        // never displace a compatible chain. Fail closed on ambiguous identities.
        if (overlaps.Count > 0 && required == null)
        {
            var possible = recordings.GroupBy(Day).Select(g => g
                .Where(r => request.AsOf == null || g.Key != (ulong)last ||
                    r.Header.Path == Path.GetFullPath(request.AsOf.Origin.Path))
                .Select(r => r.Header.UniqueInstrument(request.Symbol)).OfType<uint>().ToHashSet()).ToArray();
            foreach (var group in possible.Skip(1)) possible[0].IntersectWith(group);
            if (possible[0].Count != 1)
                throw new InvalidDataException($"Incompatible mappings for {request.Symbol}: {Names(recordings)}.");
            var id = possible[0].Single();
            recordings.RemoveAll(r => r.Header.UniqueInstrument(request.Symbol) != id);
        }
        // Choose one complete receive-day stream. Splicing competing extracts by
        // exchange timestamps can duplicate a publication or lose late corrections.
        recordings = recordings.GroupBy(Day).Select(group =>
        {
            if (required != null || selected != null)
            {
                if (group.Count() != 1)
                    throw new InvalidDataException($"Choose one source per receive day: {Names(group)}.");
                return group.Single() with { Reason = saved != null ? "Saved cursor" : "Explicit source" };
            }
            if (request.AsOf != null && group.Key == (ulong)last)
                return group.FirstOrDefault(r => r.Header.Path == Path.GetFullPath(request.AsOf.Origin.Path))
                    is { } chosen ? chosen with { Reason = "Cursor recording" }
                    : throw new InvalidDataException($"Required cursor recording unavailable: {request.AsOf.Origin.Path}");
            if (group.Count() == 1) return group.Single() with { Reason = "Only matching daily recording" };
            if (requireUnique)
                throw new InvalidDataException($"Ambiguous research selection for {request.Symbol}. " +
                    $"Supply the inspected history cursor (--cursor) or explicit sources. Candidates: {Names(group)}.");
            return Choose(group.Where(r => !rejected.Contains(r.Header.Path)), request.Symbol, series, window,
                request.AsOfRecord, inspect, cancellation);
        }).ToList();
        if (request.AsOf != null && recordings[^1].Header.Path != Path.GetFullPath(request.AsOf.Origin.Path))
            throw new InvalidDataException($"Cursor recording does not map {request.Symbol}: {Describe(request.AsOf.Origin.Path)}");
        if (!CompatibleMappings(recordings, request.Symbol))
            throw new InvalidDataException($"Incompatible mappings for {request.Symbol}: {Names(recordings)}.");
        // Keep only chosen headers active during enumeration. The selection
        // lease releases all other candidates before the first batch.
        foreach (var recording in recordings)
        {
            var header = recording.Header;
            var json = headerKeys.GetValueOrDefault(header) ?? JsonSerializer.Serialize(header);
            Cache.Acquire(json, () => header, _ => json.Length * 5L, held, "header");
        }
        return recordings.ToArray();

        static ulong Day(Recording recording) => recording.Header.DeclaredStart / HistoryProjection.Day;
        string Names(IEnumerable<Recording> inputs) => string.Join(", ", inputs.Select(r => Describe(r.Header.Path)));
    }

    private Recording Choose(IEnumerable<Recording> candidates, string symbol, string series, HistoryWindow window,
        long? limit, Func<Recording, (Recording Input, bool Online)> inspect, CancellationToken cancellation)
    {
        var choices = candidates.Where(c => c.Header.UniqueInstrument(symbol) != null).Select(candidate =>
        {
            cancellation.ThrowIfCancellationRequested();
            // Unverified candidates have no cached evidence to compare. For
            // known inputs, apply the request's verification policy before
            // looking up a clock, including for a previously losing candidate.
            bool online = true;
            if (candidate.Verification != null)
                (candidate, online) = inspect(candidate);
            else
            {
                try { SourceStamp.Read(candidate.Header.Path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { online = false; }
            }
            var header = candidate.Header;
            var verification = candidate.Verification;
            var key = verification == null ? null :
                new FileKey(verification.Revision, symbol, header.UniqueInstrument(symbol)!.Value, "clock");
            using var evidence = new HistoryLease();
            Entry? Prepared(FileKey k) => File.Exists(Path.Combine(directory, k.Name))
                && Find(k, evidence) is { Damaged: false } entry ? entry : null;
            var entry = key == null ? null : Prepared(key);
            var facts = entry?.Facts;
            long record = long.MaxValue;
            ulong through = ulong.MaxValue;
            bool beyond = false;
            if (limit != null && facts != null)
            {
                // The aggregate coverage can include events published long after
                // this request. Seek each competing clock to its own completion.
                try
                {
                    using var clock = new IndexedHistoryFile(Path.Combine(directory, key!.Name), key,
                        entry!.Digest, Cache, entry.Generation);
                    beyond = limit > clock.LastRecord;
                    var visible = beyond ? default : clock.At(limit);
                    record = visible.Position.Record;
                    through = visible.ConfirmedThrough;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The selected reader handles repair. An unreadable clock
                    // cannot contribute verified evidence to the comparison.
                    facts = null;
                }
            }
            bool ready = facts != null && !beyond && (!window.NeedsSeries(header, facts, series, record)
                || Prepared(key! with { Series = series }) != null);
            ulong coverage = facts?.Coverage.Aggregate(0UL, (sum, r) =>
                sum + window.Overlap(r.StartNanoseconds, Math.Min(r.EndNanoseconds, through))) ?? 0;
            ulong declared = window.DeclaredOverlap(header);
            bool empty = facts?.Boundary.FirstCompletion == 0;
            long? completion = limit != null && facts != null && !beyond ? record : null;
            return new { candidate, Available = !beyond && (online || ready), empty,
                completion, coverage, declared, ready, online };
        }).OrderByDescending(c => c.Available).ThenBy(c => c.empty).ThenByDescending(c => c.coverage)
            .ThenByDescending(c => c.completion > 0)
            .ThenByDescending(c => c.declared).ThenByDescending(c => c.ready)
            .ThenByDescending(c => c.online).ThenBy(c => c.candidate.Header.Path, StringComparer.Ordinal).ToArray();
        var best = choices.FirstOrDefault() ?? throw new InvalidDataException($"No unique mapping for {symbol}.");
        return best.candidate with
        {
            HasAlternative = choices.Skip(1).Any(c => c.Available && !c.empty),
            Reason = $"Automatic {series}" + (best.completion is { } position ? $" at completed record {position}" : "") +
                $", verified overlap {best.coverage} ns, declared window {best.declared} ns, " +
                (best.ready ? "prepared" : "requires preparation") + ", ties by path"
        };
    }

    public void ReleaseSelection() => held.Dispose();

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
        FileSnapshot live;
        try
        {
            live = FileSnapshot.Read(header.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Even a previously unrelated symbol can now overlap the selection.
            if (check)
                throw new IOException($"Cannot verify candidate recording: {header.Path}", ex);
            unavailable(header.Path);
            return null;
        }
        if (!check && MatchesRegistration(live, candidate.RegisteredStamp, candidate.Verification))
            return null;
        long observation = BeginObservation();
        RecordingHeader actual;
        FileSnapshot scanned;
        try
        {
            (actual, scanned, long bytes) = ScanHeader(header.Path, observation);
            HeaderBytesRead += bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or DatabentoDotNet.Dbn.DbnException or ZstdSharp.ZstdException)
        {
            throw new InvalidDataException($"Cannot read candidate header {header.Path}: {ex.Message}", ex);
        }
        if (actual.DeclaredStart / HistoryProjection.Day != header.DeclaredStart / HistoryProjection.Day
            || scanned != live)
        {
            RequireReverification(header.Path, observation);
            throw new InvalidDataException($"Recording {header.Path} changed UTC day or changed during inspection. Register again.");
        }
        // Persist contradictory evidence even if this candidate loses the
        // automatic choice and never reaches full verification.
        if (live != candidate.RegisteredStamp || !actual.Contracts.SequenceEqual(header.Contracts) || actual.DeclaredStart != header.DeclaredStart
            || actual.DeclaredEnd != header.DeclaredEnd)
            Register(actual, observation, scanned);
        return actual;
    }

    // Read the same five columns everywhere. A narrowing cast could otherwise
    // let a corrupt instrument (e.g. 2^32 + 7) authorize a change to instrument 7.
    private static bool ReadKey(SqliteDataReader row, out string name, out FileKey key)
    {
        name = row[0] as string ?? "";
        uint? instrument = row[3] is long id and >= 0 and <= uint.MaxValue ? (uint)id : null;
        key = new(row[1] as string ?? "", row[2] as string ?? "", instrument ?? 0, row[4] as string ?? "");
        return instrument != null && key.Matches(name);
    }

    // SQLite column affinity does not enforce storage types. Validate before
    // reading either checksum or trusting an entry as evidence of ownership.
    private const string ValidEntryFields = """
        typeof(digest)='blob' AND length(digest)=32 AND typeof(coverage_hash)='blob' AND length(coverage_hash)=32
        AND typeof(coverage)='text' AND typeof(damaged)='integer' AND damaged IN (0,1)
        """;

    // A preview or inventory can be stale even with the same SQLite rowid.
    // Recheck the identity under the write lock before trusting file evidence.
    public bool IdentityIntact(string name, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT name,revision,symbol,instrument,series,{ValidEntryFields} FROM entries WHERE name=$name
            UNION ALL SELECT name,revision,symbol,instrument,series,1 FROM cleared_entries WHERE name=$name
            UNION ALL SELECT name,revision,symbol,instrument,series,1 FROM publishing WHERE name=$name
            """;
        command.Parameters.AddWithValue("$name", name);
        using var rows = command.ExecuteReader();
        while (rows.Read())
            if (!ReadKey(rows, out _, out _) || !rows.GetBoolean(5)) return false;
        return true;
    }

    private void RequireIdentity(string name, SqliteTransaction? transaction = null)
    {
        if (!IdentityIntact(name, transaction)) throw new CacheIdentityException();
    }

    // Discovery treats a registered original as absent from the cache. Once
    // a reader needs the key, rebuilding at that path is unsafe as well.
    public Entry? FindForRead(FileKey key)
    {
        var entry = Find(key);
        if (entry != null) return entry;
        RequireIdentity(key.Name);
        string path = Path.Combine(directory, key.Name);
        if (IsOriginal(path))
            throw new IOException($"Cannot use {key.Series} cache path occupied by a registered original: {path}");
        return null;
    }

    public Entry RequireEntry(FileKey key) => FindForRead(key)
        ?? throw new InvalidDataException($"Missing catalog entry for {key.Series}: {Path.Combine(directory, key.Name)}");

    public Entry? Find(FileKey key, HistoryLease? lease = null)
    {
        using var command = connection.CreateCommand();
        // A registered recording can occupy a former cache path. Its old
        // catalog row is no longer evidence of coverage or prepared detail.
        command.CommandText = "SELECT digest,CAST(coverage AS BLOB),coverage_hash,damaged,rowid FROM entries " +
            "WHERE name=$name AND revision=$revision AND symbol=$symbol AND instrument=$instrument AND series=$series " +
            $"AND {ValidEntryFields} AND NOT EXISTS ({OriginalLookup})";
        command.Parameters.AddWithValue("$name", key.Name);
        command.Parameters.AddWithValue("$revision", key.Revision);
        command.Parameters.AddWithValue("$symbol", key.Symbol);
        command.Parameters.AddWithValue("$instrument", key.Instrument);
        command.Parameters.AddWithValue("$series", key.Series);
        command.Parameters.AddWithValue("$path", Path.Combine(directory, key.Name));
        using var row = command.ExecuteReader();
        if (!row.Read())
            return null;
        var digest = (byte[])row[0];
        var coverage = (byte[])row[1];
        long generation = row.GetInt64(4);
        var hash = SHA256.HashData(coverage);
        if (row.GetBoolean(3) || !hash.SequenceEqual((byte[])row[2]))
            return new(digest, null, Damaged: true, Generation: generation);
        Entry Decode()
        {
            if (key.Series == "m1")
                return new(digest, null, Minutes: JsonSerializer.Deserialize<MinuteIndex>(coverage), Generation: generation);
            var facts = JsonSerializer.Deserialize<RecordingFacts>(coverage);
            return new(digest, facts, Damaged: key.Series == "clock" && facts?.Boundary == null, Generation: generation);
        }
        var entry = Cache.Acquire((key, generation, Convert.ToHexString(hash), Convert.ToHexString(digest)), Decode,
            _ => 512 + 4L * coverage.Length, lease ?? held, "entry");
        // A pre-upgrade clock starting after record one may have skipped a
        // channel notice. Rebuild that clock once, keeping the pin and series.
        return key.Series == "clock" && entry.Facts?.Boundary is { FirstCompletion: > 1, FirstWatermark: null }
            ? null : entry;
    }

    public void Quarantine(FileKey key)
    {
        using var transaction = connection.BeginTransaction();
        RequireIdentity(key.Name, transaction);
        RequireRestored(key.Name, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE entries SET damaged=1 WHERE name=$name";
        command.Parameters.AddWithValue("$name", key.Name);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void Publish(string root, string sourcePath, List<(HistoryWriter Writer, byte[] Digest)> files,
        RecordingFacts facts, Func<HistoryWriter, bool> needed, CancellationToken cancellation,
        CacheReplacement? replacement = null)
    {
        string metadata = JsonSerializer.Serialize(facts);
        // Record ownership before renaming any file. Even a failed commit or
        // process exit leaves every published byte in the disk inventory.
        cancellation.ThrowIfCancellationRequested();
        var replacements = new Dictionary<FileKey, (string Backup, HistoryFileEvidence Evidence)>();
        using (var intent = connection.BeginTransaction())
        {
            files.RemoveAll(f => !needed(f.Writer));
            foreach (var (writer, _) in files)
            {
                var key = writer.Key;
                RequireIdentity(key.Name, intent);
                RequireRestored(key.Name, intent);
                using var command = connection.CreateCommand();
                command.Transaction = intent;
                command.CommandText = """
                    INSERT INTO publishing SELECT $name,$rev,$symbol,$id,$series
                    WHERE NOT EXISTS(SELECT 1 FROM entries WHERE name=$name)
                    """;
                command.Parameters.AddWithValue("$name", key.Name);
                command.Parameters.AddWithValue("$rev", key.Revision);
                command.Parameters.AddWithValue("$symbol", key.Symbol);
                command.Parameters.AddWithValue("$id", key.Instrument);
                command.Parameters.AddWithValue("$series", key.Series);
                bool newEntry = command.ExecuteNonQuery() != 0;
                string path = Path.Combine(root, key.Name);
                if (IsOriginal(path, intent) || File.Exists(path) && newEntry)
                    throw new IOException($"Cannot publish over an original or unowned file: {path}");
                if (!newEntry && File.Exists(path))
                {
                    var id = writer.Id;
                    command.Parameters.Clear();
                    command.CommandText = "SELECT digest FROM entries WHERE name=$name";
                    command.Parameters.AddWithValue("$name", key.Name);
                    var previous = (byte[])command.ExecuteScalar()!;
                    var evidence = new HistoryFileEvidence(key.Name[..64], previous);
                    if (!Owns(new(path), evidence, intent))
                        throw new IOException(UnknownOwnership(path));
                    command.CommandText = """
                        INSERT INTO retired VALUES ($id);
                        INSERT INTO retired_evidence VALUES ($id,$name,$digest);
                        INSERT INTO replacing VALUES ($id,$previous,$incoming)
                        """;
                    command.Parameters.AddWithValue("$id", id.ToString("D"));
                    command.Parameters.AddWithValue("$digest", previous);
                    command.Parameters.AddWithValue("$previous", JsonSerializer.Serialize(SourceStamp.Read(path)));
                    command.Parameters.AddWithValue("$incoming", JsonSerializer.Serialize(writer.SealedStamp));
                    command.ExecuteNonQuery();
                    replacements.Add(key, (RetiredPath(id), evidence));
                }
            }
            intent.Commit();
        }
        using var transaction = connection.BeginTransaction();
        // Waits for either transaction can outlast the derivative's consumer.
        // Freeze the publication set only after checking each surviving file.
        // The worker disposes any omitted staging after this transaction.
        var validated = new List<(HistoryWriter Writer, byte[] Digest)>(files.Count);
        foreach (var file in files)
        {
            if (!needed(file.Writer)) continue;
            try { file.Writer.VerifyStaging(file.Digest, cancellation); }
            catch (IOException) when (!needed(file.Writer)) { continue; }
            if (needed(file.Writer)) validated.Add(file);
        }
        using var protection = replacement == null ? null : LockForChange(replacement.Item, transaction);
        // The input can be superseded before its reader accepts the result.
        // Commit ownership with the files without setting a live verification.
        if (validated.Count > 0)
        {
            using var ownership = connection.CreateCommand();
            ownership.Transaction = transaction;
            ownership.CommandText = "INSERT OR IGNORE INTO recording_revisions(path,revision) VALUES ($path,$revision)";
            ownership.Parameters.AddWithValue("$path", RecordingPath(sourcePath, transaction));
            ownership.Parameters.AddWithValue("$revision", validated[0].Writer.Key.Revision);
            ownership.ExecuteNonQuery();
        }
        foreach (var (writer, digest) in validated)
        {
            var key = writer.Key;
            RequireIdentity(key.Name, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM replacing WHERE id=$stage;
                DELETE FROM staging WHERE id=$stage;
                DELETE FROM publishing WHERE name=$name;
                DELETE FROM cleared_entries WHERE name=$name;
                INSERT OR REPLACE INTO entries VALUES ($name,$rev,$symbol,$id,$series,$digest,$coverage,$hash,0)
                """;
            command.Parameters.AddWithValue("$stage", writer.Id.ToString("D"));
            command.Parameters.AddWithValue("$name", key.Name);
            command.Parameters.AddWithValue("$rev", key.Revision);
            command.Parameters.AddWithValue("$symbol", key.Symbol);
            command.Parameters.AddWithValue("$id", key.Instrument);
            command.Parameters.AddWithValue("$series", key.Series);
            command.Parameters.AddWithValue("$digest", digest);
            var ranges = key.Series == "clock" ? metadata : JsonSerializer.Serialize(writer.Minutes is { } minutes
                ? minutes with { Overview = facts with { FirstPrint15 = null, FirstCorrection15 = null } }
                : null);
            command.Parameters.AddWithValue("$coverage", ranges);
            command.Parameters.AddWithValue("$hash", SHA256.HashData(Encoding.UTF8.GetBytes(ranges)));
            command.ExecuteNonQuery();
        }
        cancellation.ThrowIfCancellationRequested();
        if (new DriveInfo(directory).AvailableFreeSpace < Cache.Options.FreeSpaceReserveBytes)
            throw InsufficientSpace();
        foreach (var (writer, _) in validated)
        {
            string target = Path.Combine(root, writer.Key.Name);
            if (replacement?.Original is { } original && !original.Verification!.Matches(FileSnapshot.Read(original.Header.Path)))
                throw new IOException("Original changed during preparation. Check integrity and retry.");
            // The journal only records intent. Revalidate under the publication
            // transaction, including the backup that File.Replace could overwrite.
            if (IsOriginal(writer.TemporaryPath, transaction) || IsOriginal(target, transaction))
                throw new IOException($"Cannot publish over an original. Staging ownership changed for {target}.");
            if (replacements.TryGetValue(writer.Key, out var previous))
            {
                var backup = new FileInfo(previous.Backup);
                if (!Owns(new(target), previous.Evidence, transaction)
                    || IsOriginal(backup.FullName, transaction) || backup.Exists || backup.LinkTarget != null)
                    throw new IOException($"Cannot replace a file with unverified ownership: {target}");
                writer.Publish(target, previous.Backup);
            }
            else writer.Publish(target);
        }
        transaction.Commit();
        if (replacements.Count != 0) ReclaimRetired();
    }

    private void ClearPublication(SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Keep disputed intents. Dropping one would let a later writer treat
        // the destination as an abandoned rename with no catalog evidence.
        command.CommandText = "DELETE FROM staging";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT name FROM publishing";
        var names = new List<string>();
        using (var rows = command.ExecuteReader())
            while (rows.Read())
                if (rows[0] is string name) names.Add(name);
        command.CommandText = "DELETE FROM publishing WHERE name=$name";
        var parameter = command.Parameters.Add("$name", SqliteType.Text);
        foreach (var name in names)
        {
            if (!IdentityIntact(name, transaction)) continue;
            parameter.Value = name;
            command.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        held.Dispose();
        connection.Dispose();
    }
}
