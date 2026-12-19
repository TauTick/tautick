using Avalonia.Threading;
using DatabentoDotNet.Dbn;
using NodaTime;
using NodaTime.Text;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.MarketData;
using TauTick.Desktop.Studies;

namespace TauTick.Desktop.Workspace;

internal sealed record WorkspaceSource(InstrumentIdentity Instrument, DataSourceIdentity Source,
    ChartTimeRange Extent, Instant CoverageStart, Instant? ExclusiveEnd, Instant? LastIndexedRecord,
    IReadOnlyList<TimeBarInterval> Intervals, BarDataset? Overview, RecordedDay? Day, ChartTimeframe Timeframe = ChartTimeframe.M5)
{
    internal sealed record Projection(IReadOnlyList<TimeBarInterval> Intervals, BarDataset? Overview, ChartTimeRange Extent);
    internal IReadOnlyDictionary<ChartTimeframe, Projection>? History { get; init; }
    internal bool IsMultiDay => History is not null;
    internal (string Previous, string Overview)? LegacyBinding { get; private init; }
    internal bool MissingContractYearOnly { get; private init; }

    internal string? ReplayContractMismatch(bool sameRecordingOnly)
    {
        if (sameRecordingOnly)
            return MissingContractYearOnly ? null : "Same-recording sync requires an outright with only its contract year unresolved.";
        return Instrument.ContractMonth is null ? "Resolve the contract month before joining a replay group." : null;
    }

    private string IdentitySummary => FormattableString.Invariant(
        $"{Instrument.Symbol} · ID {Source.InstrumentId} · {(Instrument.ContractMonth is { } maturity ? maturity.ToString("yyyy-MM") : "contract year unresolved")} · {Timeframe}\n{FormatCoverage(CoverageStart, ExclusiveEnd, LastIndexedRecord)}\n{Source.Provider} · {Source.Schema} · {Source.SourceName}");

    private static string FormatCoverage(Instant start, Instant? exclusiveEnd, Instant? lastIndexedRecord)
    {
        var iso = InstantPattern.ExtendedIso;
        if (exclusiveEnd is { } end) return $"[{iso.Format(start)}, {iso.Format(end)}) UTC";
        var last = lastIndexedRecord is { } record ? $" · Last indexed record {iso.Format(record)}" : "";
        return $"Start {iso.Format(start)}{last} · exclusive end unknown";
    }

    internal string Summary(IReadOnlyList<TimeBarInterval>? visible) => visible is null ? IdentitySummary :
        $"{IdentitySummary} · {visible.Count(b => b.Values != null)} priced candles · {visible.Count(b => b.Coverage == TradeCoverageStatus.Partial)} partial";

    internal WorkspaceSource WithTimeframe(ChartTimeframe timeframe)
    {
        if (timeframe == Timeframe) return this;
        if (History is not null)
        {
            var view = History[timeframe];
            return this with { Timeframe = timeframe, Intervals = view.Intervals, Extent = view.Extent, Overview = view.Overview };
        }
        if (Day is null) return this;
        var (bars, extent) = ProjectDay(Day, timeframe, CoverageStart, ExclusiveEnd, LastIndexedRecord);
        var priced = bars.Select(b => b.Values).OfType<Bar>().ToArray();
        return this with { Timeframe = timeframe, Intervals = bars, Extent = extent,
            Overview = priced.Length == 0 ? null : new BarDataset(Instrument, Source, priced), LegacyBinding = null };
    }

    internal static (IReadOnlyList<TimeBarInterval>, ChartTimeRange) ProjectDay(RecordedDay day, ChartTimeframe timeframe,
        Instant from, Instant? end, Instant? lastIndexed)
    {
        var firstInstant = from.ToDateTimeOffset();
        var last = (end is { } until ? until - Duration.FromNanoseconds(1) : lastIndexed ?? from).ToDateTimeOffset();
        var dayBars = timeframe.Project(day);
        bool Included(TimeBarInterval bar) => bar.Values is not null || bar.Coverage != TradeCoverageStatus.Missing
            || (bar.StartUtc <= last && bar.StartUtc + bar.Interval > firstInstant);
        var first = dayBars.First(Included).StartUtc;
        var final = dayBars.Last(Included).StartUtc;
        return (dayBars.Where(b => b.StartUtc >= first && b.StartUtc <= final).ToArray(),
            new(first.Ticks, (final + timeframe.Width()).Ticks));
    }

    internal static RecordedDayCache DayCache => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TauTick", "RecordedDays"));

    internal static async Task<WorkspaceSource?> LoadAsync(Stream input, CsvFile file, CsvInputReference? expected,
        int? verifiedYear, Func<IReadOnlyList<RecordedContract>, Task<RecordedContract?>> choose, CancellationToken stop)
    {
        bool mbo = file.Name.EndsWith(".dbn.zst", StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<BarDataset> csv = [];
        RecordedContract[] contracts;
        ulong first = 0;
        ulong? end = null;
        if (mbo)
        {
            if (file.LocalPath is null) throw new InvalidDataException("Replay requires a local daily MBO recording.");
            (contracts, first, end) = DatabentoMboReader.ReadHeader(input);
            input.Position = 0;
        }
        else
        {
            csv = await new DatabentoMinuteCsvReader().ReadContractsAsync(input, file.Name, stop).ConfigureAwait(false);
            contracts = csv.Select(data => new RecordedContract(data.Instrument.Symbol,
                uint.Parse(data.Source.InstrumentId!, System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        }
        RecordedContract? selected;
        if (expected is { Symbol: not null } or { InstrumentId: not null })
        {
            var matches = contracts.Where(c => c.Id == expected.InstrumentId &&
                (expected.Symbol is null || c.Symbol == expected.Symbol)).ToArray();
            if (matches.Length != 1) throw new InvalidDataException("The saved contract could not be verified against this recording.");
            selected = matches[0];
        }
        else if (contracts.Length == 1) selected = contracts[0];
        else if (contracts.Length == 0) throw new InvalidDataException("No mapped contracts in this recording.");
        else selected = await Dispatcher.UIThread.InvokeAsync(() => choose(contracts));
        if (selected is null) return null;
        stop.ThrowIfCancellationRequested();
        InstrumentIdentity identity;
        RecordedDay? day = null;
        IReadOnlyList<TimeBarInterval> bars;
        Instant from;
        Instant? exclusiveEnd;
        Instant? lastIndexedRecord = null;
        ChartTimeRange extent;
        DataSourceIdentity source;
        string? legacy = null;
        bool missingContractYearOnly = false;
        if (mbo)
        {
            var cache = DayCache;
            var (recording, _) = await cache.OpenRecordingAsync(input, selected.Symbol, stop, selected.Id).ConfigureAwait(false);
            identity = FuturesContract.Resolve(selected, file.LocalPath, verifiedYear, stop,
                FuturesContract.RecordingWindow(first, end, recording), out missingContractYearOnly);
            day = recording.Day;
            from = DbnTime.ToInstant(first);
            exclusiveEnd = end is { } until ? DbnTime.ToInstant(until) : null;
            if (recording.LastFileIndexNanoseconds is { } indexed) lastIndexedRecord = DbnTime.ToInstant(indexed);
            (bars, extent) = ProjectDay(day, ChartTimeframe.M5, from, exclusiveEnd, lastIndexedRecord);
            source = new("Databento", "GLBX.MDP3", "mbo", file.Name, selected.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            var minutes = csv[Array.IndexOf(contracts, selected)];
            identity = FuturesContract.Resolve(selected, file.LocalPath, verifiedYear, stop,
                new Interval(Instant.FromDateTimeOffset(minutes.Coverage.StartUtc), Instant.FromDateTimeOffset(minutes.Coverage.EndUtc)));
            bars = FiveMinuteBars.FromMinutes(minutes);
            var fileStart = csv.Min(data => data.Coverage.StartUtc);
            var fileEnd = csv.Max(data => data.Coverage.EndUtc);
            from = Instant.FromDateTimeOffset(fileStart);
            exclusiveEnd = Instant.FromDateTimeOffset(fileEnd);
            extent = new(FiveMinuteBars.StartOf(fileStart).Ticks,
                (FiveMinuteBars.StartOf(fileEnd.AddTicks(-1)) + FiveMinuteBars.Width).Ticks);
            source = minutes.Source;
            if (expected is { Symbol: null } && verifiedYear.HasValue)
                legacy = ChartStudies.Fingerprint(new(identity, source, minutes.Bars), stop);
        }
        var priced = bars.Select(b => b.Values).OfType<Bar>().ToArray();
        var overview = priced.Length == 0 ? null : new BarDataset(identity, source, priced);
        if (overview is not null && expected is { Symbol: not null, InstrumentId: not null } &&
            verifiedYear is null && identity.ContractMonth.HasValue &&
            FuturesContract.TryResolve(selected.Symbol, null, out var previous) && previous.ContractMonth is null)
        {
            // The saved input's bytes and selected contract were verified, but
            // an older overview could not disambiguate this symbol's decade.
            legacy = ChartStudies.Fingerprint(overview, stop, previous);
        }
        return new(identity, source, extent, from, exclusiveEnd, lastIndexedRecord, bars, overview, day)
        {
            MissingContractYearOnly = missingContractYearOnly,
            LegacyBinding = legacy is null ? null : (legacy, ChartStudies.Fingerprint(overview!, stop))
        };
    }
}
