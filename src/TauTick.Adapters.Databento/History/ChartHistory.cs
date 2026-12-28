using DatabentoDotNet.Dbn;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Adapters.Databento;

public sealed record ChartRecording(RecordingHeader Header, string? ExpectedRevision = null, long? ExpectedLength = null)
{
    internal CalendarResolution? Resolution { get; init; }
    internal FileSnapshot? ExpectedSnapshot { get; init; }
}

public sealed record VerifiedChartRecording(HistoryOrigin Origin, long Length);

public sealed record ChartHistory(InstrumentIdentity Instrument, IReadOnlyList<VerifiedChartRecording> Recordings,
    ulong? LastIndex, RecordingTimeline? Timeline, IReadOnlyDictionary<ChartTimeframe, IReadOnlyList<TimeBarInterval>> Views,
    IReadOnlyDictionary<(ChartTimeframe Width, DateTimeOffset Start), Bar?>? PreviousBars);

public sealed partial class LocalMarketData
{
    /// <summary>One verified selection and one lease for all overview widths. Only
    /// explicit online originals are eligible, including when restoring a layout.</summary>
    public ChartHistory ReadChartHistory(RecordedContract contract, IReadOnlyList<ChartRecording> files,
        CancellationToken cancellation, Action<int>? processed = null, bool includeDayLocalPrices = false, int? savedYear = null,
        int? calendarYear = null, Action<IDisposable>? retain = null)
    {
        if (files.Count == 0) throw new ArgumentException("Select daily recordings.", nameof(files));
        var selected = files.OrderBy(f => f.Header.DeclaredStart).ToArray();
        DateTimeOffset Midnight(ChartRecording file) =>
            DateTimeOffset.UnixEpoch.AddDays(file.Header.DeclaredStart / HistoryProjection.Day);
        var request = new HistoryRequest(contract.Symbol, Midnight(selected[0]), Midnight(selected[^1]).AddDays(1),
            SourcePaths: selected.Select(f => f.Header.Path).ToArray());
        var window = new HistoryWindow(request, TimeSpan.FromMinutes(1), null);
        using var plan = new HistoryPlan(root) { RequireOriginals = true };
        Reserve(plan, request, TimeSpan.FromMinutes(1), window, cancellation);
        var loads = plan.Loads;
        if (loads.Length != selected.Length)
            throw new InvalidDataException("Select exactly one recording per UTC day.");

        var errors = new List<string>();
        var ready = new List<HistoryLoad>();
        for (int i = 0; i < loads.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var load = loads[i];
            var file = selected[i];
            var header = file.Header;
            try
            {
                if (file.ExpectedSnapshot is { } snapshot && snapshot != load.OriginalSnapshot ||
                    load.Instrument != contract.Id || !PathComparer.Equals(load.Header.Path, header.Path) ||
                    load.Header.DeclaredStart != header.DeclaredStart || load.Header.DeclaredEnd != header.DeclaredEnd ||
                    !load.Header.Contracts.SequenceEqual(header.Contracts) ||
                    file.ExpectedLength is { } length && length != load.OriginalLength ||
                    file.ExpectedRevision is { } revision && !string.Equals(revision, load.Origin.Revision, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Recording changed. Select the original or explicitly open the new file.");
                load.Initialize(plan.Active, window, null, false);
                if (loads.Length > 1 && !load.HasEvents)
                    throw new InvalidDataException($"No completed events for {contract}.");
                ready.Add(load);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or DbnException or ZstdException)
            {
                errors.Add($"{header.Path}: {ex.Message}");
            }
            processed?.Invoke(i + 1);
        }

        bool outright = FuturesContract.TryResolve(contract.Symbol, null, out var identity);
        if (ready.Count > 0 && (outright || loads.Length > 1))
        {
            // A legacy single-file workspace can supply the verified decade.
            // Recheck conflicting evidence even when its series is already cached.
            int? year = calendarYear ?? (loads.Length == 1 && selected[0].ExpectedRevision is not null ? savedYear : null);
            try
            {
                var preview = selected[0].Resolution;
                if (preview?.Month.Year != calendarYear || !selected.All(f => f.Resolution == preview)) preview = null;
                identity = ResolveSelection(plan.Catalog, request, ready.ToArray(), year, cancellation,
                    fromCalendar: calendarYear.HasValue, preview: preview).Contract!;
            }
            catch (InvalidDataException ex) { errors.Add(ex.Message); }
        }
        if (errors.Count > 0) throw new InvalidDataException(string.Join("\n", errors));

        var timeline = loads.Length == 1 ? loads[0].Timeline(request.StartUtc) : null;
        var views = ChartTimeframes.Choices.ToDictionary(t => t, _ => new List<TimeBarInterval>());
        var coverage = HistoryProjection.MergeCoverage(loads.SelectMany(l => l.Coverage));
        // Keep the grid sparse across omitted dates. A selected recording
        // can still publish a late print or confirm coverage on another day.
        Dictionary<(ChartTimeframe Width, DateTimeOffset Start), Bar?>? previous = null;
        var days = new SortedSet<ulong>(loads.Select(l => l.Header.DeclaredStart / HistoryProjection.Day));
        foreach (ulong minute in loads.SelectMany(l => l.Facts.FirstPrint.Keys))
            if (minute >= window.From && minute < window.To) days.Add(minute / HistoryProjection.Day);
        foreach (var range in coverage)
        {
            ulong last = (range.EndNanoseconds - 1) / HistoryProjection.Day;
            for (ulong day = range.StartNanoseconds / HistoryProjection.Day; day <= last; day++)
                days.Add(day);
        }
        foreach (ulong day in days)
        {
            cancellation.ThrowIfCancellationRequested();
            ulong start = day * HistoryProjection.Day, end = start + HistoryProjection.Day;
            var segments = Segments(loads, start, end, finalMinutes: true);
            // Old multi-file anchors hashed only same-day contributions.
            // Reconstruct just the affected prices for binding verification,
            // never for display. No day import or additional file read.
            if (includeDayLocalPrices && loads.Length > 1)
            {
                int local = Array.FindIndex(loads, l => l.Header.DeclaredStart / HistoryProjection.Day == day);
                if (segments.Where((_, i) => i != local).Any(segment => segment.Versions.Any()))
                {
                    previous ??= [];
                    CandleSegment[] original = local < 0 ? [] : [segments[local]];
                    foreach (var width in views.Keys)
                        foreach (var bar in HistoryProjection.Bars(original, coverage, start, end, width.Width()))
                            previous.Add((width, bar.StartUtc), bar.Values);
                }
            }
            foreach (var (timeframe, rows) in views)
            {
                cancellation.ThrowIfCancellationRequested();
                rows.AddRange(HistoryProjection.Bars(segments, coverage, start, end, timeframe.Width()));
            }
        }
        // Transfer just the disk reservations to the document, never decoded
        // blocks, the selection plan, or its database connection.
        if (retain != null)
        {
            var lease = new HistoryLease();
            try
            {
                foreach (var load in loads)
                {
                    var key = new FileKey(load.Origin.Revision, contract.Symbol, contract.Id, "m1");
                    plan.Catalog.Protect(key, lease);
                    plan.Catalog.Protect(key with { Series = "clock" }, lease);
                }
                retain(lease);
            }
            catch { lease.Dispose(); throw; }
        }
        return new(identity, loads.Select(l => new VerifiedChartRecording(l.Origin, l.OriginalLength)).ToArray(),
            loads[^1].Facts.LastIndex, timeline, views.ToDictionary(v => v.Key,
                v => (IReadOnlyList<TimeBarInterval>)v.Value.AsReadOnly()), previous);
    }
}
