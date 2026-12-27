using System.Security.Cryptography;
using DatabentoDotNet.Dbn;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Adapters.Databento;

public sealed record HistoryProgress(string Stage, string Path, long Count, string? Message = null);

/// <summary>One recording in a request. Pin the verified revision and completed clock before streaming.</summary>
internal sealed class HistoryLoad(string root, HistoryRequest request, HistoryCatalog catalog,
    Action<HistoryProgress>? progress, CancellationToken cancellation, (int Ordinal, string Revision)? researchInput = null)
{
    // A regular chart accepts a local file, never an offline catalog substitute.
    public bool RequireOriginal { get; init; }
    public FileSnapshot? OriginalSnapshot => verified.Snapshot();
    public long OriginalLength => verified.Stamp!.Length;
    private long bytes;
    private int blocksRead;
    private bool offline;
    private bool prepared;
    private readonly HashSet<FileKey> validated = [];
    private bool needsData;
    private bool protectedData;
    private Entry? selectedClock;
    private RecordingFacts? minuteOverview;
    public bool Complete { get; private set; }
    private readonly HashSet<FileKey> repairs = [];
    private string? warning;
    private string selectionReason = "";
    private string path = "";
    private Verification verified = null!;
    private bool pendingVerification;
    private Recording[]? verifiedCopies;
    private FileKey clockKey = null!;
    private FileKey dataKey = null!;
    public RecordingHeader Header { get; private set; } = null!;
    public RecordingFacts Facts { get; private set; } = null!;
    // Coverage can start before the first event, and a late print can predate the header.
    public ulong IdentityStart => Math.Min(Header.DeclaredStart, Facts.FirstActivity ?? Header.DeclaredStart);
    public HistoryOrigin Origin { get; private set; } = null!;
    public HistoryClock Clock { get; private set; }
    public bool Offline => offline;
    public bool HasEvents { get; private set; }
    public uint Instrument { get; private set; }
    public long OriginalBytesRead => bytes;
    public InstrumentIdentity Contract { get; set; } = null!; // Assigned by cross-recording identity validation.
    public decimal? ApplicableTick { get; set; }
    public IReadOnlyList<TradeCoverageRange> Coverage { get; private set; } = [];
    public HistorySegment Segment => new(Origin, Header.DeclaredStart, Header.DeclaredEnd, verified.VerifiedUtc,
        Clock.Position.Record == 0 ? null : Clock.Position, Coverage, !prepared, bytes, warning, blocksRead)
        { SelectionReason = selectionReason, Series = needsData ? dataKey.Series : "clock", ExchangeWatermark = Clock.Watermark };

    public Recording PinInput => new(Header, verified, Reason: "Pinned selection")
        { PinnedContract = Contract, PinnedTickConstraint = ApplicableTick };

    // Resolve the revision before consulting any coverage or preparation
    // evidence. The same inspected input can then be bound to the winning read.
    public Recording Inspect(Recording recording, bool pinned = false)
    {
        path = recording.Header.Path;
        verifiedCopies = recording.VerifiedCopies;
        if (pinned || verifiedCopies != null)
        {
            // The path can now identify a different revision. Never refresh the
            // live registration or use replacement bytes to rebuild this pin.
            Header = recording.Header;
            if (pinned && recording.PinnedContract != null)
            {
                Contract = recording.PinnedContract;
                ApplicableTick = recording.PinnedTickConstraint ?? Contract.TickSize;
            }
            var live = catalog.CurrentVerification(recording);
            verified = live ?? recording.Verification!;
            offline = live == null;
            if (offline) Warn($"Original revision unavailable. Using pinned data. {path}");
        }
        else if (RequireOriginal)
        {
            try { Header = Resolve(recording); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or DbnException or ZstdException)
            {
                throw new InvalidDataException($"Cannot verify {path}. Check the daily recording and select it again. {ex.Message}", ex);
            }
        }
        else
            Header = WithResearchContext(() => Resolve(recording));

        Instrument = Header.UniqueInstrument(request.Symbol)
            ?? throw new InvalidDataException($"Recording {path} no longer uniquely maps {request.Symbol} on this UTC day.");
        Origin = new(path, verified.Revision);
        return recording with { Header = Header, Verification = verified, RegisteredStamp = verified.Snapshot() };
    }

    public void Select(string reason, string series, bool cursorFile)
    {
        selectionReason = reason;
        if (cursorFile && request.AsOf is { } cursor && cursor.Origin.Revision != verified.Revision)
            throw new InvalidDataException($"Cursor revision {cursor.Origin.Revision} no longer matches {path} ({verified.Revision}).");

        clockKey = new(verified.Revision, request.Symbol, Instrument, "clock");
        dataKey = clockKey with { Series = series };
    }

    private bool FinalOverview(long? limit) =>
        RequireOriginal && dataKey.Series == "m1" && limit == null && !request.CheckIntegrity;

    // Reserve all known dependencies before a preparation on an earlier day
    // can evict a later day's offline data. An unknown clock is resolved first.
    public void Protect(HistoryLease lease, HistoryWindow window, long? limit)
    {
        // A regular chart always reads final M1 contributions. Reserve the
        // self-contained minute entry before looking for a playback clock.
        if (FinalOverview(limit))
        {
            catalog.Protect(dataKey, lease);
            protectedData = true;
            minuteOverview = catalog.FindForRead(dataKey)?.Minutes?.Overview;
            if (minuteOverview?.FinalClock != null) return;
        }
        catalog.Protect(clockKey, lease);
        selectedClock = catalog.FindForRead(clockKey);
        ProtectSeries(lease, selectedClock, window, limit);
    }

    private void ProtectSeries(HistoryLease lease, Entry? entry, HistoryWindow window, long? limit)
    {
        if (protectedData) return;
        if (window.NeedsSeries(Header, entry?.Facts, dataKey.Series, limit))
        {
            catalog.Protect(dataKey, lease);
            protectedData = true;
        }
    }

    public bool Initialize(HistoryLease lease, HistoryWindow window, long? limit, bool tryAlternative)
    {
        var entry = selectedClock;
        if (minuteOverview?.FinalClock == null && entry == null)
        {
            // Cover the publication window, including a build shared with other
            // readers. Transfer protection to the request only for visible data.
            bool stage = window.CanStageSeries(Header, limit) && catalog.Find(dataKey) == null;
            using var publishing = new HistoryLease();
            if (stage && !protectedData) catalog.Protect(dataKey, publishing);
            Prepare(clock: true, data: stage,
                keepData: facts => window.NeedsSeries(Header, facts, dataKey.Series, limit));
            entry = catalog.RequireEntry(clockKey);
            ProtectSeries(lease, entry, window, limit);
        }
        // A new cold build (including a quiet day) already observed the last
        // event. Legacy caches need just the final indexed block below.
        var summary = minuteOverview ?? (entry is { Damaged: false } ? entry.Facts : null);
        if (FinalOverview(limit) && summary?.FinalClock is { } final)
        {
            Facts = summary;
            Clock = final;
            HasEvents = Clock.Position.Record != 0;
            Complete = true;
        }
        else
        {
            bool retry = false;
            Clock = ReadClock(entry, (file, facts) =>
            {
                HasEvents = file.HasRows;
                Facts = facts;
                // A file-local position applies only to the selected recording.
                // Resolve an empty automatic candidate before seeking that position.
                retry = tryAlternative && (!HasEvents || limit > file.LastRecord);
                if (retry) return default;
                var clock = file.At(limit);
                Complete = clock.Position.Record == file.LastRecord;
                return clock;
            });
            if (retry)
            {
                AcceptPreparedInput();
                return false;
            }
        }
        Coverage = window.VisibleCoverage(Facts, Clock);
        needsData = window.NeedsSeries(Header, Facts, dataKey.Series, Clock.Position.Record);
        if (needsData)
        {
            if (!protectedData) catalog.Protect(dataKey, lease);
            if (minuteOverview?.FinalClock == null && catalog.FindForRead(dataKey) == null)
                Prepare(clock: false, data: true);
        }
        AcceptPreparedInput();
        return true;
    }

    // Hashing establishes the key used to find or prepare this recording.
    // Only a completed decode or an existing preparation proves the payload.
    // Publish with the original observation so later checks always win.
    private void AcceptPreparedInput()
    {
        if (!pendingVerification) return;
        catalog.Register(Header, verified);
        pendingVerification = false;
    }

    // Keep only the accepted input, never a disposed chart plan or its cancellation token.
    public RecordingTimeline Timeline(DateTimeOffset midnight) =>
        DeferredTimeline(root, request, PinInput, Instrument, midnight, progress);

    private static RecordingTimeline DeferredTimeline(string root, HistoryRequest request, Recording input,
        uint instrument, DateTimeOffset midnight, Action<HistoryProgress>? progress)
    {
        string revision = input.Verification!.Revision;
        return new(revision.ToLowerInvariant(), request.Symbol, instrument, midnight, token =>
        {
            token.ThrowIfCancellationRequested();
            using var catalog = new HistoryCatalog(root);
            catalog.RecoverBeforeRead(token);
            using var lease = new HistoryLease();
            var load = new HistoryLoad(root, request, catalog, progress, token)
            {
                path = input.Header.Path, Header = input.Header, verified = input.Verification, Instrument = instrument
            };
            load.Select("Replay range", "m1", false);
            catalog.Protect(load.clockKey, lease);
            if (catalog.FindForRead(load.clockKey) == null)
                load.Prepare(clock: true, data: false);
            return load.ReadClock(null, (file, _) => file.ReplayBoundaries(midnight, token));
        });
    }

    private T ReadClock<T>(Entry? entry, Func<IndexedHistoryFile, RecordingFacts, T> read)
    {
        entry ??= catalog.RequireEntry(clockKey);
        while (true)
        {
            try
            {
                using var file = Open(clockKey, entry);
                return read(file, entry.Facts!);
            }
            catch (HistoryCacheException ex)
            {
                entry = Repair(clockKey, entry, ex);
            }
        }
    }

    private bool HasPrints(RecordingFacts facts, long record, ulong from, ulong to) =>
        facts.HasPrints(dataKey.Series, record, from, to);

    private bool ShouldRead(ulong from, ulong to) =>
        needsData && (request.CheckIntegrity && !validated.Contains(dataKey)
            || HasPrints(Facts, Clock.Position.Record, from, to));

    public IEnumerable<PublishedTrade> Trades(ulong from, ulong to) =>
        ShouldRead(from, to) ? VisibleTrades(from, to) : [];

    private IEnumerable<PublishedTrade> VisibleTrades(ulong from, ulong to) =>
        HistoryProjection.Trades(Rows(from, to, r => IndexedHistoryFile.Trade(r, Instrument)), Clock, from, to);

    public IEnumerable<CandleVersion> CandleVersions(ulong from, ulong to)
    {
        if (!ShouldRead(from, to))
            return [];
        if (dataKey.Series == "m1")
            return Rows(from, to, IndexedHistoryFile.Minute);
        if (Facts.FirstCorrection15 is { } corrections)
            return HistoryProjection.FifteenSecondVersions(Rows(from, to, IndexedHistoryFile.Print),
                Clock, from, to, corrections);
        return ReadClock(null, (file, _) => HistoryProjection.FifteenSecondVersions(VisibleTrades(from, to), record =>
        {
            cancellation.ThrowIfCancellationRequested();
            return file.At(record);
        }));
    }

    private IEnumerable<T> Rows<T>(ulong from, ulong to, Func<ReadOnlySpan<byte>, T> decode)
    {
        var entry = catalog.RequireEntry(dataKey);
        IEnumerable<T> Read(Entry current)
        {
            using var file = Open(dataKey, current);
            foreach (var row in file.Rows(from, to, decode, Block, cancellation, Complete ? current.Minutes : null))
                yield return row;
        }

        // A later block can fail after earlier batches have been delivered. Retry only
        // on this revision and discard exactly the prefix already passed to the projection.
        int delivered = 0;
        while (true)
        {
            using var rows = Read(entry).Skip(delivered).GetEnumerator();
            while (true)
            {
                try
                {
                    if (!rows.MoveNext())
                        yield break;
                }
                catch (HistoryCacheException ex)
                {
                    entry = Repair(dataKey, entry, ex);
                    // Repair can repack legacy minutes in a new order. Replay the
                    // whole day into the projection's latest-per-minute map.
                    if (dataKey.Series == "m1")
                        delivered = 0;
                    break;
                }
                delivered++;
                yield return rows.Current;
            }
        }
    }

    private IndexedHistoryFile Open(FileKey key, Entry entry)
    {
        if (entry.Damaged)
            throw new HistoryCacheException("Entry failed validation.");
        Report($"open-{key.Series}", 0);
        var file = new IndexedHistoryFile(Path.Combine(root, key.Name), key, entry.Digest,
            request.CheckIntegrity ? null : catalog.Cache, entry.Generation, scan: request.EndUtc - request.StartUtc > TimeSpan.FromDays(1));
        try
        {
            if (request.CheckIntegrity && !validated.Contains(key))
            {
                file.Validate(cancellation, n => Report($"check-{key.Series}", n));
                validated.Add(key);
            }
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private void Block(int count)
    {
        blocksRead++;
        if (count == 1 || count % 128 == 0)
            Report($"read-{dataKey.Series}", count);
    }

    private Entry Repair(FileKey key, Entry failed, HistoryCacheException error)
    {
        string condition = error.Missing ? "Missing" : "Damaged";
        string reason = $"{condition} {key.Series} cache for {key.Symbol} ({path}): {error.Message}";
        if (repairs.Contains(key))
            throw new InvalidDataException($"{reason} Already attempted repair.", error);
        try
        {
            bool rebuilt = Prepare(key == clockKey, key == dataKey, failed: failed, reason: reason, missing: error.Missing);
            var entry = catalog.RequireEntry(key);
            if (rebuilt)
            {
                repairs.Add(key);
                Warn($"{reason} Repaired from revision {verified.Revision}.");
            }
            else
                Warn($"{reason} Cache entry superseded. Retrying the current generation.");
            return entry;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException($"{reason} Repair failed: {ex.Message}", ex);
        }
    }

    private sealed class VerificationReadException(string revision, Exception failure)
        : IOException(failure.Message, failure)
    {
        public string Revision => revision;
    }

    // Shared work has no single segment ordinal. Attach the expected identity
    // at the waiting reader, including if its source vanished before decoding.
    private T WithResearchContext<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (researchInput is { } expected &&
            ex is IOException or InvalidDataException or UnauthorizedAccessException or DbnException or ZstdException)
        {
            throw new InvalidDataException($"Cannot read segment {expected.Ordinal} SHA-256 {expected.Revision} at {path}. {ex.Message}", ex);
        }
    }

    private RecordingHeader Resolve(Recording recording)
    {
        var old = recording.Verification;
        Verification? registered;
        Verification current;
        RecordingHeader header;
        try
        {
            var live = FileSnapshot.Read(path);
            // A research reader keeps its binding across requests. Its saved
            // stamp cannot override a newer digest or an invalidated stamp.
            registered = (researchInput == null && !RequireOriginal) || request.CheckIntegrity
                ? old : catalog.RegisteredVerification(path);
            if (!request.CheckIntegrity && registered?.Matches(live) == true && registered.Revision == old?.Revision)
            {
                verified = registered;
                return recording.Header;
            }
            // A forced check needs its own view of the current original. Two
            // different open files can have identical metadata after a rename.
            // Their preparations still share work once the digest is known.
            bool owner = true;
            var result = request.CheckIntegrity ? Verify(cancellation) :
                catalog.Cache.Share(("verify", path, live, catalog.LatestObservation(path)), Verify, cancellation, out owner);
            if (owner) bytes += result.Bytes;
            current = result.Verified;
            header = result.Header;
            if (RequireOriginal && !current.Matches(FileSnapshot.Read(path)))
                throw new IOException($"Recording changed during verification: {path}");

            (Verification Verified, RecordingHeader Header, long Bytes) Verify(CancellationToken token)
            {
                using var writer = new HistoryCatalog(root);
                long observation = writer.BeginObservation();
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var opened = FileSnapshot.Read(file.SafeFileHandle);
                long total = 0;
                using var input = new ObservedStream(file, n =>
                {
                    token.ThrowIfCancellationRequested();
                    if (total == 0 || total >> 23 != (total + n) >> 23)
                        progress?.Invoke(new("verify", path, total + n));
                    total += n;
                });
                string revision = Convert.ToHexString(SHA256.HashData(input));
                try
                {
                    writer.RequireReverification(path, observation, observedRevision: revision);
                    var actual = writer.ReadHashedHeader(path, file, opened, observation, token, revision);
                    return (Verification.FromHash(opened, revision, observation), actual, total + file.Position);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Each waiter must compare the observed bytes against its
                    // own prior verification, even if the path disappeared.
                    throw new VerificationReadException(revision, ex);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (old == null || RequireOriginal || request.CheckIntegrity
                || ex is VerificationReadException failure && failure.Revision != old.Revision)
                throw new IOException($"Original recording unavailable for verification: {path}", ex);
            offline = true;
            verified = old;
            Warn($"Original recording unavailable. Using cached data. {path}"
                + (old.Stamp == null ? " The recording must be reverified when available." : ""));
            return recording.Header;
        }
        // Moving a registration to a different day requires an explicit rescan.
        if (header.DeclaredStart / HistoryProjection.Day != recording.Header.DeclaredStart / HistoryProjection.Day)
            throw new InvalidDataException($"Recording {path} changed UTC day. Register again.");
        // A changed mapping still needs to be discoverable when the requested
        // symbol disappears. Older writers could save a digest before failing
        // to decode it. An invalidated digest needs the same proof as a new one.
        pendingVerification = registered?.Stamp == null || current.Revision != registered.Revision;
        if (pendingVerification && header.UniqueInstrument(request.Symbol) == null)
        {
            // No preparation will run for a removed symbol. ReadHashedHeader
            // has already validated the payload for multiple mappings.
            if (header.Contracts.Length == 1)
            {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var (_, revision) = LocalMarketData.ReadRecording(path, file, n => Observe("verify", n), cancellation);
                if (revision != current.Revision || !current.Snapshot()!.Value.Matches(file, path))
                    throw new InvalidDataException($"Recording changed during verification: {path}");
            }
            pendingVerification = false;
        }
        if (!pendingVerification) catalog.Register(header, current);
        if (researchInput is { } expected && current.Revision != expected.Revision)
            throw new InvalidDataException($"Required recording changed. Found {current.Revision}.");
        if (old != null && old.Revision != current.Revision)
            Warn($"Recording revision changed from {old.Revision} to {current.Revision}.");
        verified = current;
        return header;
    }

    private sealed record BuildDemand(Recording[] Inputs, FileKey? Requested,
        Func<RecordingFacts, bool>? Needed, CancellationToken Consumer)
    {
        public FileKey? Series => Consumer.IsCancellationRequested ? null : Requested;
    }

    private sealed record Preparation(long Bytes, IReadOnlySet<string> Rejected, long Records);

    private bool Prepare(bool clock, bool data, Func<RecordingFacts, bool>? keepData = null,
        Entry? failed = null, string? reason = null, bool missing = false)
    {
        var key = clock ? clockKey : dataKey;
        var demand = new BuildDemand(verifiedCopies ?? (offline ? [] : [PinInput]),
            clock && data ? dataKey : null, keepData, cancellation);
        // A caller can observe damage to a newly published file before
        // its producer leaves Share. Only repairs of the same failed
        // generation may join one another. A cold build has no generation.
        Preparation? Run(CancellationToken token, Func<BuildDemand[]> demands)
        {
            using var worker = new HistoryCatalog(root);
            var load = new HistoryLoad(root, request, worker, progress, token)
            {
                path = path, clockKey = clockKey, dataKey = dataKey
            };
            Preparation built;
            using (worker.Writer(token))
            {
                // A different request may have finished between the failed read and
                // acquiring the writer. Never quarantine its replacement.
                var current = worker.FindForRead(key);
                if (current != null && (failed == null || current.Generation != failed.Generation))
                    return null;
                if (reason != null)
                {
                    if (!missing) worker.Quarantine(key);
                    progress?.Invoke(new("repair", path, 0, reason));
                }
                built = load.Build(clock, demands);
            }
            // Once publication has committed, a listener cannot hold up the
            // next writer, including a repair of this very generation.
            load.Report("prepared", built.Records);
            return built;
        }

        return WithResearchContext(() =>
        {
            var result = catalog.Cache.Share((key, failed?.Generation), demand, Run, cancellation, out bool owner);
            // A superseded failure needs a fresh open. It did not use this
            // reader's one rebuild attempt for the series.
            if (result == null) return false;
            // A portable reference is bound by digest until preparation finishes.
            // An ordinary request or exported cursor is already bound to its path.
            if (verifiedCopies == null && result.Rejected.Contains(path))
                throw new InvalidDataException($"Original changed during preparation of {path}. Expected {verified.Revision}.");
            if (owner) bytes += result.Bytes;
            prepared = true;
            return true;
        });
    }

    // Prefer a waiting reader's copy, but any offered input for the exact
    // revision remains usable while at least one consumer needs the work.
    private FileStream OpenInput(BuildDemand[] demands, HashSet<string> rejected)
    {
        Exception? failure = null;
        foreach (var input in demands.OrderBy(d => d.Consumer.IsCancellationRequested).SelectMany(d => d.Inputs))
        {
            if (input.Verification?.Revision != clockKey.Revision || rejected.Contains(input.Header.Path)) continue;
            try
            {
                var source = File.Open(input.Header.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                path = input.Header.Path;
                verified = input.Verification;
                return source;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failure = ex; }
        }
        cancellation.ThrowIfCancellationRequested();
        throw new IOException($"Original recording required for {dataKey.Series}: {path}", failure);
    }

    // The maintenance caller already holds the writer. Use the same hash,
    // staging and validation path as repair, without quarantining good data
    // or making room by evicting an unrelated recording.
    public void Rebuild(Recording input, CacheItem item)
    {
        path = input.Header.Path;
        dataKey = item.Key;
        clockKey = dataKey with { Series = "clock" };
        var demand = new BuildDemand([input], null, null, cancellation);
        Build(dataKey.Series == "clock", () => [demand], new(item, input));
    }

    private Preparation Build(bool clock, Func<BuildDemand[]> demands, CacheReplacement? replacement = null)
    {
        Report("prepare", 0);
        var rejected = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            long observation = catalog.BeginObservation();
            using var source = OpenInput(demands(), rejected);
            if (BuildFrom(source, observation, clock, demands, rejected, replacement) is { } records)
                return new(bytes, rejected, records);
        }
    }

    private long? BuildFrom(FileStream source, long observation, bool clock, Func<BuildDemand[]> demands,
        HashSet<string> rejected, CacheReplacement? replacement)
    {
        // The clock is common to every reader. Stage a compatible derivative
        // in the same pass, but give clock blocks priority over speculative data.
        var derivative = clock ? demands().Select(d => d.Series).OfType<FileKey>()
            .FirstOrDefault(k => catalog.Find(k) == null) : null;
        if (derivative != null) dataKey = derivative;
        var reserve = catalog.Allocator(catalog.Cache.Options, cancellation, evict: replacement == null);
        long speculative = 0;
        HistoryWriter? stagedSeries = null;

        bool Required(int count)
        {
            if (reserve(count)) return true;
            if (speculative > 0)
            {
                stagedSeries!.Discard();
                Refund();
                if (reserve(count)) return true;
            }
            throw HistoryCatalog.InsufficientSpace();
        }

        void Refund()
        {
            reserve(-speculative);
            speculative = 0;
        }

        bool Optional(int count)
        {
            if (demands().Any(d => d.Series == dataKey) && reserve(count))
            {
                speculative += count;
                return true;
            }
            Refund();
            return false;
        }

        using var events = clock ? catalog.Stage(clockKey, Required) : null;
        using var series = !clock || derivative != null
            ? catalog.Stage(dataKey, clock ? Optional : Required) : null;
        stagedSeries = series;
        RecordingFacts facts;
        long records;
        FileSnapshot opened;
        try
        {
            opened = ReadSnapshot(source);
            (facts, records) = Decode(source, events, series);
        }
        catch (Exception ex) when (ex is InvalidDataException or DbnException or ZstdException or EndOfStreamException
            or OriginalReadException)
        {
            // Even a malformed replacement can have the old length and timestamp and
            // stop decoding before the final digest comparison.
            catalog.RequireReverification(path, observation, verified.Revision);
            // Discard the whole attempt before opening a different verified
            // copy. Never splice streams or retry a disk/publication failure.
            rejected.Add(path);
            if (demands().SelectMany(d => d.Inputs).Any(input =>
                input.Verification?.Revision == clockKey.Revision && !rejected.Contains(input.Header.Path)))
                return null;
            throw;
        }
        // Only a derivative staged alongside a clock is optional. Its last
        // consumer can leave while another reader still needs the clock.
        bool Needed(HistoryWriter writer) => !clock || writer != series ||
            demands().Any(d => d.Series == dataKey && d.Needed!(facts));

        var files = new List<(HistoryWriter Writer, byte[] Digest)>();
        foreach (var writer in new[] { events, series }.OfType<HistoryWriter>())
        {
            if (writer.Discarded || !Needed(writer)) continue;
            var checksum = writer.Finish();
            if (writer.Discarded) continue;
            try
            {
                using var staged = new IndexedHistoryFile(writer.TemporaryPath, writer.Key, checksum);
                if (staged.Validate(cancellation, n => Report($"validate-{writer.Key.Series}", n), () => Needed(writer)))
                    files.Add((writer, checksum));
            }
            catch (IOException) when (!Needed(writer))
            {
                // A failed validation can only be omitted with the entire file.
            }
        }

        void DropUnusedSeries()
        {
            if (!clock || series == null || series.Discarded) return;
            if (files.Exists(f => f.Writer == series) && Needed(series)) return;
            files.RemoveAll(f => f.Writer == series);
            series.Discard();
            Refund();
        }

        // Even a build using an ordinary metadata hit can observe an in-place
        // rewrite. The digest still identifies the bytes this reader decoded.
        bool unchanged;
        try { unchanged = FileSnapshot.Read(path) == opened; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unchanged = false; }
        if (!unchanged) catalog.RequireReverification(path, observation, verified.Revision);
        DropUnusedSeries();
        if (!reserve(0)) throw HistoryCatalog.InsufficientSpace();
        foreach (var (writer, _) in files) writer.Seal();
        Report("publish", records);
        DropUnusedSeries();
        catalog.Publish(root, path, files, facts, Needed, cancellation, replacement);
        return records;
    }

    private static FileSnapshot ReadSnapshot(FileStream source)
    {
        try { return FileSnapshot.Read(source.SafeFileHandle); }
        catch (IOException ex) { throw new OriginalReadException(ex); }
    }

    private (RecordingFacts Facts, long Records) Decode(FileStream source, HistoryWriter? events, HistoryWriter? series)
    {
        using var digest = SHA256.Create();
        using var observed = new ObservedStream(source, n => Observe("decode", n));
        using var hashed = new CryptoStream(observed, digest, CryptoStreamMode.Read);
        using var reader = new DatabentoMboReader(hashed, request.Symbol, cancellation: cancellation,
            instrumentId: dataKey.Instrument);
        var firstPrint = new Dictionary<ulong, long>();
        var firstPrint15 = new Dictionary<ulong, long>();
        var firstCorrection15 = new Dictionary<ulong, long>();
        HistoryClock final = default;
        void ObserveClock(HistoryClock clock)
        {
            final = clock;
            events?.Clock(clock);
        }
        bool minutes = series != null && dataKey.Series == "m1";
        var (coverage, boundary) = HistoryProjection.Build(reader, events != null || minutes ? ObserveClock : null,
            series != null && dataKey.Series == "trades" ? series.Trade : null,
            minutes ? series!.Minute : null, cancellation,
            events != null || minutes ? firstPrint : null, events != null ? firstPrint15 : null, events != null ? firstCorrection15 : null);
        if (hashed.ReadByte() != -1 || Convert.ToHexString(digest.Hash!) != clockKey.Revision ||
            ReadSnapshot(source).Stamp != verified.Stamp)
            throw new InvalidDataException($"Original changed during preparation of {path}. Expected {verified.Revision}.");
        return (new(coverage, firstPrint, boundary, reader.FirstFileIndexNanoseconds, reader.LastFileIndexNanoseconds,
            reader.AllRecordsIndexed, reader.FirstSelectedEventNanoseconds, reader.LastSelectedEventNanoseconds, firstPrint15, firstCorrection15, final),
            reader.RecordsRead);
    }

    private void Observe(string stage, int count)
    {
        cancellation.ThrowIfCancellationRequested();
        long before = bytes;
        bytes += count;
        const int stride = 8 * 1024 * 1024;
        if (before == 0 || bytes / stride != before / stride)
            Report(stage, bytes);
    }

    public void Warn(string message)
    {
        warning = warning == null ? message : $"{warning} {message}";
        Report("warning", 0, message);
    }

    private void Report(string stage, long count, string? message = null)
    {
        progress?.Invoke(new(stage, path, count, message));
        cancellation.ThrowIfCancellationRequested();
    }
}

internal sealed class OriginalReadException(IOException inner) : IOException(inner.Message, inner);

internal sealed class ObservedStream(Stream input, Action<int> received, IncrementalHash? digest = null) : Stream
{
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        int count;
        try { count = input.Read(buffer); }
        catch (IOException ex) { throw new OriginalReadException(ex); }
        digest?.AppendData(buffer[..count]);
        received(count);
        return count;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
