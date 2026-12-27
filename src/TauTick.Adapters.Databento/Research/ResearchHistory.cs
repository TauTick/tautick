using System.Security.Cryptography;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

/// <summary>A verified reference bound to fresh local origins. Reads retain the saved interval and event.</summary>
public sealed class ResearchHistory
{
    private readonly LocalMarketData reader;
    private readonly HistoryRequest request;
    internal ResearchHistory(ResearchReference reference, LocalMarketData reader, HistoryRequest request)
    { Reference = reference; this.reader = reader; this.request = request; }
    public ResearchReference Reference { get; }
    public HistoryCursor LocalCursor => request.AsOf!;
    public Task<HistoryBatch<PublishedTrade>> GetTradesAsync(CancellationToken cancellation = default) =>
        reader.GetTradesAsync(request, cancellation);
    public Task<HistoryBatch<TimeBarInterval>> GetBarsAsync(TimeSpan interval, CancellationToken cancellation = default) =>
        reader.GetBarsAsync(request, interval, cancellation);
    public IAsyncEnumerable<HistoryBatch<PublishedTrade>> StreamTradesAsync(int batchSize = 1024,
        CancellationToken cancellation = default) => reader.StreamTradesAsync(request, batchSize, cancellation);
    public IAsyncEnumerable<HistoryBatch<TimeBarInterval>> StreamBarsAsync(TimeSpan interval, int batchSize = 1024,
        CancellationToken cancellation = default) => reader.StreamBarsAsync(request, interval, batchSize, cancellation);
}

public sealed partial class LocalMarketData
{
    private Recording[]? pinnedRecordings;

    /// <summary>Capture an unambiguous selection or a full history cursor and an exact visible event.
    /// Segment ordinal -1 selects the last segment. All selected inputs are freshly verified.</summary>
    public async Task<ResearchReference> CaptureResearchAsync(HistoryRequest selection, int segmentOrdinal,
        long record, string description, CancellationToken cancellation = default, int? declaredContractYear = null,
        ResearchDataset? previous = null)
    {
        if (selection.AsOfRecord != null || selection.AsOf is { } cursor &&
            (cursor.Selection == null || string.IsNullOrWhiteSpace(cursor.SelectionRevision) || cursor.FirstDay == null))
            throw new ArgumentException("Research capture requires an unambiguous selection or a complete history cursor with ordered origins.");
        var (source, dataset) = await ReadDataset(selection with { CheckIntegrity = true }, previous, declaredContractYear, cancellation);
        if (segmentOrdinal == -1) segmentOrdinal = dataset.Segments.Count - 1;
        if (segmentOrdinal < 0 || segmentOrdinal >= dataset.Segments.Count || record <= 0)
            throw new InvalidDataException("Invalid research event position.");
        if (selection.AsOf != null && segmentOrdinal == dataset.Segments.Count - 1 && record > source.Cursor.Record)
            throw new InvalidDataException("The selected research event is beyond the inspected history cursor.");
        var recordings = await VerifyInputs(dataset, source!.Segments.Select(s => s.Origin.Path), cancellation);
        var (reader, request) = Bind(dataset, recordings, segmentOrdinal, record);
        var (actual, count, volume) = await Observe(reader, request, cancellation);
        if (actual.AsOf is not { } position || position.Record != record)
            throw new InvalidDataException($"Record {record} is not a completed event for {dataset.Symbol}.");
        var reference = new ResearchReference(1, dataset, new(dataset.ComputeId(), segmentOrdinal, position),
            new(description, count, volume));
        reference.Validate();
        return reference;
    }

    /// <summary>Resolve only by compressed SHA-256 from caller-supplied files. Every required revision,
    /// including inputs after the saved event, must be present. No filename or symbol substitution.</summary>
    public async Task<ResearchHistory> ReopenResearchAsync(ResearchReference reference, IEnumerable<string> locations,
        CancellationToken cancellation = default)
    {
        // Own a snapshot so callers cannot mutate collection-backed manifests during verification.
        reference = ResearchReferenceStore.Copy(reference);
        var dataset = reference.Dataset;
        var recordings = await VerifyInputs(dataset, locations, cancellation);
        var all = new LocalMarketData(root, progress) { pinnedRecordings = recordings };
        var selection = new HistoryRequest(dataset.Symbol, dataset.StartUtc, dataset.EndUtc);
        var (_, rebuilt) = await all.ReadDataset(selection, dataset, dataset.DeclaredContractYear, cancellation);
        if (rebuilt.ComputeId() != reference.Event.DatasetId)
            throw new InvalidDataException("Verified recordings do not reproduce the saved dataset manifest.");
        RetainAvailableCopies(recordings);
        var (prepared, inspection) = Bind(dataset, recordings, reference.Event.SegmentOrdinal, reference.Event.Position.Record);
        var (actual, count, volume) = await Observe(prepared, inspection, cancellation);
        if (actual.AsOf != reference.Event.Position)
            throw new InvalidDataException("Saved position is not the exact completed event in the verified recording.");
        if (count != reference.Observation.VisibleTradeCount || volume != reference.Observation.VisibleTradeVolume)
            throw new InvalidDataException("Saved observation does not match the verified event.");
        // Preparation may have read an open file that has since been replaced,
        // or served every row from cache. Neither proves what a path now names.
        // Reopen the candidates and hash the live bytes before exporting paths.
        var candidates = recordings.SelectMany(r => r.VerifiedCopies ?? [r]).Select(r => r.Header.Path);
        var bound = await VerifyInputs(dataset, candidates, cancellation, bindPaths: true);
        var (reader, request) = Bind(dataset, bound, reference.Event.SegmentOrdinal, reference.Event.Position.Record);
        return new(reference, reader, request);
    }

    // Drop copies rejected during clock or minute preparation before
    // offering inputs for trade preparation. This is only a provisional choice.
    private void RetainAvailableCopies(Recording[] recordings)
    {
        if (recordings.All(r => r.VerifiedCopies == null)) return;
        using var catalog = new HistoryCatalog(root);
        for (int i = 0; i < recordings.Length; i++)
        {
            if (recordings[i].VerifiedCopies is not { } copies) continue;
            var available = copies.Where(copy => catalog.CurrentVerification(copy) != null).ToArray();
            if (available.Length == 0)
                throw new InvalidDataException($"Required recording unavailable or changed: segment {i} SHA-256 {recordings[i].Verification!.Revision}");
            recordings[i] = available[0] with { VerifiedCopies = available };
        }
    }

    private (LocalMarketData, HistoryRequest) Bind(ResearchDataset dataset, Recording[] recordings, int ordinal, long record)
    {
        var prefix = recordings.Take(ordinal + 1).ToArray();
        var reader = new LocalMarketData(root, progress) { pinnedRecordings = prefix };
        var cursor = BindCursor(dataset.Symbol, dataset.InstrumentId, prefix[0].Header.DeclaredStart,
            prefix.Select(r => new HistoryOrigin(r.Header.Path, r.Verification!.Revision)).ToArray(), record);
        return (reader, new(dataset.Symbol, dataset.StartUtc, dataset.EndUtc, AsOf: cursor));
    }

    private static async Task<(HistorySource Source, long Count, long Volume)> Observe(LocalMarketData reader,
        HistoryRequest request, CancellationToken cancellation)
    {
        HistorySource? source = null;
        long count = 0, volume = 0;
        await foreach (var batch in reader.StreamTradesAsync(request, cancellation: cancellation))
        {
            source = batch.Source;
            count = checked(count + batch.Rows.Count);
            foreach (var trade in batch.Rows) volume = checked(volume + trade.Print.Quantity);
        }
        return (source!, count, volume);
    }

    // Catalog facts must remain protected after the final batch until the
    // portable manifest has copied the recording evidence.
    private async Task<(HistorySource, ResearchDataset)> ReadDataset(HistoryRequest selection,
        ResearchDataset? previous, int? year, CancellationToken cancellation)
    {
        using var lease = new HistoryLease();
        // A manifest must never rerank an inspected execution selection using
        // minute preparation costs. Resolve ambiguity before preparing any data.
        using var plan = new HistoryPlan(root) { RequireUnique = true, ResolveFromManifest = previous != null };
        HistorySource? source = null;
        var width = TimeSpan.FromMinutes(1);
        await foreach (var batch in Stream(selection, width, 1024,
            (loads, coverage, from, to) => Bars(loads, coverage, from, to, width), cancellation, lease, reservation: plan))
            source = batch.Source;
        if (previous != null)
        {
            // A verified recording can move without its sibling definitions.
            // Bind that evidence to the same ordered revisions before reusing it.
            previous.Validate();
            if (source!.Symbol != previous.Symbol || source.InstrumentId != previous.InstrumentId ||
                !source.Segments.Select(s => s.Origin.Revision).SequenceEqual(previous.Segments.Select(s => s.Revision)))
                throw new InvalidDataException("Definition evidence belongs to a different recording selection.");
            year ??= previous.DeclaredContractYear;
        }
        return BuildDataset(source!, selection, previous?.Definitions, year, cancellation);
    }

    private (HistorySource, ResearchDataset) BuildDataset(HistorySource source, HistoryRequest selection,
        IReadOnlyList<ResearchDefinition>? savedEvidence, int? declaredContractYear, CancellationToken cancellation)
    {
        using var catalog = new HistoryCatalog(root);
        var contract = new RecordedContract(source.Symbol, source.InstrumentId);
        var evidence = savedEvidence ?? source.Segments.Select(s => Path.GetDirectoryName(s.Origin.Path)!).Distinct()
            .SelectMany(folder => catalog.Definitions(folder, contract, false, true, _ => { }, cancellation))
            .Select(ToPortable).Distinct().OrderBy(d => JsonSerializer.Serialize(d), StringComparer.Ordinal).ToArray();
        var resolver = new FuturesContract.HistoryDefinitions(contract, evidence.Select(FromPortable), declaredContractYear);
        var (from, to) = HistoryProjection.Range(selection, null);
        IReadOnlyList<TradeCoverageRange> Clip(IEnumerable<TradeCoverageRange> ranges) => HistoryProjection.MergeCoverage(
            ranges.Where(r => r.StartNanoseconds < to && r.EndNanoseconds > from)
                .Select(r => new TradeCoverageRange(Math.Max(from, r.StartNanoseconds), Math.Min(to, r.EndNanoseconds))));
        var identities = new List<(InstrumentIdentity Instrument, decimal? ApplicableTick)>();
        var segments = source.Segments.Select((s, i) =>
        {
            var facts = catalog.Find(new(s.Origin.Revision, source.Symbol, source.InstrumentId, "clock"))?.Facts
                ?? throw new InvalidDataException($"Missing or damaged clock evidence for {s.Origin.Path}.");
            var window = FuturesContract.RecordingWindow(s.DeclaredStart, s.DeclaredEnd,
                facts.FirstIndex, facts.LastIndex, facts.AllIndexed);
            var resolved = resolver.Resolve(window, facts.FirstActivity, facts.LastActivity, cancellation);
            identities.Add(resolved);
            if (resolved.Instrument.Kind != InstrumentKind.DatedContract)
                throw new InvalidDataException($"A portable reference requires a verified contract year for {source.Symbol}. Supply instrument definitions.");
            return new ResearchSegment(i, s.Origin.Revision, s.DeclaredStart, s.DeclaredEnd,
                resolved.Instrument, Clip(facts.Coverage));
        }).ToArray();
        var coverage = Clip(segments.SelectMany(s => s.Coverage));
        var gaps = new List<TradeCoverageRange>();
        ulong end = from;
        foreach (var range in coverage)
        {
            if (end < range.StartNanoseconds) gaps.Add(new(end, range.StartNanoseconds));
            end = range.EndNanoseconds;
        }
        if (end < to) gaps.Add(new(end, to));
        var result = new ResearchDataset(1, "Databento", "GLBX.MDP3", "mbo/dbn", ResearchDataset.Clocks, 2, 1,
            source.Symbol, source.InstrumentId, declaredContractYear, selection.StartUtc.ToUniversalTime(), selection.EndUtc.ToUniversalTime(),
            evidence, segments, coverage, gaps.AsReadOnly());
        result.Validate();
        var (instrument, tick) = SelectionContract(selection, identities);
        return (source with { Contract = instrument, TickConstraint = tick }, result);
    }

    private static ResearchDefinition ToPortable(FuturesContract.Definition d) => new(Format(d.Received), d.Month,
        Format(d.Activation), Format(d.End), d.InvalidLifetime, d.Deleted, d.Tick, d.IncompleteFile);
    private static string? Format(Instant? instant) => instant.HasValue ? InstantPattern.ExtendedIso.Format(instant.Value) : null;
    private static Instant? Parse(string? instant) => instant == null ? null : InstantPattern.ExtendedIso.Parse(instant).Value;
    private static FuturesContract.Definition FromPortable(ResearchDefinition d) => new(Parse(d.Received), d.Month,
        Parse(d.Activation), Parse(d.End), d.InvalidLifetime, d.Deleted, d.Tick) { IncompleteFile = d.IncompleteFile };

    private async Task<Recording[]> VerifyInputs(ResearchDataset dataset, IEnumerable<string> locations,
        CancellationToken cancellation, bool bindPaths = false)
    {
        var wanted = dataset.Segments.Select(s => s.Revision).ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<string, List<Recording>>(StringComparer.Ordinal);
        var problems = new List<string>();
        var bindings = new Dictionary<string, FileSnapshot>(StringComparer.Ordinal);
        using var catalog = new HistoryCatalog(root);
        foreach (string path in locations.Select(Path.GetFullPath).Distinct(PathComparer))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                long observation = catalog.BeginObservation();
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var opened = FileSnapshot.Read(input.SafeFileHandle);
                var stamp = opened.Stamp;
                if (bindPaths) progress?.Invoke(new("research-bind", path, 0));
                string revision = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellation));
                // A candidate can contradict a live registration even when it
                // is not part of this reference or a duplicate already matched.
                catalog.RequireReverification(path, observation, observedRevision: revision);
                if (!wanted.Contains(revision)) continue;
                progress?.Invoke(new("research-hashed", path, stamp.Length));
                var header = catalog.ReadHashedHeader(path, input, opened, observation, cancellation);
                if (header.UniqueInstrument(dataset.Symbol) != dataset.InstrumentId)
                    throw new InvalidDataException($"Required revision {revision} does not map the saved instrument.");
                var verified = Verification.FromHash(opened, revision, observation);
                header = catalog.Register(header, verified);
                if (!found.TryGetValue(revision, out var copies)) found.Add(revision, copies = []);
                copies.Add(new(header, verified, opened));
                if (bindPaths) bindings.Add(header.Path, opened);
                else progress?.Invoke(new("research-verified", path, stamp.Length));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or DatabentoDotNet.Dbn.DbnException or ZstdSharp.ZstdException)
            { problems.Add($"{path}: {ex.Message}"); }
        }
        if (bindPaths)
        {
            // A newer catalog observation can supersede an earlier path
            // while we are still hashing the rest of the selection.
            foreach (var copies in found.Values)
            {
                cancellation.ThrowIfCancellationRequested();
                copies.RemoveAll(copy => catalog.CurrentVerification(copy, bindings[copy.Header.Path]) == null);
            }
        }
        var missing = dataset.Segments.Where(s => !found.TryGetValue(s.Revision, out var copies) || copies.Count == 0).ToArray();
        if (missing.Length != 0)
            throw new InvalidDataException($"Required recording unavailable or changed: {string.Join(", ", missing.Select(s => $"segment {s.Ordinal} SHA-256 {s.Revision}"))}. {string.Join(" ", problems)}");
        return dataset.Segments.Select(s =>
        {
            var copies = found[s.Revision];
            return bindPaths || copies.Count == 1 ? copies[0] : copies[0] with { VerifiedCopies = copies.ToArray() };
        }).ToArray();
    }
}
