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

    /// <summary>Capture a browse selection, an exact completed event and its visible volume.
    /// Segment ordinal -1 selects the last segment. All selected inputs are freshly verified.</summary>
    public async Task<ResearchReference> CaptureResearchAsync(HistoryRequest selection, int segmentOrdinal,
        long record, string description, CancellationToken cancellation = default, int? declaredContractYear = null)
    {
        if (selection.AsOf != null || selection.AsOfRecord != null)
            throw new ArgumentException("Research capture requires a browse selection and a separate exact event.");
        HistorySource? source = null;
        await foreach (var batch in StreamBarsAsync(selection with { CheckIntegrity = true }, TimeSpan.FromMinutes(1),
            cancellation: cancellation)) source = batch.Source;
        var dataset = BuildDataset(source!, selection, null, declaredContractYear, cancellation);
        if (segmentOrdinal == -1) segmentOrdinal = dataset.Segments.Count - 1;
        if (segmentOrdinal < 0 || segmentOrdinal >= dataset.Segments.Count || record <= 0)
            throw new InvalidDataException("Invalid research event position.");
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
        HistorySource? source = null;
        await foreach (var batch in all.StreamBarsAsync(selection, TimeSpan.FromMinutes(1), cancellation: cancellation))
            source = batch.Source;
        var rebuilt = all.BuildDataset(source!, selection, dataset.Definitions, dataset.DeclaredContractYear, cancellation);
        if (rebuilt.ComputeId() != reference.Event.DatasetId)
            throw new InvalidDataException("Verified recordings do not reproduce the saved dataset manifest.");
        var (reader, request) = Bind(dataset, recordings, reference.Event.SegmentOrdinal, reference.Event.Position.Record);
        var (actual, count, volume) = await Observe(reader, request, cancellation);
        if (actual.AsOf != reference.Event.Position)
            throw new InvalidDataException("Saved position is not the exact completed event in the verified recording.");
        if (count != reference.Observation.VisibleTradeCount || volume != reference.Observation.VisibleTradeVolume)
            throw new InvalidDataException("Saved observation does not match the verified event.");
        return new(reference, reader, request with { AsOf = actual.Cursor });
    }

    private (LocalMarketData, HistoryRequest) Bind(ResearchDataset dataset, Recording[] recordings, int ordinal, long record)
    {
        var prefix = recordings.Take(ordinal + 1).ToArray();
        var reader = new LocalMarketData(root, progress) { pinnedRecordings = prefix };
        var cursor = new HistoryCursor(new(prefix[^1].Header.Path, prefix[^1].Verification!.Revision), record);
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

    private ResearchDataset BuildDataset(HistorySource source, HistoryRequest selection,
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
        var segments = source.Segments.Select((s, i) =>
        {
            var facts = catalog.Find(new(s.Origin.Revision, source.Symbol, source.InstrumentId, "clock"))!.Facts!;
            var window = FuturesContract.RecordingWindow(s.DeclaredStart, s.DeclaredEnd,
                facts.FirstIndex, facts.LastIndex, facts.AllIndexed);
            var resolved = resolver.Resolve(window, facts.FirstActivity, facts.LastActivity, cancellation);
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
        return result;
    }

    private static ResearchDefinition ToPortable(FuturesContract.Definition d) => new(Format(d.Received), d.Month,
        Format(d.Activation), Format(d.End), d.InvalidLifetime, d.Deleted, d.Tick, d.IncompleteFile);
    private static string? Format(Instant? instant) => instant.HasValue ? InstantPattern.ExtendedIso.Format(instant.Value) : null;
    private static Instant? Parse(string? instant) => instant == null ? null : InstantPattern.ExtendedIso.Parse(instant).Value;
    private static FuturesContract.Definition FromPortable(ResearchDefinition d) => new(Parse(d.Received), d.Month,
        Parse(d.Activation), Parse(d.End), d.InvalidLifetime, d.Deleted, d.Tick) { IncompleteFile = d.IncompleteFile };

    private async Task<Recording[]> VerifyInputs(ResearchDataset dataset, IEnumerable<string> locations,
        CancellationToken cancellation)
    {
        var wanted = dataset.Segments.Select(s => s.Revision).ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<string, Recording>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (string path in locations.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                var stamp = SourceStamp.Read(path);
                using var input = File.OpenRead(path);
                string revision = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellation));
                if (!wanted.Contains(revision) || found.ContainsKey(revision)) continue;
                input.Position = 0;
                var header = ReadHeader(path, input);
                if (SourceStamp.Read(path) != stamp) throw new IOException($"Input changed during verification: {path}");
                if (header.UniqueInstrument(dataset.Symbol) != dataset.InstrumentId)
                    throw new InvalidDataException($"Required revision {revision} does not map the saved instrument.");
                found.Add(revision, new(header, new(stamp, revision, DateTimeOffset.UtcNow), stamp));
                progress?.Invoke(new("research-verified", path, stamp.Length));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { problems.Add($"{path}: {ex.Message}"); }
        }
        var missing = dataset.Segments.Where(s => !found.ContainsKey(s.Revision)).ToArray();
        if (missing.Length != 0)
            throw new InvalidDataException($"Required recording unavailable or changed: {string.Join(", ", missing.Select(s => $"segment {s.Ordinal} SHA-256 {s.Revision}"))}. {string.Join(" ", problems)}");
        var result = dataset.Segments.Select(s => found[s.Revision]).ToArray();
        using var catalog = new HistoryCatalog(root);
        foreach (var recording in result) catalog.Register(recording.Header, recording.Verification);
        return result;
    }
}
