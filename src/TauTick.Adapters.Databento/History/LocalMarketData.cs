using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using DatabentoDotNet.Dbn;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

/// <summary>Explicit, ordered history loads. Each request owns its connection and file readers.</summary>
public sealed partial class LocalMarketData(string directory, Action<HistoryProgress>? progress = null) : IHistoryReader
{
    private readonly string root = Path.GetFullPath(directory);

    public IReadOnlyList<RecordingHeader> RegisterFolder(string folder, CancellationToken cancellation = default)
    {
        using var catalog = new HistoryCatalog(root);
        var results = new List<RecordingHeader>();
        foreach (var path in Directory.EnumerateFiles(Path.GetFullPath(folder), "*.dbn.zst"))
        {
            cancellation.ThrowIfCancellationRequested();
            if (FuturesContract.IsDefinition(path))
                continue;
            using var file = File.OpenRead(path);
            var header = ReadHeader(path, file);
            catalog.Register(header);
            results.Add(header);
            progress?.Invoke(new("register", path, file.Position));
        }
        return results.AsReadOnly();
    }

    internal static RecordingHeader ReadHeader(string path, Stream input)
    {
        var (contracts, start, end) = DatabentoMboReader.ReadHeader(input);
        return new(path, contracts, start, end);
    }

    public Task<HistoryBatch<PublishedTrade>> GetTradesAsync(HistoryRequest request, CancellationToken cancellation = default)
        => Collect(StreamTradesAsync(request, cancellation: cancellation));

    public Task<HistoryBatch<TimeBarInterval>> GetBarsAsync(HistoryRequest request, TimeSpan interval,
        CancellationToken cancellation = default) => Collect(StreamBarsAsync(request, interval, cancellation: cancellation));

    public IAsyncEnumerable<HistoryBatch<PublishedTrade>> StreamTradesAsync(HistoryRequest request,
        int batchSize = 1024, CancellationToken cancellation = default) =>
        Stream(request, null, batchSize, Trades, cancellation);

    public IAsyncEnumerable<HistoryBatch<TimeBarInterval>> StreamBarsAsync(HistoryRequest request,
        TimeSpan interval, int batchSize = 1024, CancellationToken cancellation = default) =>
        Stream(request, interval, batchSize, (loads, coverage, from, to) => Bars(loads, coverage, from, to, interval),
            cancellation);

    private static IEnumerable<PublishedTrade> Trades(HistoryLoad[] loads, IReadOnlyList<TradeCoverageRange> coverage,
        ulong from, ulong to)
    {
        foreach (var load in loads)
        {
            foreach (var trade in load.Trades(from, to))
                yield return loads.Length == 1 ? trade : trade with { Origin = load.Origin };
        }
    }

    private static IEnumerable<TimeBarInterval> Bars(HistoryLoad[] loads, IReadOnlyList<TradeCoverageRange> coverage,
        ulong from, ulong to, TimeSpan interval)
    {
        while (from < to)
        {
            ulong end = Math.Min(to, from - from % HistoryProjection.Day + HistoryProjection.Day);
            var segments = loads.Select(load => new CandleSegment(loads.Length == 1 ? null : load.Origin,
                load.Clock, load.Facts.Boundary, load.CandleVersions(from, end))).ToArray();
            foreach (var bar in HistoryProjection.Bars(segments, coverage, from, end, interval))
                yield return bar;
            from = end;
        }
    }

    private async IAsyncEnumerable<HistoryBatch<T>> Stream<T>(HistoryRequest request, TimeSpan? interval, int size,
        Func<HistoryLoad[], IReadOnlyList<TradeCoverageRange>, ulong, ulong, IEnumerable<T>> project,
        [EnumeratorCancellation] CancellationToken cancellation)
    {
        if (size is < 1 or > 65_536)
            throw new ArgumentOutOfRangeException(nameof(size));
        var (from, to) = HistoryProjection.Range(request, interval);
        using var catalog = new HistoryCatalog(root);
        // A candidate excluded by its saved mapping has no contributing segment.
        // Keep its warning on the request, separate from the selected files.
        var selectionWarnings = new List<string>();
        void Unavailable(string path)
        {
            string message = $"Candidate recording unavailable. Using the registered mapping for {path}.";
            selectionWarnings.Add(message);
            progress?.Invoke(new("warning", path, 0, message));
        }

        var (loads, captured) = await Task.Run(() =>
        {
            var recordings = pinnedRecordings ?? catalog.Select(request, from, to, Unavailable, cancellation);
            var result = new HistoryLoad[recordings.Length];
            long? limit = request.AsOf?.Record ?? request.AsOfRecord;
            string? expected = request.AsOf?.SelectionRevision;
            string series = interval == null || interval == RecordedDay.Width ? "trades" : "m1";
            for (int i = 0; i < result.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                result[i] = new HistoryLoad(root, request, catalog, progress, cancellation);
                result[i].Select(recordings[i], series, i == result.Length - 1);
                if (pinnedRecordings != null && result[i].Origin.Revision != recordings[i].Verification!.Revision)
                    throw new InvalidDataException($"Required revision {recordings[i].Verification!.Revision} changed: {recordings[i].Header.Path}");
            }

            // Validate the verified mappings and selection before preparing any missing
            // series. Even an earlier input can change independently of the cursor file.
            if (result.Any(l => l.Instrument != result[0].Instrument))
                throw new InvalidDataException($"Incompatible mappings for {request.Symbol}: {string.Join(", ", result.Select(l => l.Origin.Path))}.");
            string revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { request.Symbol, result[0].Instrument, Origins = result.Select(l => l.Origin) })));
            if (expected != null && expected != revision)
                throw new InvalidDataException("Cursor selection changed. Reload history to capture the current recording revisions.");
            for (int i = 0; i < result.Length; i++)
                result[i].Initialize(from, to, i == result.Length - 1 ? limit : null);
            if (result.Length > 1 && pinnedRecordings == null)
                ValidateContract(catalog, request, result, cancellation);
            var firstDay = DateOnly.FromDateTime(DateTime.UnixEpoch.AddDays(result[0].Header.DeclaredStart / HistoryProjection.Day));
            bool explicitSource = request.SourcePath != null || request.AsOf?.ExplicitSource == true;
            return (result, new HistoryCursor(result[^1].Origin, result[^1].Clock.Position.Record, firstDay, revision,
                explicitSource));
        }, cancellation).ConfigureAwait(false);

        var coverage = HistoryProjection.MergeCoverage(loads.SelectMany(l => l.Coverage));
        HistorySource Source()
        {
            var segments = loads.Select(l => l.Segment).ToArray();
            var cursor = segments[^1];
            var warnings = selectionWarnings.Concat(segments.Select(s => s.Warning).OfType<string>()).ToArray();
            return new(cursor.Origin.Path, request.Symbol, loads[^1].Instrument, cursor.Origin.Revision,
                cursor.VerifiedUtc, cursor.AsOf, coverage, segments.All(s => s.CacheHit),
                catalog.HeaderBytesRead + segments.Sum(s => s.OriginalBytesRead),
                warnings.Length == 0 ? null : string.Join(" ", warnings))
                { Segments = Array.AsReadOnly(segments), Cursor = captured };
        }

        HistorySource? last = null;
        using var iterator = project(loads, coverage, from, to).Chunk(size).GetEnumerator();
        while (await Task.Run(iterator.MoveNext, cancellation).ConfigureAwait(false))
        {
            cancellation.ThrowIfCancellationRequested();
            last = Source();
            yield return new(last, Array.AsReadOnly(iterator.Current));
        }
        // A trailing overlapping block can have no matching rows, even after repair.
        var final = Source();
        if (last == null || !last.Segments.SequenceEqual(final.Segments))
            yield return new(final, Array.Empty<T>());
    }

    private static void ValidateContract(HistoryCatalog catalog, HistoryRequest request, HistoryLoad[] loads,
        CancellationToken cancellation)
    {
        string symbol = request.Symbol;
        string[] paths = loads.Select(l => l.Origin.Path).ToArray();
        foreach (var load in loads)
            if (!load.HasEvents)
                throw new InvalidDataException($"No completed events for {symbol} in {load.Origin.Path}.");
        try
        {
            var contract = new RecordedContract(symbol, loads[0].Instrument);
            var evidence = loads.GroupBy(l => Path.GetDirectoryName(l.Origin.Path)!).SelectMany(group =>
                catalog.Definitions(group.Key, contract, group.Any(l => l.Offline), request.CheckIntegrity,
                    group.First().Warn, cancellation));
            var definitions = new FuturesContract.HistoryDefinitions(contract, evidence);
            var identities = loads.Select(load =>
            {
                var facts = load.Facts;
                var window = FuturesContract.RecordingWindow(load.Header.DeclaredStart, load.Header.DeclaredEnd,
                    facts.FirstIndex, facts.LastIndex, facts.AllIndexed);
                return definitions.Resolve(window, facts.FirstActivity, facts.LastActivity, cancellation);
            }).ToArray();

            // Coverage can start before the first event, and a late print can
            // predate the header. Both count when ruling out a possible expiry.
            ulong earliest = loads.Min(l => Math.Min(l.Header.DeclaredStart, l.Facts.FirstActivity ?? l.Header.DeclaredStart));
            ulong latest = loads.Max(l => l.Facts.LastActivity ?? l.Header.DeclaredStart);
            if (identities.Select(d => d.Instrument.ContractMonth).Distinct().Count() > 1
                || identities[0].Instrument.ContractMonth == null && FuturesContract.CrossesPossibleMaturity(symbol,
                    DbnTime.ToInstant(earliest), DbnTime.ToInstant(latest)))
                throw new InvalidDataException($"Cannot verify one maturity for {symbol}.");
            if (identities.Where(d => d.ApplicableTick.HasValue).Select(d => d.ApplicableTick).Distinct().Count() > 1)
                throw new InvalidDataException($"Conflicting tick sizes for {symbol}.");
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"{ex.Message} Recordings: {string.Join(", ", paths)}", ex);
        }
    }

    private static async Task<HistoryBatch<T>> Collect<T>(IAsyncEnumerable<HistoryBatch<T>> stream)
    {
        var rows = new List<T>();
        HistorySource? source = null;
        await foreach (var batch in stream.ConfigureAwait(false))
        {
            source = batch.Source;
            rows.AddRange(batch.Rows);
        }
        return new(source!, rows.AsReadOnly());
    }
}
