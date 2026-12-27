using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

internal sealed partial class HistoryCatalog
{
    // A rescan or a successful open can change the revision associated with a path.
    // Preserve every known owner, including the single header kept by older catalogs.
    private const string Owners =
        "SELECT path,json_extract(verification,'$.Revision') AS revision,0 AS prior FROM recordings WHERE verification IS NOT NULL";
    private const string PreviousOwners = " UNION ALL SELECT json_extract(header,'$.Path'),revision,1 FROM previous_recordings";
    private const string OtherOwners = " UNION ALL SELECT path,revision,0 FROM recording_revisions";
    // A failed import in an older catalog retains the hash and time for
    // discovery. Once the same bytes fail validation, recover the prior
    // identity without treating that failed hash as a successful load.
    private const string LatestVerification = """
        coalesce(CASE WHEN json_extract(r.verification,'$.RejectedPayload') IS NULL THEN r.verification END,
            (SELECT verification FROM recording_revisions
            WHERE path=r.path AND verification IS NOT NULL ORDER BY rowid DESC LIMIT 1))
        """;

    // Hash and decode outside the writer transaction. A successful load can
    // establish or replace a digest while the preview is open or the check runs.
    public string? ConfirmRecording(CacheRecording source, RecordingHeader header, Verification verification)
    {
        using var transaction = connection.BeginTransaction();
        string path = RecordingPath(header.Path, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT json_extract({LatestVerification},'$.Revision'),registered_stamp FROM recordings r WHERE path=$path";
        command.Parameters.AddWithValue("$path", path);
        var current = new CacheRecording(path, null, null);
        FileSnapshot? registered = null;
        using (var row = command.ExecuteReader())
            if (row.Read())
            {
                if (!row.IsDBNull(0)) current = current with { Revision = row.GetString(0) };
                registered = JsonSerializer.Deserialize<FileSnapshot?>(row.GetString(1));
            }
        if (current.Revision == null)
        {
            // Recheck the upgrade evidence under the same lock as Register.
            command.CommandText = OperatingSystem.IsWindows()
                ? "SELECT revision FROM previous_recordings WHERE path_key(json_extract(header,'$.Path'))=path_key($path) LIMIT 2"
                : "SELECT revision FROM previous_recordings WHERE json_extract(header,'$.Path')=$path LIMIT 2";
            using var rows = command.ExecuteReader();
            while (rows.Read()) current = current.WithPrior(rows.GetString(0));
        }
        if (current.AmbiguousHistory || source.AmbiguousHistory)
            return "Multiple prior revisions have no recorded order. Open the intended recording and refresh the preview.";
        string? latest = current.Revision;
        if (latest != null && latest != verification.Revision)
        {
            RequireReverification(transaction, path, verification.Observation, latest);
            transaction.Commit();
            return $"Changed since {latest[..12]}. Restore the original or rescan and open the new recording.";
        }
        if (source.Revision != null && source.Revision != verification.Revision)
            return "Another recording was accepted since the preview. Refresh the preview.";
        var snapshot = verification.Snapshot()!.Value;
        if (latest == null && registered != null && registered != snapshot)
            return "Changed since registration. Rescan and verify again.";
        if (!Register(transaction, header, verification.Observation, snapshot, verification).Accepted)
            return "A newer observation superseded this check. Refresh the preview.";
        transaction.Commit();
        return null;
    }

    public CachePreview Preview(string? folder, HashSet<string>? paths, CancellationToken token)
    {
        bool Selected(string path) => (paths == null || paths.Contains(path)) &&
            (folder == null || LocalMarketData.PathComparer.Equals(Path.GetDirectoryName(path), folder));
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var tables = new HashSet<string>();
        command.CommandText = "SELECT name FROM sqlite_schema WHERE type='table'";
        using (var rows = command.ExecuteReader())
            while (rows.Read()) tables.Add(rows.GetString(0));

        var selected = new Dictionary<string, CacheRecording>(LocalMarketData.PathComparer);
        var originals = new HashSet<string>(LocalMarketData.PathComparer);
        // A changed header severs the current verification on rescan. Keep the
        // last digest visible and check against it until a new load accepts the change.
        var verification = tables.Contains("recording_revisions") ? LatestVerification : "verification";
        command.CommandText = $"SELECT path,{verification} FROM recordings r ORDER BY day,path";
        using (var rows = command.ExecuteReader())
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string path = rows.GetString(0);
                originals.Add(path);
                if (!Selected(path)) continue;
                var verified = rows.IsDBNull(1) ? null : JsonSerializer.Deserialize<Verification>(rows.GetString(1));
                selected.TryAdd(path, new(path, verified?.Revision, verified?.VerifiedUtc));
            }
        if (tables.Contains("folder_scans"))
        {
            // Include failed header reads too, so checking an individual unreadable file
            // reports an actionable error instead of silently checking nothing.
            command.CommandText = "SELECT json_extract(value,'$.Path') FROM folder_scans,json_each(files)";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string path = rows.GetString(0);
                if (Selected(path)) selected.TryAdd(path, new(path, null, null));
            }
        }
        var owners = new Dictionary<string, List<string>>();
        var known = Owners + (tables.Contains("previous_recordings") ? PreviousOwners : "") +
            (tables.Contains("recording_revisions") ? OtherOwners : "");
        command.CommandText = $"SELECT path,revision,max(prior) FROM ({known}) GROUP BY path,revision";
        using (var rows = command.ExecuteReader())
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string revision = rows.GetString(1);
                if (!owners.TryGetValue(revision, out var list)) owners.Add(revision, list = []);
                string path = rows.GetString(0);
                list.Add(path);
                if (rows.GetBoolean(2) && selected.TryGetValue(path, out var source) && source.VerifiedUtc == null)
                    selected[path] = source.WithPrior(revision);
            }

        var replacements = tables.Contains("replacing") ? Replacements(transaction) : [];
        var pending = new Dictionary<string, bool>();
        if (tables.Contains("publishing"))
        {
            command.CommandText = "SELECT name,revision,symbol,instrument,series FROM publishing";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                bool valid = ReadKey(rows, out var name, out _);
                pending[name] = valid;
            }
        }
        var pins = tables.Contains("pin_files") ? "(SELECT group_concat(pin, ', ') FROM pin_files WHERE file=name)" : "NULL";
        command.CommandText = $"""
            SELECT name,revision,symbol,instrument,series,rowid,digest,damaged,{pins},coverage,coverage_hash,{ValidEntryFields}
            FROM entries
            """ + (tables.Contains("cleared_entries")
                ? " UNION ALL SELECT name,revision,symbol,instrument,series,NULL,NULL,0,NULL,NULL,NULL,1 FROM cleared_entries"
                : "") + " ORDER BY revision,symbol,instrument,series";
        var items = new List<CacheItem>();
        var days = new Dictionary<(string Revision, string Symbol, uint Instrument), DateOnly[]>();
        using (var rows = command.ExecuteReader())
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                bool valid = ReadKey(rows, out var name, out var key) && pending.GetValueOrDefault(name, true);
                string revision = key.Revision;
                // A damaged revision can still be attributed for reporting
                // when a known revision reproduces the complete filename.
                // Never use that association to authorize a file operation.
                if (!valid && FileKey.IsName(name))
                    revision = owners.Keys.FirstOrDefault(r => (key with { Revision = r }).Matches(name)) ?? revision;
                var all = owners.GetValueOrDefault(revision) ?? [];
                var included = all.Where(Selected).ToArray();
                // Older catalogs could retain a binary after forgetting the
                // only path for its revision. Only a whole-library selection
                // includes such files, even if a folder used to own them.
                if (included.Length == 0 && (folder != null || paths != null)) continue;
                long? generation = rows.IsDBNull(5) ? null : rows.GetInt64(5);
                if (!valid || !rows.GetBoolean(11))
                {
                    FileSnapshot? observed = null;
                    if (FileKey.IsName(name))
                    {
                        var file = new FileInfo(Path.Combine(directory, name));
                        try
                        {
                            if (!originals.Contains(file.FullName) && file.Exists && file.LinkTarget == null)
                                observed = FileSnapshot.Read(file.FullName);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                    items.Add(new(key, name, generation, observed, included, CacheIdentityException.Recovery,
                        damaged: true, [], interrupted: false, disputedRevision: revision));
                    continue;
                }
                bool legacy = name != key.Name;
                var reasons = new List<string>();
                if (!rows.IsDBNull(8)) reasons.Add($"Pinned · {rows.GetString(8)}");
                if (all.Count > included.Length) reasons.Add($"Shared outside selection · {all.First(p => !Selected(p))}");
                string target = Path.Combine(directory, name);
                FileSnapshot? snapshot = null;
                bool interrupted = false;
                try
                {
                    if (originals.Contains(target))
                        reasons.Add("Registered recording");
                    else if (new FileInfo(target).LinkTarget != null)
                        reasons.Add("Symbolic link at cache path");
                    else if (replacements.TryGetValue(name, out var previous) && File.Exists(RetiredPath(previous.Id)))
                    {
                        var backup = new FileInfo(RetiredPath(previous.Id));
                        var stamp = File.Exists(target) ? SourceStamp.Read(target) : null;
                        if (!originals.Contains(backup.FullName) && backup.LinkTarget == null)
                        {
                            snapshot = FileSnapshot.Read(backup.FullName);
                            interrupted = previous.Matches(backup, snapshot.Value.Stamp, target, stamp);
                        }
                        if (!interrupted) reasons.Add("Cannot establish replacement ownership");
                    }
                    else if (File.Exists(target))
                    {
                        snapshot = FileSnapshot.Read(target);
                        // A failed new publication leaves no committed file.
                        // The next writer reclaims only an owned destination.
                        interrupted = generation == null && pending.ContainsKey(name) &&
                            new HistoryFileEvidence(name[..64]).Matches(new(target));
                        if (!interrupted && (generation == null || !new HistoryFileEvidence(name[..64], (byte[])rows[6]).Matches(new(target))))
                            reasons.Add(UnknownOwnership(target));
                    }
                    using var probe = File.OpenHandle(target + ".use", FileMode.Open, FileAccess.Read, FileShare.None);
                }
                catch (FileNotFoundException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    reasons.Add("Active reader or access denied");
                }

                bool damaged = rows.GetBoolean(7) || generation != null && snapshot == null;
                var group = (revision, key.Symbol, key.Instrument);
                if (!legacy && !damaged && generation != null && key.Series != "trades")
                {
                    var json = rows.GetString(9);
                    if (!SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)).SequenceEqual((byte[])rows[10]))
                        damaged = true;
                    else
                    {
                        var facts = key.Series == "clock" ? JsonSerializer.Deserialize<RecordingFacts>(json)
                            : JsonSerializer.Deserialize<MinuteIndex>(json)?.Overview;
                        if (facts != null)
                            days[group] = facts.FirstPrint.Keys.Select(t => DateOnly.FromDayNumber(
                                DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber + (int)(t / HistoryProjection.Day)))
                                .Distinct().Order().ToArray();
                    }
                }
                items.Add(new(key, name, generation, snapshot, included, reasons.Count == 0 ? null : string.Join(" · ", reasons),
                    damaged, legacy ? [] : days.GetValueOrDefault(group) ?? [], interrupted));
            }
        return new(directory, selected.Values.ToArray(), items.ToArray());
    }

    private void RequireGeneration(CacheItem item, SqliteTransaction? transaction = null)
    {
        RequireIdentity(item.Name, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT rowid FROM entries WHERE name=$name";
        command.Parameters.AddWithValue("$name", item.Name);
        if ((long?)command.ExecuteScalar() != item.Generation)
            throw new CacheProtectionException("Entry changed. Refresh the preview.");
        if (item.Cleared)
        {
            command.CommandText = "SELECT 1 FROM cleared_entries WHERE name=$name";
            if (command.ExecuteScalar() == null)
                throw new CacheProtectionException("Cleared selection changed. Refresh the preview.");
        }
    }

    // Only take the exclusive lease for the actual mutation. The writer serializes
    // preparation with repair and eviction. SQLite excludes new registrations and pins.
    private IDisposable LockForChange(CacheItem item, SqliteTransaction transaction, bool recovering = false)
    {
        RequireGeneration(item, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT pin FROM pin_files WHERE file=$name";
        command.Parameters.AddWithValue("$name", item.Name);
        if (command.ExecuteScalar() is string pin) throw new CacheProtectionException($"Pinned · {pin}");
        command.CommandText = $"SELECT path FROM ({Owners + PreviousOwners + OtherOwners}) WHERE revision=$revision";
        command.Parameters.AddWithValue("$revision", item.Revision);
        using (var rows = command.ExecuteReader())
            while (rows.Read())
                if (!item.Paths.Contains(rows.GetString(0), LocalMarketData.PathComparer))
                    throw new CacheProtectionException($"Shared outside preview · {rows.GetString(0)}");
        string target = Path.Combine(directory, item.Name);
        if (IsOriginal(target, transaction)) throw new CacheProtectionException("Registered original recording.");
        var snapshot = File.Exists(target) ? FileSnapshot.Read(target) : (FileSnapshot?)null;
        var expected = item.Cleared && !recovering ? null : item.Snapshot;
        if (new FileInfo(target).LinkTarget != null || (item.Interrupted && !item.Cleared
                ? snapshot?.Stamp != expected?.Stamp : snapshot != expected))
            throw new CacheProtectionException("File changed. Refresh the preview.");
        try { return File.OpenHandle(target + ".use", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new CacheProtectionException("Active reader. Close the chart or retry later."); }
    }

    public void ClearEntry(CacheItem item, CancellationToken token)
    {
        using var transaction = connection.BeginTransaction();
        RequireRestored(item.Name, transaction);
        using var lease = LockForChange(item, transaction);
        string name = item.Name;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT digest FROM entries WHERE name=$name";
        command.Parameters.AddWithValue("$name", name);
        var evidence = new HistoryFileEvidence(name[..64], (byte[])command.ExecuteScalar()!);
        var file = new FileInfo(Path.Combine(directory, name));
        command.CommandText = """
            INSERT OR REPLACE INTO cleared_entries SELECT name,revision,symbol,instrument,series FROM entries WHERE name=$name AND NOT $legacy;
            DELETE FROM entries WHERE name=$name
            """;
        command.Parameters.AddWithValue("$legacy", item.Legacy);
        command.ExecuteNonQuery();
        token.ThrowIfCancellationRequested();
        if (item.Snapshot != null)
        {
            if (!Owns(file, evidence, transaction)) throw new CacheProtectionException("Cache ownership changed.");
            file.Delete();
        }
        transaction.Commit();
    }

    private static string UnknownOwnership(string target) =>
        $"Cannot establish cache ownership at {target}\nKeep originals in place. " +
        "Only if you can confirm this is derived cache data, move this file outside the cache, then preview again and rebuild. " +
        "If unsure, use a fresh cache.";

    public CacheResult CheckEntry(CacheItem item, Action<HistoryProgress>? progress, CancellationToken token)
    {
        RequireRestored(item.Name);
        RequireGeneration(item);
        string path = item.SourcePath;
        var key = item.Key;
        string target = Path.Combine(directory, key.Name);
        if (IsOriginal(target) || new FileInfo(target).LinkTarget != null)
            throw new CacheProtectionException("Registered recording or symbolic link.");
        var entry = Find(key);
        try
        {
            if (entry is not { Damaged: false })
                throw new HistoryCacheException("Catalog metadata failed validation.");
            using var file = new IndexedHistoryFile(target, key, entry.Digest);
            file.Validate(token, n => progress?.Invoke(new($"check-{key.Series}", path, n)));
            RequireGeneration(item);
            if (FileSnapshot.Read(target) != file.Opened) throw new IOException("Cache file changed during validation.");
            return new(path, item, CacheOutcome.Verified, "Validated index and all blocks.");
        }
        catch (HistoryCacheException ex)
        {
            Quarantine(key);
            // A damaged file may no longer have enough evidence for replacement,
            // including when it was truncated after the preview.
            if (entry != null && File.Exists(target) && !new HistoryFileEvidence(item.Name[..64], entry.Digest).Matches(new(target)))
                return new(path, item, CacheOutcome.Damaged, UnknownOwnership(target));
            return new(path, item, CacheOutcome.Damaged, $"Damaged cache. Rebuild from the verified original. {ex.Message}");
        }
    }
}
