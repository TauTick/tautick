using System.Security.Cryptography;
using System.Text.Json;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public enum RecordingAvailability { Registered, Verified, Changed, Missing }
public sealed record RecordingInventory(string Path, RecordedContract Contract, ulong DeclaredStart, ulong? DeclaredEnd,
    RecordingAvailability Availability, string? Revision, DateTimeOffset? VerifiedUtc,
    bool CoverageChecked, IReadOnlyList<TradeCoverageRange> Coverage, IReadOnlyList<TradeCoverageRange> Quiet,
    IReadOnlyList<TradeCoverageRange> Gaps, bool MinutesCached, bool ExecutionsCached)
{
    public string Schema => "GLBX.MDP3/mbo";
    public IReadOnlyList<string> SupportedSeries => ["trades", "15s", "M1", "M5", "M15", "M30", "H1", "H4", "session"];
}

public sealed partial class LocalMarketData
{
    public RecordingHeader RegisterFile(string path, CancellationToken cancellation = default)
    {
        using var catalog = new HistoryCatalog(root);
        return Register(catalog, Path.GetFullPath(path), cancellation);
    }

    /// <summary>Reuse a verified picker mapping only while the selected original still matches.</summary>
    public RecordingHeader ChartHeader(string path, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        using var catalog = new HistoryCatalog(root);
        path = Path.GetFullPath(path);
        return catalog.VerifiedHeader(path) ?? Register(catalog, path, cancellation);
    }

    private RecordingHeader Register(HistoryCatalog catalog, string path, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        long observation = catalog.BeginObservation();
        var (header, stamp, bytes) = catalog.ScanHeader(path, observation);
        header = catalog.Register(header, observation, stamp);
        progress?.Invoke(new("register", path, bytes));
        return header;
    }

    /// <summary>Report declared bounds and verified exchange-time evidence without preparing data.</summary>
    public IReadOnlyList<RecordingInventory> Discover(string? symbol = null, CancellationToken cancellation = default)
    {
        using var catalog = new HistoryCatalog(root);
        return catalog.Discover(symbol, cancellation).Select(row => row.Item).ToList().AsReadOnly();
    }
}

internal sealed partial class HistoryCatalog
{
    public RecordingHeader? VerifiedHeader(string path)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT verification,registered_stamp,header FROM recordings WHERE path=$path AND verification IS NOT NULL";
        command.Parameters.AddWithValue("$path", RecordingPath(path));
        using var row = command.ExecuteReader();
        if (!row.Read()) return null;
        var verified = JsonSerializer.Deserialize<Verification>(row.GetString(0));
        var registered = JsonSerializer.Deserialize<FileSnapshot?>(row.GetString(1));
        return verified != null && MatchesRegistration(FileSnapshot.Read(path), registered, verified)
            ? JsonSerializer.Deserialize<RecordingHeader>(row.GetString(2)) : null;
    }

    // Hashing and decoding the header are separate reads of the open file.
    // Even a matching digest cannot support metadata reuse if the second
    // read fails. Only invalidate observations up to this verification.
    public RecordingHeader ReadHashedHeader(string path, FileStream file, FileSnapshot opened,
        long observation, CancellationToken cancellation, string? detachedRevision = null)
    {
        try
        {
            file.Position = 0;
            // Keep the exact compressed prefix used by the decoder in the hash.
            // A rename can change ctime at any point, including during rewind.
            using var digest = detachedRevision == null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var input = new ObservedStream(file, _ => cancellation.ThrowIfCancellationRequested(), digest);
            // A selected series proves only its own contract. Before accepting
            // a shared digest, check every mapping, even on a prepared hit.
            var (contracts, start, end) = DatabentoMboReader.ValidateRecording(input, cancellation, onlyIfMultiple: true);
            var header = new RecordingHeader(path, contracts, start, end);
            var current = FileSnapshot.Read(file.SafeFileHandle);
            var live = FileSnapshot.Read(path);
            if (live == opened && current == opened)
                return header;

            // Research requires a live path. Ordinary readers may finish a
            // detached snapshot only if the prefix and remaining bytes together
            // reproduce the original revision, even after an in-place rewrite.
            if (digest != null && live.Identity != opened.Identity && current.Stamp == opened.Stamp)
            {
                input.CopyTo(Stream.Null);
                if (Convert.ToHexString(digest.GetHashAndReset()) == detachedRevision)
                    return header;
            }
            throw new InvalidDataException($"Recording changed during verification: {path}");
        }
        catch
        {
            RequireReverification(path, observation);
            throw;
        }
    }

    // Both an explicit rescan and a candidate refresh supersede the metadata
    // shortcut when the original can no longer supply a valid header.
    public (RecordingHeader Header, FileSnapshot Stamp, long Bytes) ScanHeader(string path, long observation,
        CancellationToken cancellation = default)
    {
        try
        {
            using var file = File.OpenRead(path);
            var stamp = FileSnapshot.Read(file.SafeFileHandle);
            using var input = new ObservedStream(file, _ => cancellation.ThrowIfCancellationRequested());
            var header = LocalMarketData.ReadHeader(path, input);
            if (!stamp.Matches(file, path))
                throw new IOException($"Recording changed during registration: {path}");
            return (header, stamp, file.Position);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
        catch
        {
            RequireReverification(path, observation);
            throw;
        }
    }

    private static bool MatchesRegistration(FileSnapshot live, FileSnapshot? registered, Verification? verified)
    {
        if (registered == null) return false;
        // A previous catalog can have change time on the verified digest alone.
        // Its header belongs to the same revision. Header-only rows need a rescan.
        if (verified == null) return registered == live;
        return verified.Matches(live) && (registered == live ||
            registered.Value.ChangeTime == null && registered.Value.Stamp == live.Stamp);
    }

    public IEnumerable<(RecordingInventory Item, RecordingHeader Header, FileSnapshot? Snapshot, RecordingFacts? Facts)> Discover(
        string? symbol, CancellationToken token, bool calendar = false)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT header,verification,registered_stamp FROM {CurrentRecordings} ORDER BY day,path";
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            var header = JsonSerializer.Deserialize<RecordingHeader>(rows.GetString(0))!;
            var verified = rows.IsDBNull(1) ? null : JsonSerializer.Deserialize<Verification>(rows.GetString(1));
            RecordingAvailability status;
            FileSnapshot? snapshot = null;
            try
            {
                var live = FileSnapshot.Read(header.Path);
                var registered = JsonSerializer.Deserialize<FileSnapshot?>(rows.GetString(2));
                status = !MatchesRegistration(live, registered, verified) ? RecordingAvailability.Changed :
                    verified == null ? RecordingAvailability.Registered : RecordingAvailability.Verified;
                if (registered == live || status != RecordingAvailability.Changed) snapshot = live;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                status = RecordingAvailability.Missing;
            }

            foreach (var contract in header.Contracts.Where(c => symbol == null || c.Symbol == symbol))
            {
                token.ThrowIfCancellationRequested();
                if (calendar && !FuturesContract.TryResolve(contract.Symbol, null, out _)) continue;
                Entry? Cached(string series)
                {
                    if (verified == null || status == RecordingAvailability.Changed) return null;
                    var key = new FileKey(verified.Revision, contract.Symbol, contract.Id, series);
                    return Find(key) is { Damaged: false } entry && File.Exists(Path.Combine(directory, key.Name))
                        ? entry : null;
                }
                var minutes = Cached("m1");
                var facts = Cached("clock")?.Facts ?? (calendar ? minutes?.Minutes?.Overview : null);
                var coverage = facts?.Coverage.ToArray() ?? [];
                var gaps = new List<TradeCoverageRange>();
                var quiet = new List<TradeCoverageRange>();
                if (facts != null)
                {
                    ulong cursor = header.DeclaredStart;
                    var prints = facts.FirstPrint15 ?? facts.FirstPrint;
                    ulong width = facts.FirstPrint15 == null ? HistoryProjection.Minute : HistoryProjection.FifteenSeconds;
                    var buckets = prints.Keys.Order().ToArray();
                    int index = 0;
                    foreach (var range in coverage)
                    {
                        if (range.StartNanoseconds > cursor) gaps.Add(new(cursor, range.StartNanoseconds));
                        cursor = Math.Max(cursor, range.EndNanoseconds);
                        // Only label covered buckets with no publications. Leave the
                        // interior of a bucket containing a print unspecified.
                        ulong t = range.StartNanoseconds;
                        while (index < buckets.Length && buckets[index] < range.EndNanoseconds)
                        {
                            ulong start = buckets[index];
                            if (start > t) quiet.Add(new(t, start));
                            t = Math.Max(t, checked(start + width));
                            if (t > range.EndNanoseconds) break;
                            index++;
                        }
                        if (t < range.EndNanoseconds) quiet.Add(new(t, range.EndNanoseconds));
                    }
                    if (header.DeclaredEnd is { } endTime && cursor < endTime) gaps.Add(new(cursor, endTime));
                }
                var item = new RecordingInventory(header.Path, contract, header.DeclaredStart, header.DeclaredEnd, status,
                    verified?.Revision, verified?.VerifiedUtc, facts != null, coverage,
                    HistoryProjection.MergeCoverage(quiet), gaps.AsReadOnly(), minutes != null, Cached("trades") != null);
                yield return (item, header, snapshot, facts);
            }
        }
    }
}
