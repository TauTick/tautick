using Avalonia.Threading;
using NodaTime;
using NodaTime.Text;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.MarketData;
using TauTick.Desktop.Studies;

namespace TauTick.Desktop.Workspace;

internal sealed record WorkspaceSource(InstrumentIdentity Instrument, DataSourceIdentity Source,
    ChartTimeRange Extent, Instant CoverageStart, Instant? ExclusiveEnd, Instant? LastIndexedRecord,
    IReadOnlyList<TimeBarInterval> Intervals, BarDataset? Overview, RecordingTimeline? Day, ChartTimeframe Timeframe = ChartTimeframe.M5)
{
    internal sealed record StudyBinding(IReadOnlyList<string> Previous, string Overview);
    internal sealed record Projection(IReadOnlyList<TimeBarInterval> Intervals, BarDataset? Overview, ChartTimeRange Extent,
        StudyBinding? Binding, string? Fingerprint);
    internal IReadOnlyDictionary<ChartTimeframe, Projection>? History { get; init; }
    internal SyntheticRecipe? Recipe { get; init; }
    internal bool IsMultiDay => History is not null && Day is null;
    internal StudyBinding? LegacyBinding { get; init; }
    internal string? OverviewFingerprint => History?[Timeframe].Fingerprint ?? LegacyBinding?.Overview;
    internal bool MissingContractYearOnly { get; init; }

    // Verify every prepared width before saving, even if the user has not
    // returned to the timeframe on which the anchor was placed.
    internal string? MigratedAnchor(string digest, long start)
    {
        if (History is not null)
        {
            foreach (var view in History.Values)
                if (view.Binding is { } binding && binding.Previous.Contains(digest) &&
                    view.Overview?.ContainsStart(start) == true)
                    return binding.Overview;
        }
        else if (LegacyBinding is { } legacy && legacy.Previous.Contains(digest) && Overview?.ContainsStart(start) == true)
            return legacy.Overview;
        return null;
    }

    internal string? ReplayContractMismatch(bool sameRecordingOnly)
    {
        if (sameRecordingOnly)
            return MissingContractYearOnly ? null : "Same-recording sync requires an outright with only its contract year unresolved.";
        return Recipe is null && Instrument.ContractMonth is null ? "Resolve the contract month before joining a replay group." : null;
    }

    private string IdentitySummary => Recipe is { } recipe ? FormattableString.Invariant(
        $"{Instrument.Symbol} · Synthetic v{recipe.GeneratorVersion} · Seed {recipe.Seed} · {Timeframe}\n{FormatCoverage(CoverageStart, ExclusiveEnd, LastIndexedRecord)}") : FormattableString.Invariant(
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
        if (timeframe == Timeframe || History is null) return this;
        var view = History[timeframe];
        return this with { Timeframe = timeframe, Intervals = view.Intervals, Extent = view.Extent,
            Overview = view.Overview, LegacyBinding = view.Binding };
    }

    internal ChartTimeRange ConstrainTimeRange(ChartTimeRange? requested)
    {
        if (requested is null || !requested.IsValidFor(TimeSpan.FromTicks(1))) return Extent;
        var span = Timeframe.Width().Ticks;
        var duration = requested.EndUtcTicks - requested.StartUtcTicks;
        if (duration >= span) return requested;
        // A wider bar expands about the original focus, including beyond the loaded edges.
        var start = Math.Clamp(requested.StartUtcTicks + (duration - span) / 2,
            0, DateTimeOffset.MaxValue.Ticks - span);
        return new(start, start + span);
    }

    internal static async Task<WorkspaceSource?> LoadCsvAsync(Stream input, CsvFile file, CsvInputReference? expected,
        int? verifiedYear, Func<IReadOnlyList<RecordedContract>, Task<RecordedContract?>> choose, CancellationToken stop)
    {
        var csv = await new DatabentoMinuteCsvReader().ReadContractsAsync(input, file.Name, stop).ConfigureAwait(false);
        var contracts = csv.Select(data => new RecordedContract(data.Instrument.Symbol,
            uint.Parse(data.Source.InstrumentId!, System.Globalization.CultureInfo.InvariantCulture))).ToArray();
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
        string? legacy = null;
        var minutes = csv[Array.IndexOf(contracts, selected)];
        var identity = FuturesContract.Resolve(selected, file.LocalPath, verifiedYear, stop,
            new Interval(Instant.FromDateTimeOffset(minutes.Coverage.StartUtc), Instant.FromDateTimeOffset(minutes.Coverage.EndUtc)));
        var bars = FiveMinuteBars.FromMinutes(minutes);
        var fileStart = csv.Min(data => data.Coverage.StartUtc);
        var fileEnd = csv.Max(data => data.Coverage.EndUtc);
        var from = Instant.FromDateTimeOffset(fileStart);
        var exclusiveEnd = Instant.FromDateTimeOffset(fileEnd);
        var extent = new ChartTimeRange(FiveMinuteBars.StartOf(fileStart).Ticks,
            (FiveMinuteBars.StartOf(fileEnd.AddTicks(-1)) + FiveMinuteBars.Width).Ticks);
        var source = minutes.Source;
        if (expected is { Symbol: null } && verifiedYear.HasValue)
            legacy = ChartStudies.Fingerprint(new(identity, source, minutes.Bars), stop);
        var priced = bars.Select(b => b.Values).OfType<Bar>().ToArray();
        var overview = priced.Length == 0 ? null : new BarDataset(identity, source, priced);
        return new WorkspaceSource(identity, source, extent, from, exclusiveEnd, null, bars, overview, null)
        {
            LegacyBinding = StudyBindingFor(overview, expected, verifiedYear, stop, minuteFingerprint: legacy)
        };
    }

    internal static StudyBinding? StudyBindingFor(BarDataset? overview, CsvInputReference? expected, int? verifiedYear,
        CancellationToken stop, BarDataset? dayLocal = null, string? minuteFingerprint = null)
    {
        if (overview is null) return null;
        var previous = new List<string>();
        if (minuteFingerprint is not null) previous.Add(minuteFingerprint);
        var identity = overview.Instrument;
        if (expected is { Symbol: not null, InstrumentId: not null } && verifiedYear is null &&
            identity.ContractMonth.HasValue && FuturesContract.TryResolve(identity.Symbol, null, out var unresolved) &&
            unresolved.ContractMonth is null)
        {
            // The same verified bytes can gain a resolved decade on restore.
            identity = unresolved;
            previous.Add(ChartStudies.Fingerprint(overview, stop, identity));
        }
        if (dayLocal is not null) previous.Add(ChartStudies.Fingerprint(dayLocal, stop, identity));
        return previous.Count == 0 ? null : new(previous, ChartStudies.Fingerprint(overview, stop));
    }
}
