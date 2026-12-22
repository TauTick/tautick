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

    private RecordingHeader Register(HistoryCatalog catalog, string path, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        long observation = catalog.BeginObservation();
        var (header, stamp, bytes) = catalog.ScanHeader(path, observation);
        catalog.Register(header, observation, stamp);
        progress?.Invoke(new("register", path, bytes));
        return header;
    }

    /// <summary>Report declared bounds and verified exchange-time evidence without preparing data.</summary>
    public IReadOnlyList<RecordingInventory> Discover(string? symbol = null, CancellationToken cancellation = default)
    {
        using var catalog = new HistoryCatalog(root);
        return catalog.Discover(symbol, cancellation);
    }
}

internal sealed partial class HistoryCatalog
{
    // Hashing and decoding the header are separate reads of the open file.
    // Even a matching digest cannot support metadata reuse if the second
    // read fails. Only invalidate observations up to this verification.
    public RecordingHeader ReadHashedHeader(string path, FileStream file, FileSnapshot opened,
        long observation, bool requireLivePath)
    {
        try
        {
            file.Position = 0;
            var header = LocalMarketData.ReadHeader(path, file);
            // An ordinary reader may finish the original after a rename.
            // Exporting a research path requires a live match as well.
            var live = FileSnapshot.Read(path);
            if (SourceStamp.Read(file.SafeFileHandle) != opened.Stamp ||
                (requireLivePath || live.Stamp.Identity == opened.Stamp.Identity) && live != opened)
                throw new InvalidDataException($"Recording changed during verification: {path}");
            return header;
        }
        catch
        {
            RequireReverification(path, observation);
            throw;
        }
    }

    // Both an explicit rescan and a candidate refresh supersede the metadata
    // shortcut when the original can no longer supply a valid header.
    public (RecordingHeader Header, SourceStamp Stamp, long Bytes) ScanHeader(string path, long observation)
    {
        try
        {
            using var file = File.OpenRead(path);
            var stamp = SourceStamp.Read(file.SafeFileHandle);
            var header = LocalMarketData.ReadHeader(path, file);
            if (stamp != SourceStamp.Read(path))
                throw new IOException($"Recording changed during registration: {path}");
            return (header, stamp, file.Position);
        }
        catch
        {
            RequireReverification(path, observation);
            throw;
        }
    }

    public IReadOnlyList<RecordingInventory> Discover(string? symbol, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT header,verification,registered_stamp FROM recordings ORDER BY day,path";
        using var rows = command.ExecuteReader();
        var result = new List<RecordingInventory>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            var header = JsonSerializer.Deserialize<RecordingHeader>(rows.GetString(0))!;
            var verified = rows.IsDBNull(1) ? null : JsonSerializer.Deserialize<Verification>(rows.GetString(1));
            RecordingAvailability status;
            try
            {
                var live = FileSnapshot.Read(header.Path);
                status = live.Stamp != JsonSerializer.Deserialize<SourceStamp>(rows.GetString(2)) ||
                    verified != null && !verified.Matches(live) ? RecordingAvailability.Changed :
                    verified == null ? RecordingAvailability.Registered : RecordingAvailability.Verified;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                status = RecordingAvailability.Missing;
            }

            foreach (var contract in header.Contracts.Where(c => symbol == null || c.Symbol == symbol))
            {
                token.ThrowIfCancellationRequested();
                Entry? Cached(string series)
                {
                    if (verified == null || status == RecordingAvailability.Changed) return null;
                    var key = new FileKey(verified.Revision, contract.Symbol, contract.Id, series);
                    return Find(key) is { Damaged: false } entry && File.Exists(Path.Combine(directory, key.Name))
                        ? entry : null;
                }
                var facts = Cached("clock")?.Facts;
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
                result.Add(new(header.Path, contract, header.DeclaredStart, header.DeclaredEnd, status,
                    verified?.Revision, verified?.VerifiedUtc, facts != null, coverage,
                    HistoryProjection.MergeCoverage(quiet), gaps.AsReadOnly(), Cached("m1") != null, Cached("trades") != null));
            }
        }
        return result.AsReadOnly();
    }
}
