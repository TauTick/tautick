using System.Security.Cryptography;
using DatabentoDotNet.Dbn;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Adapters.Databento;

public enum CacheAction { CheckIntegrity, Clear, Rebuild }
public enum CacheOutcome { Verified, Changed, Missing, Unreadable, Damaged, Cleared, Rebuilt, Skipped, Failed }

public sealed record CacheRecording(string Path, string? Revision, DateTimeOffset? VerifiedUtc)
{
    public bool AmbiguousHistory { get; internal init; }

    // Older catalogs retained a header per revision, with no verification
    // time or reliable ordering. A unique digest is still usable evidence.
    internal CacheRecording WithPrior(string revision) =>
        VerifiedUtc != null || AmbiguousHistory || Revision == revision ? this :
        Revision == null ? this with { Revision = revision } :
        this with { Revision = null, AmbiguousHistory = true };
}
public sealed record CacheResult(string Path, CacheItem? Item, CacheOutcome Outcome, string Detail);

/// <summary>One physical file, even when several paths identify the same bytes.</summary>
public sealed class CacheItem
{
    internal CacheItem(FileKey key, string name, long? generation, FileSnapshot? snapshot, string[] paths,
        string? protection, bool damaged, DateOnly[] exchangeDays, bool interrupted, string? disputedRevision = null)
    {
        Key = key;
        Name = name;
        InvalidIdentity = disputedRevision != null;
        ReportingRevision = disputedRevision ?? key.Revision;
        Legacy = !InvalidIdentity && name != key.Name;
        Generation = generation;
        Snapshot = snapshot;
        Paths = Array.AsReadOnly(paths);
        Protection = protection;
        Damaged = damaged;
        ExchangeDays = Array.AsReadOnly(exchangeDays);
        Interrupted = interrupted;
    }

    internal FileKey Key { get; }
    internal string ReportingRevision { get; }
    internal string Name { get; }
    internal long? Generation { get; }
    internal FileSnapshot? Snapshot { get; }
    internal string SourcePath => Paths.FirstOrDefault() ?? "";
    public string Revision => Key.Revision;
    public string Symbol => Key.Symbol;
    public uint Instrument => Key.Instrument;
    public string Series => InvalidIdentity && FileName is { } file ? file[65..^4] : Key.Series;
    public IReadOnlyList<string> Paths { get; }
    public IReadOnlyList<DateOnly> ExchangeDays { get; }
    public long Bytes => Snapshot?.Length ?? 0;
    public bool Cleared => Generation == null;
    public bool Interrupted { get; }
    public bool Damaged { get; }
    public bool InvalidIdentity { get; }
    public string? FileName => FileKey.IsName(Name) ? Name : null;
    public bool Legacy { get; }
    public string? Protection { get; }
    public bool CanClear => !Cleared && Protection == null;
    public bool CanRebuild => !Legacy && Paths.Count != 0 && Protection == null;
}

public sealed class CachePreview
{
    private readonly CacheRecording[] rebuildInputs;

    internal CachePreview(string root, CacheRecording[] recordings, CacheItem[] items)
    {
        Root = root;
        Recordings = Array.AsReadOnly(recordings);
        Items = Array.AsReadOnly(items);
        var needed = items.Where(i => i.CanRebuild).SelectMany(i => i.Paths).ToHashSet(LocalMarketData.PathComparer);
        rebuildInputs = recordings.Where(r => needed.Contains(r.Path)).ToArray();
    }

    internal string Root { get; }
    public IReadOnlyList<CacheRecording> Recordings { get; }
    public IReadOnlyList<CacheItem> Items { get; }
    public long ReclaimableBytes => Items.Where(i => i.CanClear).Sum(i => i.Bytes);
    public int? WorkCount(CacheAction action) => action == CacheAction.CheckIntegrity && Recordings.Any(r => r.Revision == null)
        ? null : Items.Count + Inputs(action).Count;

    internal IReadOnlyList<CacheRecording> Inputs(CacheAction action) => action switch
    {
        CacheAction.Clear => [],
        CacheAction.Rebuild => rebuildInputs,
        _ => Recordings
    };
}

public sealed partial class LocalMarketData
{
    /// <summary>Null folder selects all registrations, including direct opens. An explicit
    /// path list always narrows that scope. No discovery, source reads, schema changes or writer recovery.</summary>
    public CachePreview PreviewCache(string? folder = null, IReadOnlyCollection<string>? recordings = null,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!File.Exists(Path.Combine(root, "history.sqlite"))) return new(root, [], []);
        using var catalog = new HistoryCatalog(root, readOnly: true);
        return catalog.Preview(folder == null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
            recordings?.Select(Path.GetFullPath).ToHashSet(PathComparer), cancellation);
    }

    /// <summary>Clear and rebuild only the previewed set. Integrity also checks files
    /// identified by a selected recording's first verification. Cancellation stops between
    /// publications and never rolls back a completed entry. The callback also reports partial results.</summary>
    public IReadOnlyList<CacheResult> ManageCache(CachePreview preview, CacheAction action,
        CancellationToken cancellation = default, Action<CacheResult>? completed = null)
    {
        if (!PathComparer.Equals(root, preview.Root) || !Enum.IsDefined(action))
            throw new ArgumentException("Choose a cache preview from this library and a valid action.");
        cancellation.ThrowIfCancellationRequested();
        var results = new List<CacheResult>();
        void Done(CacheResult result)
        {
            results.Add(result);
            completed?.Invoke(result);
        }
        if (preview.Recordings.Count == 0 && preview.Items.Count == 0) return results;
        if (!File.Exists(Path.Combine(root, "history.sqlite")))
            throw new IOException("The history catalog is unavailable. Reconnect it and refresh the preview.");
        using var catalog = new HistoryCatalog(root);
        var verified = new Dictionary<string, Recording>(StringComparer.Ordinal);
        var newCopies = new Dictionary<string, string>(PathComparer);
        foreach (var source in preview.Inputs(action))
        {
            cancellation.ThrowIfCancellationRequested();
            var result = CheckSource(catalog, source, cancellation, out var input);
            if (input != null)
            {
                string revision = input.Verification!.Revision;
                verified.TryAdd(revision, input);
                if (action == CacheAction.CheckIntegrity && source.Revision == null)
                    newCopies.Add(source.Path, revision);
            }
            Done(result);
        }

        IEnumerable<CacheItem> items = preview.Items;
        if (newCopies.Count != 0)
        {
            // A new path may identify already prepared bytes. Only add the
            // newly verified revisions and check each physical file once.
            var linked = catalog.Preview(null, newCopies.Keys.ToHashSet(PathComparer), cancellation);
            items = items.UnionBy(linked.Items.Where(i => i.Paths.Any(p => newCopies[p] == i.ReportingRevision)), i => i.Name);
        }
        foreach (var item in items)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = item.SourcePath;
            CacheResult result;
            try
            {
                if (item.InvalidIdentity || (item.Legacy || item.Cleared) && !catalog.IdentityIntact(item.Name))
                    result = new(path, item, action == CacheAction.CheckIntegrity ? CacheOutcome.Damaged : CacheOutcome.Skipped,
                        CacheIdentityException.Recovery);
                else if (action != CacheAction.CheckIntegrity && item.Protection != null)
                    result = new(path, item, CacheOutcome.Skipped, item.Protection);
                else if (item.Legacy && action != CacheAction.Clear)
                    result = new(path, item, CacheOutcome.Skipped,
                        "This legacy format supports clearing only. Open the chart to prepare current data.");
                else if (action == CacheAction.Rebuild && item.Paths.Count == 0)
                    result = new(path, item, CacheOutcome.Skipped, "No recording path. Register and verify an exact copy to rebuild.");
                else if (action != CacheAction.Rebuild && item.Cleared)
                    result = new(path, item, CacheOutcome.Skipped, item.Interrupted
                        ? "Rebuild interrupted before commit. Choose Rebuild to retry." : "Already cleared.");
                else
                {
                    progress?.Invoke(new(action.ToString(), path, results.Count, item.Series));
                    using var writer = catalog.Writer(cancellation, recover: action == CacheAction.Rebuild, retry: item);
                    if (action == CacheAction.CheckIntegrity)
                        result = catalog.CheckEntry(item, progress, cancellation);
                    else if (action == CacheAction.Clear)
                    {
                        catalog.ClearEntry(item, cancellation);
                        result = new(path, item, CacheOutcome.Cleared, "Cleared.");
                    }
                    else if (verified.TryGetValue(item.Revision, out var input) &&
                        input.Header.UniqueInstrument(item.Symbol) == item.Instrument)
                    {
                        var start = DateTimeOffset.UnixEpoch.AddDays(input.Header.DeclaredStart / HistoryProjection.Day);
                        var request = new HistoryRequest(item.Symbol, start, start.AddDays(1), SourcePath: input.Header.Path);
                        new HistoryLoad(root, request, catalog, progress, cancellation).Rebuild(input, item);
                        result = new(input.Header.Path, item, CacheOutcome.Rebuilt, "Rebuilt and validated.");
                    }
                    else result = new(path, item, CacheOutcome.Skipped,
                        "Reconnect an exact copy of this revision and retry. Open changed recordings separately.");
                }
            }
            catch (CacheIdentityException ex)
            {
                result = new(path, item, action == CacheAction.CheckIntegrity ? CacheOutcome.Damaged : CacheOutcome.Skipped, ex.Message);
            }
            catch (CacheProtectionException ex) { result = new(path, item, CacheOutcome.Skipped, ex.Message); }
            catch (Microsoft.Data.Sqlite.SqliteException ex)
            {
                result = new(path, item, CacheOutcome.Failed, $"Catalog update failed. Preview again and retry. {ex.Message}");
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                result = new(path, item, CacheOutcome.Failed, $"Check access and retry. {ex.Message}");
            }
            Done(result);
        }
        return results;
    }

    private static bool IsReadFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or DbnException or ZstdException or ArgumentException or OverflowException;

    internal static (RecordingHeader Header, string Revision) ReadRecording(string path, FileStream file,
        Action<int> received, CancellationToken token, Action<string>? rejected = null)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new ObservedStream(file, received, digest);
        try
        {
            var (contracts, start, end) = DatabentoMboReader.ValidateRecording(stream, token);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Unexpected bytes after the recording.");
            return (new(path, contracts, start, end), Convert.ToHexString(digest.GetHashAndReset()));
        }
        catch (Exception ex) when (rejected != null && ex is InvalidDataException or DbnException or ZstdException or EndOfStreamException)
        {
            // A decoder may stop before EOF. Attribute the failure only to
            // the complete compressed revision, never to the prior path alone.
            stream.CopyTo(System.IO.Stream.Null);
            rejected(Convert.ToHexString(digest.GetHashAndReset()));
            throw;
        }
    }

    private CacheResult CheckSource(HistoryCatalog catalog, CacheRecording source, CancellationToken token,
        out Recording? input)
    {
        input = null;
        string path = source.Path;
        long observation = catalog.BeginObservation();
        string? rejected = null;
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var snapshot = FileSnapshot.Read(file.SafeFileHandle);
            long count = 0;
            var (header, revision) = ReadRecording(path, file, n =>
            {
                token.ThrowIfCancellationRequested();
                if (count == 0 || count >> 23 != (count + n) >> 23) progress?.Invoke(new("verify", path, count + n));
                count += n;
            }, token, revision =>
            {
                if (snapshot.Matches(file, path)) rejected = revision;
            });
            if (FileSnapshot.Read(file.SafeFileHandle) != snapshot || FileSnapshot.Read(path) != snapshot)
            {
                catalog.RequireReverification(path, observation);
                return new(path, null, CacheOutcome.Changed, "Changed during verification. Rescan and verify again.");
            }
            token.ThrowIfCancellationRequested();
            var verification = Verification.FromHash(snapshot, revision, observation);
            if (catalog.ConfirmRecording(source, header, verification) is string conflict)
                return new(path, null, CacheOutcome.Changed, conflict);
            input = new(header, verification);
            return new(path, null, CacheOutcome.Verified, $"Verified · {revision[..12]}");
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            catalog.RequireReverification(path, observation, rejectedPayload: rejected);
            return ex is FileNotFoundException or DirectoryNotFoundException
                ? new(path, null, CacheOutcome.Missing, "Missing original. Reconnect it and retry.")
                : new(path, null, CacheOutcome.Unreadable, $"Unreadable original. Check access or restore it. {ex.Message}");
        }
    }
}

internal sealed class CacheProtectionException(string message) : IOException(message);

internal sealed class CacheIdentityException() : IOException(CacheIdentityException.Recovery)
{
    public const string Recovery = "Damaged catalog identity or checksum. Restore a matching catalog backup or register the originals in a fresh cache.";
}

internal sealed record CacheReplacement(CacheItem Item, Recording Original);
