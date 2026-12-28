using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using DatabentoDotNet.Dbn;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

/// <summary>Explicit, ordered history loads. Each request owns its connection and file readers.</summary>
public sealed partial class LocalMarketData : IHistoryReader
{
    private readonly string root;
    private readonly HistoryCache cache;
    private readonly Action<HistoryProgress>? progress;
    private readonly string? folderDatabase;

    internal static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    internal static string PathKey(string path) => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;

    public LocalMarketData(string directory, Action<HistoryProgress>? progress = null, HistoryCacheOptions? options = null,
        string? folderDatabase = null)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        cache = HistoryCache.For(root);
        this.progress = progress;
        this.folderDatabase = folderDatabase == null ? null : Path.GetFullPath(folderDatabase);
        if (options != null) ConfigureCache(options);
    }

    private static string Series(TimeSpan? interval) => interval == null || interval == RecordedDay.Width ? "trades" : "m1";

    private static HistoryCursor BindCursor(string symbol, uint instrument, ulong firstStart,
        HistoryOrigin[] origins, long record, bool explicitSource = false)
    {
        var firstDay = DateOnly.FromDateTime(DateTime.UnixEpoch.AddDays(firstStart / HistoryProjection.Day));
        string revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Symbol = symbol, Instrument = instrument, Origins = origins })));
        return new(origins[^1], record, firstDay, revision, explicitSource, new(origins));
    }

    public IReadOnlyList<RecordingHeader> RegisterFolder(string folder, CancellationToken cancellation = default)
    {
        using var catalog = new HistoryCatalog(root);
        var results = new List<RecordingHeader>();
        foreach (var path in Directory.EnumerateFiles(Path.GetFullPath(folder), "*.dbn.zst"))
        {
            cancellation.ThrowIfCancellationRequested();
            if (FuturesContract.IsDefinition(path))
                continue;
            results.Add(Register(catalog, path, cancellation));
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
            var segments = Segments(loads, from, end);
            foreach (var bar in HistoryProjection.Bars(segments, coverage, from, end, interval))
                yield return bar;
            from = end;
        }
    }

    private static CandleSegment[] Segments(HistoryLoad[] loads, ulong from, ulong end, bool finalMinutes = false)
        => loads.Select(load =>
        {
            var versions = load.CandleVersions(from, end);
            if (finalMinutes)
            {
                // All chart widths use the same final publication per exchange
                // minute. Bound the retained data even on older versioned files.
                var latest = new Dictionary<ulong, CandleVersion>();
                foreach (var row in versions) latest[row.Start] = row;
                versions = latest.Values;
            }
            return new CandleSegment(loads.Length == 1 ? null : load.Origin, load.Clock, load.Facts.Boundary, versions);
        }).ToArray();

    // A roll can reserve several selections before the first one prepares
    // missing files. Each selection releases its resources as its stream ends.
    private sealed class HistoryPlan(string root) : IDisposable
    {
        private bool disposed;
        public HistoryCatalog Catalog { get; } = new(root);
        public HistoryLease Active { get; } = new();
        public List<string> Warnings { get; } = [];
        public HashSet<string> Rejected { get; } = new(StringComparer.Ordinal);
        public Recording[] Inputs { get; set; } = [];
        public HistoryLoad[] Loads { get; set; } = [];
        public bool OfflinePin { get; set; }
        public bool RequireOriginals { get; init; }
        public bool RequireUnique { get; init; }
        public bool ResolveFromManifest { get; init; }
        public HistoryWindow? ReservedWindow { get; init; }
        public long ComparisonBytes { get; set; }

        public void Release()
        {
            Inputs = [];
            Loads = [];
            Catalog.ReleaseSelection();
            Active.Dispose();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Release();
            Catalog.Dispose();
        }
    }

    private void Reserve(HistoryPlan plan, HistoryRequest request, TimeSpan? interval, HistoryWindow window,
        CancellationToken cancellation, HistoryLease? pin = null)
    {
        var catalog = plan.Catalog;
        catalog.RecoverBeforeRead(cancellation);
        // A candidate excluded by its saved mapping has no contributing segment.
        // Keep its warning on the request, separate from the selected files.
        void Unavailable(string path)
        {
            string message = $"Candidate recording unavailable. Using the registered mapping for {path}.";
            plan.Warnings.Add(message);
            progress?.Invoke(new("warning", path, 0, message));
        }

        var compared = new Dictionary<string, HistoryLoad>(StringComparer.Ordinal);
        (Recording, bool) Inspect(Recording candidate)
        {
            var load = new HistoryLoad(root, request, catalog, progress, cancellation) { RequireOriginal = plan.RequireOriginals };
            var current = load.Inspect(candidate);
            compared.Add(current.Header.Path, load);
            return (current, !load.Offline);
        }

        string series = Series(interval);
        var offlinePin = pinnedRecordings == null ? catalog.PinnedInputs(request, interval, window.From, window.To) : null;
        var recordings = pinnedRecordings ?? offlinePin ?? catalog.Select(request, series, window, Unavailable,
            Inspect, plan.Rejected, plan.RequireUnique, cancellation);
        // An exact capture starts with the inspected cursor, before a portable
        // manifest exists. The live catalog may already name another revision.
        var inspected = plan.RequireUnique ? request.AsOf?.Selection?.Origins : null;
        var result = new HistoryLoad[recordings.Length];
        long? limit = request.AsOf?.Record ?? request.AsOfRecord;
        for (int i = 0; i < result.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!compared.Remove(recordings[i].Header.Path, out var load))
            {
                string? expected = pinnedRecordings != null ? recordings[i].Verification!.Revision : inspected?[i].Revision;
                load = new HistoryLoad(root, request, catalog, progress, cancellation, expected == null ? null : (i, expected))
                    { RequireOriginal = plan.RequireOriginals };
                load.Inspect(recordings[i], offlinePin != null);
            }
            result[i] = load;
            load.Select(recordings[i].Reason, series, i == result.Length - 1);
            result[i].Protect(pin ?? plan.Active, window, i == result.Length - 1 ? limit : null);
        }

        // Only the chosen inputs own a segment. Charge verification reads
        // of the other candidates once to the request as a whole.
        plan.ComparisonBytes += compared.Values.Sum(l => l.OriginalBytesRead);
        plan.Inputs = recordings;
        plan.Loads = result;
        plan.OfflinePin = offlinePin != null;
    }

    private async IAsyncEnumerable<HistoryBatch<T>> Stream<T>(HistoryRequest request, TimeSpan? interval, int size,
        Func<HistoryLoad[], IReadOnlyList<TradeCoverageRange>, ulong, ulong, IEnumerable<T>> project,
        [EnumeratorCancellation] CancellationToken cancellation, HistoryLease? pin = null, int? contractYear = null,
        List<Recording>? capture = null, HistoryPlan? reservation = null, TradingSession[]? sessions = null)
    {
        if (size is < 1 or > 65_536)
            throw new ArgumentOutOfRangeException(nameof(size));
        var window = reservation?.ReservedWindow ?? new HistoryWindow(request, interval, sessions);
        using var plan = reservation ?? new HistoryPlan(root);
        var catalog = plan.Catalog;
        long selectionBytes = 0;
        var (loads, captured, identity) = await Task.Run(() =>
        {
            while (true)
            {
                if (plan.Loads.Length == 0) Reserve(plan, request, interval, window, cancellation, pin);
                if (TryLoad() is { } selected) return selected;
                plan.Release();
                pin?.Dispose();
            }
        }, cancellation).ConfigureAwait(false);

        (HistoryLoad[] Loads, HistoryCursor Cursor, (InstrumentIdentity? Contract, decimal? TickConstraint) Identity)? TryLoad()
        {
            var result = plan.Loads;
            long? limit = request.AsOf?.Record ?? request.AsOfRecord;
            string? expected = request.AsOf?.SelectionRevision;
            // Validate the verified mappings and selection before preparing any missing
            // series. Even an earlier input can change independently of the cursor file.
            if (result.Any(l => l.Instrument != result[0].Instrument))
                throw new InvalidDataException($"Incompatible mappings for {request.Symbol}: {string.Join(", ", result.Select(l => l.Origin.Path))}.");
            var cursor = BindCursor(request.Symbol, result[0].Instrument, result[0].Header.DeclaredStart,
                result.Select(l => l.Origin).ToArray(), 0, request.SourcePath != null || request.AsOf?.ExplicitSource == true);
            if (request.AsOf?.Selection is { } saved && !saved.Equals(cursor.Selection))
                throw new InvalidDataException($"Cursor selection changed. Required {string.Join(", ", saved.Origins.Except(cursor.Selection!.Origins))}.");
            if (expected != null && expected != cursor.SelectionRevision)
                throw new InvalidDataException("Cursor selection changed. Reload history to capture the current recording revisions.");
            for (int i = 0; i < result.Length; i++)
            {
                // Only automatically ranked days have alternatives. A new
                // position names the final file but can still rank earlier days.
                // Even a legacy selection digest fixes the entire chain.
                bool tryAlternative = plan.Inputs[i].HasAlternative && expected == null;
                if (!result[i].Initialize(pin ?? plan.Active, window, i == result.Length - 1 ? limit : null, tryAlternative))
                {
                    plan.Rejected.Add(result[i].Origin.Path);
                    selectionBytes += result.Sum(load => load.OriginalBytesRead);
                    return null;
                }
            }
            cursor = cursor with { Record = result[^1].Clock.Position.Record };
            // ReadDataset checks the ordered revisions and resolves every segment
            // from the saved evidence. The destination folder may describe other ticks.
            if (plan.ResolveFromManifest) return (result, cursor, default);

            // A research chart needs definition evidence for a single outright,
            // including on a cache hit.
            bool resolveSingle = result.Length == 1 && (request.ResolveContract || request.ExpectedTickSize != null) && !plan.RequireUnique &&
                (!plan.OfflinePin || result[0].Contract == null && !result[0].Offline) &&
                FuturesContract.TryResolve(request.Symbol, null, out _);
            bool validateSelection = contractYear != null || result.Length > 1 && !plan.OfflinePin;
            var selection = pinnedRecordings == null && (validateSelection || resolveSingle)
                ? ValidateContract(catalog, request, result, contractYear, window, cancellation)
                : SelectionContract(request, result.Select(l => (l.Contract, l.ApplicableTick)));
            capture?.AddRange(result.Select(l => l.PinInput));
            return (result, cursor, selection);
        }

        var coverage = HistoryProjection.MergeCoverage(loads.SelectMany(l => l.Coverage));
        HistorySource Source()
        {
            var segments = loads.Select(l => l.Segment).ToArray();
            var cursor = segments[^1];
            var warnings = plan.Warnings.Concat(segments.Select(s => s.Warning).OfType<string>()).ToArray();
            return new(cursor.Origin.Path, request.Symbol, loads[^1].Instrument, cursor.Origin.Revision,
                cursor.VerifiedUtc, cursor.AsOf, coverage, segments.All(s => s.CacheHit),
                selectionBytes + plan.ComparisonBytes + catalog.HeaderBytesRead + segments.Sum(s => s.OriginalBytesRead),
                warnings.Length == 0 ? null : string.Join(" ", warnings))
                {
                    Segments = Array.AsReadOnly(segments), Cursor = captured,
                    Contract = identity.Contract, TickConstraint = identity.TickConstraint,
                    PinName = plan.OfflinePin ? request.PinName : null,
                    IsCursorLimited = request.AsOfRecord != null || request.AsOf != null &&
                        !(request.IncludeTrailingNotices && request.AsOf.Selection != null && loads[^1].Complete)
                };
        }

        HistorySource? last = null;
        using var iterator = project(loads, coverage, window.From, window.To).Chunk(size).GetEnumerator();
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

    // A definition received on day two cannot certify day one. A chart using
    // one grouping across both days must still agree with day two.
    private static (InstrumentIdentity? Contract, decimal? TickConstraint) SelectionContract(HistoryRequest request,
        IEnumerable<(InstrumentIdentity Instrument, decimal? ApplicableTick)> identities)
    {
        InstrumentIdentity? contract = null;
        decimal? tick = null;
        foreach (var (instrument, applicable) in identities)
        {
            if (contract == null || instrument?.TickSize == null) contract = instrument;
            if (applicable == null) continue;
            if (tick != null && tick != applicable)
                throw new InvalidDataException($"Conflicting tick sizes for {request.Symbol}.");
            tick = applicable;
        }
        if (tick != null && request.ExpectedTickSize is { } expected && tick != expected)
            throw new InvalidDataException($"Tick size conflicts with the verified definition for {request.Symbol}. Reload the chart.");
        return (contract, tick);
    }

    private static (InstrumentIdentity? Contract, decimal? TickConstraint) ValidateContract(
        HistoryCatalog catalog, HistoryRequest request, HistoryLoad[] loads,
        int? contractYear, HistoryWindow window, CancellationToken cancellation)
    {
        // A narrowed cursor retains both earlier and later files. Require
        // completed events only for overlapping intervals, but check every
        // origin's contract identity and keep any late publications visible.
        bool hasEvents = loads.Any(l => l.HasEvents);
        foreach (var load in loads)
        {
            if ((loads.Length > 1 || contractYear != null) && !load.HasEvents &&
                (!hasEvents || window.DeclaredOverlap(load.Header) > 0))
                throw new InvalidDataException($"No completed events for {request.Symbol} in {load.Origin.Path}.");
        }
        return ResolveSelection(catalog, request, loads, contractYear, cancellation);
    }

    private static (InstrumentIdentity? Contract, decimal? TickConstraint) ResolveSelection(
        HistoryCatalog catalog, HistoryRequest request, HistoryLoad[] loads, int? contractYear, CancellationToken cancellation,
        bool fromCalendar = false, CalendarResolution? preview = null)
    {
        string symbol = request.Symbol;
        string[] paths = loads.Select(l => l.Origin.Path).ToArray();
        try
        {
            var contract = new RecordedContract(symbol, loads[0].Instrument);
            var evidence = loads.GroupBy(l => Path.GetDirectoryName(l.Origin.Path)!).SelectMany(group =>
                catalog.Definitions(group.Key, contract, group.Any(l => l.Offline), request.CheckIntegrity,
                    group.First().Warn, cancellation)).ToArray();
            if (preview is { } selected)
            {
                var observations = loads.Select(l => new CalendarObservation(l.Header, l.Facts)).ToArray();
                var verified = CalendarObservation.Resolve(contract, observations, evidence, cancellation);
                if (verified.Ambiguous)
                    throw new InvalidDataException($"No single maturity verified for {symbol}. Reopen the selector to confirm the year.");
                if (!selected.Provisional && selected.Month != verified.Month)
                    throw new InvalidDataException($"The verified maturity for {symbol} changed. Reopen the selector.");
                contractYear = verified.Month.Year;
            }
            var definitions = new FuturesContract.HistoryDefinitions(contract, evidence, contractYear);
            var identities = loads.Select(load =>
            {
                var facts = load.Facts;
                var window = FuturesContract.RecordingWindow(load.Header.DeclaredStart, load.Header.DeclaredEnd,
                    facts.FirstIndex, facts.LastIndex, facts.AllIndexed);
                return definitions.Resolve(window, facts.FirstActivity, facts.LastActivity, cancellation,
                    calendarStart: fromCalendar ? load.IdentityStart : null);
            }).ToArray();

            ulong earliest = loads.Min(l => l.IdentityStart);
            ulong latest = loads.Max(l => l.Facts.LastActivity ?? l.Header.DeclaredStart);
            if (identities.Select(d => d.Instrument.ContractMonth).Distinct().Count() > 1
                || identities[0].Instrument.ContractMonth == null && FuturesContract.CrossesPossibleMaturity(symbol,
                    DbnTime.ToInstant(earliest), DbnTime.ToInstant(latest)))
                throw new InvalidDataException($"Cannot verify one maturity for {symbol}.");
            for (int i = 0; i < loads.Length; i++)
                (loads[i].Contract, loads[i].ApplicableTick) = identities[i];
            return SelectionContract(request, identities);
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
