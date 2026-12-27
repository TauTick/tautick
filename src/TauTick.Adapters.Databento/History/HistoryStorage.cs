using System.Text.Json;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed record HistoryCacheOptions(long? MemoryBytes = null, long DiskBytes = 100_000_000_000,
    long FreeSpaceReserveBytes = 1_000_000_000);

public sealed record HistoryCacheUsage(long MemoryBudget, long ResidentBytes, long ActiveBytes,
    long IndexReads, long BlockReads, long CatalogDecodes, long SharedWaits);

public sealed record HistoryPin(string Name, string Symbol, uint InstrumentId, DateTimeOffset StartUtc,
    DateTimeOffset EndUtc, TimeSpan? Interval, HistoryCursor Cursor)
{
    // Older pins carry only a publication cursor. Retain that conservative limit.
    public bool IncludeTrailingNotices { get; init; }
    public decimal? TickSize { get; init; }

    public HistoryRequest Request() => new(Symbol, StartUtc, EndUtc, AsOf: Cursor)
        { PinName = Name, IncludeTrailingNotices = IncludeTrailingNotices };
}
public sealed record HistoryDiskUsage(long Bytes, long PinnedBytes, long Budget, long FreeSpaceReserve);

public sealed partial class LocalMarketData
{
    public HistoryCacheUsage MemoryUsage => cache.Usage;
    public void ReleaseUnusedMemory() => cache.ReleaseUnused();

    public HistoryDiskUsage DiskUsage()
    {
        using var catalog = new HistoryCatalog(root);
        return catalog.Storage(cache.Options);
    }

    /// <summary>Set limits for all clients of this library in this process and reclaim eligible files.</summary>
    public HistoryDiskUsage ConfigureCache(HistoryCacheOptions options, CancellationToken cancellation = default)
    {
        using var catalog = new HistoryCatalog(root);
        using var writer = catalog.Writer(cancellation);
        cache.Configure(options);
        if (!catalog.Allocator(options, cancellation)(0)) throw HistoryCatalog.InsufficientSpace();
        return catalog.Storage(options);
    }

    public IReadOnlyList<HistoryPin> Pins()
    {
        using var catalog = new HistoryCatalog(root);
        return catalog.Pins();
    }

    /// <summary>A null interval means trades. Protect the exact physical dependencies
    /// of the completed read, including clocks for corrections from later recordings.</summary>
    public async Task<HistoryPin> PinAsync(string name, HistoryRequest request, TimeSpan? interval = null,
        CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        HistorySource? source = null;
        var inputs = new List<Recording>();
        using var lease = new HistoryLease();
        if (interval is { } width)
        {
            await foreach (var batch in Stream(request, width, 1024,
                (loads, coverage, from, to) => Bars(loads, coverage, from, to, width), cancellation, lease, capture: inputs))
                source = batch.Source;
        }
        else
        {
            await foreach (var batch in Stream(request, null, 1024, Trades, cancellation, lease, capture: inputs))
                source = batch.Source;
        }
        var pin = new HistoryPin(name, request.Symbol, source!.InstrumentId, request.StartUtc, request.EndUtc,
            interval, source.Cursor) { TickSize = source.Contract?.TickSize, IncludeTrailingNotices = !source.IsCursorLimited };
        using var catalog = new HistoryCatalog(root);
        var keys = source.Segments.SelectMany(segment =>
        {
            var clock = new FileKey(segment.Origin.Revision, request.Symbol, source.InstrumentId, "clock");
            return segment.Series == "clock" ? new[] { clock } : [clock, clock with { Series = segment.Series }];
        });
        catalog.SetPin(name, pin, inputs, keys, cancellation);
        return pin;
    }

    public void Unpin(string name)
    {
        using var catalog = new HistoryCatalog(root);
        catalog.SetPin(name, null, [], [], default);
    }
}

internal sealed partial class HistoryCatalog
{
    public IReadOnlyList<HistoryPin> Pins()
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT selection FROM pinned_ranges ORDER BY pin";
        using var rows = command.ExecuteReader();
        var result = new List<HistoryPin>();
        while (rows.Read()) result.Add(JsonSerializer.Deserialize<HistoryPin>(rows.GetString(0))!);
        return result;
    }

    public Recording[]? PinnedInputs(HistoryRequest request, TimeSpan? interval, ulong from, ulong to)
    {
        if (request.CheckIntegrity || request.AsOf is not { SelectionRevision: { } revision } cursor)
            return null;
        // A live chart must resolve its own definitions, including when it is
        // about to save a second pin at an already protected MBO cursor.
        if (request.ResolveContract && request.PinName == null) return null;
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT selection,inputs FROM pinned_ranges
            WHERE revision=$revision AND ($name IS NULL OR pin=$name) ORDER BY pin
            """;
        command.Parameters.AddWithValue("$revision", revision);
        command.Parameters.AddWithValue("$name", (object?)request.PinName ?? DBNull.Value);
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            var pin = JsonSerializer.Deserialize<HistoryPin>(rows.GetString(0))!;
            if (pin.Symbol != request.Symbol || pin.Cursor != cursor) continue;
            // Legacy bare cursors can reuse the protected range and series.
            // An explicit pin also identifies the inputs for a drill-down.
            // Preparing any additional series still requires verified originals.
            if (request.PinName == null)
            {
                if (pin.Interval != interval) continue;
                var bounds = HistoryProjection.Range(new(pin.Symbol, pin.StartUtc, pin.EndUtc), pin.Interval);
                if (from < bounds.From || to > bounds.To) continue;
            }
            return JsonSerializer.Deserialize<Recording[]>(rows.GetString(1));
        }
        return null;
    }

    public void SetPin(string name, HistoryPin? pin, List<Recording> inputs, IEnumerable<FileKey> keys,
        CancellationToken token)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM pin_files WHERE pin=$name; DELETE FROM pinned_ranges WHERE pin=$name";
        command.Parameters.AddWithValue("$name", name);
        command.ExecuteNonQuery();
        if (pin != null)
        {
            command.CommandText = "INSERT INTO pinned_ranges VALUES ($name,$revision,$selection,$inputs)";
            command.Parameters.AddWithValue("$revision", pin.Cursor.SelectionRevision!);
            command.Parameters.AddWithValue("$selection", JsonSerializer.Serialize(pin));
            command.Parameters.AddWithValue("$inputs", JsonSerializer.Serialize(inputs));
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO pin_files VALUES ($name,$file)";
            var parameter = command.Parameters.Add("$file", Microsoft.Data.Sqlite.SqliteType.Text);
            foreach (var key in keys.Distinct())
            {
                parameter.Value = key.Name;
                command.ExecuteNonQuery();
            }
        }
        token.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    // Shared handles also cover selected files that the enumerator has not opened yet.
    // The small coordination files are permanent, avoiding unlink/recreate races.
    public void Protect(FileKey key, HistoryLease lease)
    {
        // A maintenance probe or final rename holds the exclusive handle only
        // briefly. A simultaneous new reader can retry before resolving the entry.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var handle = File.OpenHandle(Path.Combine(directory, key.Name + ".use"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.ReadWrite);
                lease.OnRelease(handle.Dispose);
                return;
            }
            catch (IOException ex) when (ex.HResult is 11 or 32 or unchecked((int)0x80070020) && attempt < 10)
            {
                Thread.Sleep(10);
            }
        }
    }

    public IDisposable Writer(CancellationToken token, bool recover = true, CacheItem? retry = null)
    {
        var path = Path.Combine(directory, "history.writer");
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            Microsoft.Win32.SafeHandles.SafeFileHandle writer;
            try { writer = File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (ex.HResult is 11 or 32 or unchecked((int)0x80070020) && attempt < 12000)
            {
                token.WaitHandle.WaitOne(25);
                continue;
            }
            try
            {
                RestoreReplacements();
                if (!recover) return writer;
                // Discovery can precede deletion by a directory scan. Recheck
                // both registration and the current bytes at the mutation.
                var unfinished = Inventory(unpublishedOnly: true);
                using (var transaction = connection.BeginTransaction())
                {
                    // A retry can meet a reader or a different occupant after
                    // preview. Recheck before removing the uncommitted output.
                    using var lease = retry is { Cleared: true, Interrupted: true } && File.Exists(Path.Combine(directory, retry.Name))
                        ? LockForChange(retry, transaction, recovering: true) : null;
                    foreach (var item in unfinished)
                        if (item.Evidence != null && IdentityIntact(item.File.Name, transaction) &&
                            Owns(item.File, item.Evidence, transaction)) item.File.Delete();
                    ClearPublication(transaction);
                    transaction.Commit();
                }
                ReclaimRetired();
                return writer;
            }
            catch
            {
                writer.Dispose();
                throw;
            }
        }
    }

    private string RetiredPath(Guid id) => Path.Combine(directory, $"history-{id:D}.retired");

    private static readonly string OriginalLookup = OperatingSystem.IsWindows()
        ? "SELECT 1 FROM windows_recording_paths JOIN recordings USING (path) WHERE key=path_key($path)"
        : "SELECT 1 FROM recordings WHERE path=$path";

    private bool IsOriginal(string path, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = OriginalLookup;
        command.Parameters.AddWithValue("$path", path);
        return command.ExecuteScalar() != null;
    }

    public HistoryWriter Stage(FileKey key, Func<int, bool> reserve) =>
        new(directory, key, reserve, path => IsOriginal(path), id =>
        {
            // An unaccepted input has no registration proving its digest yet.
            // Journal just this temporary name and the expected binary identity.
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO staging VALUES ($id,$name)";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$name", key.Name);
            command.ExecuteNonQuery();
        });

    private bool Owns(FileInfo file, HistoryFileEvidence evidence, SqliteTransaction? transaction = null) =>
        !IsOriginal(file.FullName, transaction) && evidence.Matches(file);

    private List<(Guid Id, FileInfo File, HistoryFileEvidence? Evidence)> Retired(bool reclaim = false)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id,name,digest FROM retired LEFT JOIN retired_evidence USING(id)" +
            (reclaim ? " WHERE id NOT IN (SELECT id FROM replacing)" : "");
        using var rows = command.ExecuteReader();
        var result = new List<(Guid, FileInfo, HistoryFileEvidence?)>();
        while (rows.Read())
        {
            var id = Guid.ParseExact(rows.GetString(0), "D");
            var file = new FileInfo(RetiredPath(id));
            if (rows.IsDBNull(1))
            {
                // Pre-journal rows carry no evidence and only need catalog cleanup.
                if (reclaim) result.Add((id, file, null));
            }
            else if (rows[1] is string name && FileKey.IsName(name) && rows[2] is byte[] { Length: 32 } digest)
                result.Add((id, file, new(name[..64], digest)));
            else if (!reclaim && file.Exists && file.LinkTarget == null && !IsOriginal(file.FullName))
                result.Add((id, file, null));
        }
        return result;
    }

    // Replacing an open file can leave the old inode consuming space after
    // unlink. Keep a named backup and charge it until the last handle closes.
    // Only the writer uses these names, so no new reader can open the backup.
    private void ReclaimRetired()
    {
        foreach (var (id, file, evidence) in Retired(reclaim: true))
        {
            using var transaction = connection.BeginTransaction();
            try
            {
                if (evidence != null && Owns(file, evidence, transaction))
                {
                    File.OpenHandle(file.FullName, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
                    file.Delete();
                }
            }
            catch (FileNotFoundException) { }
            catch (IOException) { continue; }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM retired_evidence WHERE id=$id; DELETE FROM retired WHERE id=$id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    // Unknown ownership still reserves disk space, but supplies no evidence
    // for recovery or eviction.
    private sealed record Stored(FileInfo File, HistoryFileEvidence? Evidence, bool Pinned, bool Retired = false);
    private List<Stored> Inventory(bool unpublishedOnly = false)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT name,revision,symbol,instrument,series,0,1,NULL,1 FROM publishing
            WHERE NOT EXISTS(SELECT 1 FROM entries WHERE entries.name=publishing.name)
            UNION ALL
            SELECT name,revision,symbol,instrument,series,EXISTS(SELECT 1 FROM pin_files WHERE file=name),0,digest,{ValidEntryFields}
            FROM entries
            """;
        using var rows = command.ExecuteReader();
        var files = new List<Stored>();
        var catalogued = new HashSet<string>(StringComparer.Ordinal);
        var disputed = new Dictionary<string, bool>(StringComparer.Ordinal);
        while (rows.Read())
        {
            if (!ReadKey(rows, out var name, out var key) || !rows.GetBoolean(8))
            {
                // Either the key or the name might be wrong. Neither side
                // may make a file look like an abandoned pre-journal rename.
                if (FileKey.IsName(name)) disputed[name] = rows.GetBoolean(5);
                if (key.Series is "clock" or "m1" or "trades")
                {
                    disputed.TryAdd(key.Name, false);
                    disputed.TryAdd(key.LegacyName, false);
                }
                continue;
            }
            catalogued.Add(name);
            bool pending = rows.GetBoolean(6);
            if (unpublishedOnly && !pending) continue;
            var file = new FileInfo(Path.Combine(directory, name));
            if (!file.Exists) continue;
            // An intent can survive rollback even if the rename never happened.
            // The destination may now belong to someone else.
            var evidence = new HistoryFileEvidence(name[..64], pending ? null : (byte[])rows[7]);
            // A committed name still reserves space for unidentified damage,
            // but registration definitively establishes a different owner.
            if (IsOriginal(file.FullName) || pending && !evidence.Matches(file)) continue;
            files.Add(new(file, evidence, rows.GetBoolean(5)));
        }
        rows.Close();
        files.AddRange(InterruptedFiles(catalogued, disputed));
        if (!unpublishedOnly)
            foreach (var (_, file, evidence) in Retired())
                if (evidence == null || Owns(file, evidence)) files.Add(new(file, evidence, Pinned: false, Retired: true));
        return files;
    }

    // Older writers renamed files before committing the catalog. Recover only
    // files whose identity header matches a verified recording and contract.
    // A filename alone never establishes ownership of a user's file.
    private IEnumerable<Stored> InterruptedFiles(HashSet<string> catalogued, Dictionary<string, bool> disputed)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id,name FROM staging";
        var staging = new Dictionary<string, string>();
        using (var rows = command.ExecuteReader())
            while (rows.Read())
                if (FileKey.IsName(rows.GetString(1))) staging.Add($"history-{rows.GetString(0)}.tmp", rows.GetString(1));
        HashSet<string>? names = null;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
        {
            string name = file.Name;
            if (catalogued.Contains(name)) continue;
            // The original writer used a bare GUID. Both naming conventions
            // require the same independent evidence from the binary header.
            int prefix = name.StartsWith("history-", StringComparison.Ordinal) ? 8 : 0;
            bool staged = name.EndsWith(".tmp", StringComparison.Ordinal)
                && Guid.TryParseExact(name.AsSpan(prefix, name.Length - prefix - 4), "D", out _);
            if (!staged && (name.IndexOf('.') != 64 || name[64..] is not (".clock.bin" or ".m1.bin" or ".trades.bin")))
                continue;
            if (IsOriginal(file.FullName)) continue;
            if (disputed.TryGetValue(name, out bool pinned))
            {
                if (file.LinkTarget == null) yield return new(file, null, pinned);
                continue;
            }
            if (!staged && !(names ??= DerivedNames(catalogued)).Contains(name)) continue;
            string? identity;
            try
            {
                identity = HistoryFileEvidence.ReadIdentity(file);
            }
            // A live writer already reserves its own staging bytes.
            catch (IOException ex) when (staged && ex.HResult is 11 or 32 or unchecked((int)0x80070020)) { continue; }
            if (identity == null) continue;
            if (staged ? staging.GetValueOrDefault(name)?.StartsWith(identity, StringComparison.Ordinal) == true
                    || (names ??= DerivedNames(catalogued)).Any(n => n.StartsWith(identity, StringComparison.Ordinal))
                : name.StartsWith(identity, StringComparison.Ordinal))
                yield return new(file, new(identity), Pinned: false);
        }
    }

    private HashSet<string> DerivedNames(HashSet<string> catalogued)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT header,json_extract(verification,'$.Revision') FROM recordings WHERE verification IS NOT NULL
            UNION ALL SELECT header,revision FROM previous_recordings
            """;
        using var rows = command.ExecuteReader();
        var names = new HashSet<string>(catalogued, StringComparer.Ordinal);
        while (rows.Read())
        {
            var header = JsonSerializer.Deserialize<RecordingHeader>(rows.GetString(0))!;
            string revision = rows.GetString(1);
            foreach (var contract in header.Contracts)
            foreach (string series in new[] { "clock", "m1", "trades" })
            {
                var key = new FileKey(revision, contract.Symbol, contract.Id, series);
                names.Add(key.Name);
                names.Add(key.LegacyName);
            }
        }
        return names;
    }

    public HistoryDiskUsage Storage(HistoryCacheOptions options)
    {
        var files = Inventory();
        return new(files.Sum(f => f.File.Length), files.Where(f => f.Pinned).Sum(f => f.File.Length),
            options.DiskBytes, options.FreeSpaceReserveBytes);
    }

    // One writer holds the directory reservation until publication or rollback.
    // Charge every staged byte, including the index, before writing it.
    public static IOException InsufficientSpace() =>
        new("Insufficient history cache space. Check the disk budget, free-space reserve, pins and active readers.");

    public Func<long, bool> Allocator(HistoryCacheOptions options, CancellationToken token, bool evict = true)
    {
        var files = Inventory();
        long remaining = options.DiskBytes - files.Sum(f => f.File.Length);
        var drive = new DriveInfo(directory);
        long Free() => drive.AvailableFreeSpace - options.FreeSpaceReserveBytes;
        long available = Free();
        var candidates = new Queue<Stored>(files.Where(f => f.Evidence != null && !f.Pinned && !f.Retired).OrderBy(f => f.File.LastAccessTimeUtc)
            .ThenBy(f => f.File.Name, StringComparer.Ordinal));
        return bytes =>
        {
            token.ThrowIfCancellationRequested();
            // The local balance includes reservations for buffered writes. Other
            // processes may have consumed additional space since the last block.
            if (bytes >= 0) available = Math.Min(available, Free());
            while (bytes >= 0 && (remaining < bytes || available < bytes))
            {
                token.ThrowIfCancellationRequested();
                if (!evict || !candidates.TryDequeue(out var candidate))
                    return false;
                var file = candidate.File;
                Microsoft.Win32.SafeHandles.SafeFileHandle exclusive;
                try
                {
                    exclusive = File.OpenHandle(file.FullName + ".use", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) { continue; }
                using (exclusive)
                {
                    using var transaction = connection.BeginTransaction();
                    if (candidate.Evidence?.IndexDigest == null || !IdentityIntact(file.Name, transaction) ||
                        !Owns(file, candidate.Evidence, transaction)) continue;
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "DELETE FROM entries WHERE name=$name AND NOT EXISTS(SELECT 1 FROM pin_files WHERE file=$name)" +
                        $" AND NOT EXISTS({AwaitingRestore})";
                    command.Parameters.AddWithValue("$name", file.Name);
                    if (command.ExecuteNonQuery() != 1) continue;
                    long size = file.Length;
                    file.Delete();
                    transaction.Commit();
                    remaining += size;
                    available = Free();
                }
            }
            remaining -= bytes;
            available -= bytes;
            return true;
        };
    }
}
