using Avalonia.Threading;
using DatabentoDotNet.Dbn;
using NodaTime;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.Desktop.Studies;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

/// <summary>Pick once, then publish the complete verified MBO selection atomically.</summary>
internal static class RecordingSelection
{
    private static readonly SemaphoreSlim Slots = new(4, 4);

    internal static async Task<(WorkspaceSource? Source, CsvInputReference? Input)> LoadAsync(
        string[] paths, CsvInputReference? expected, int? year,
        Func<IReadOnlyList<RecordedContract>, Task<RecordedContract?>> choose,
        IProgress<string> progress, CancellationToken stop, LocalMarketData? cache = null, bool restoreAnchors = false,
        CalendarSelection? calendar = null, Action<IDisposable>? retain = null)
    {
        if (paths.Length == 0 || expected is not null &&
            (!expected.IsValid || (expected.Recordings?.Length ?? 1) != paths.Length))
            throw new InvalidDataException("Invalid selection. Select the daily recordings again.");

        var errors = new List<string>();
        var headers = new List<ChartRecording>();
        var library = cache ?? DesktopStorage.History(DesktopStorage.Root, update =>
        {
            if (update.Stage is "verify" or "decode")
                progress.Report($"{(update.Stage == "verify" ? "Verifying" : "Preparing")} {Path.GetFileName(update.Path)}…");
        });
        // Concurrent restores share a bounded file budget. Never hold a slot across a picker.
        await Slots.WaitAsync(stop);
        try
        {
            progress.Report($"Checking {paths.Length} recordings…");
            for (int i = 0; i < paths.Length; i++)
            {
                stop.ThrowIfCancellationRequested();
                var path = paths[i];
                try
                {
                    if (!path.EndsWith(".dbn.zst", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Choose only daily MBO .dbn.zst files together.");
                    var saved = expected?.Recordings?[i] ?? expected;
                    headers.Add(calendar?.Files[i] ?? new(library.ChartHeader(path, stop), saved?.Sha256, saved?.Length));
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add(Explain(path, ex)); }
            }
        }
        finally { Slots.Release(); }
        stop.ThrowIfCancellationRequested();
        if (headers.Count == 0) throw new InvalidDataException(string.Join("\n", errors));

        headers.Sort((a, b) => a.Header.DeclaredStart.CompareTo(b.Header.DeclaredStart));
        var contracts = headers.SelectMany(h => h.Header.Contracts).Distinct()
            .Where(c => paths.Length == 1 || FuturesContract.TryResolve(c.Symbol, null, out _)).ToArray();
        if (paths.Length > 1) contracts = contracts.OrderBy(c => c.Symbol, StringComparer.Ordinal).ToArray();
        RecordedContract? selected;
        if (calendar != null) selected = calendar.Contract;
        else if (expected is { Symbol: not null } or { InstrumentId: not null })
        {
            var matches = contracts.Where(c => c.Id == expected.InstrumentId && (expected.Symbol is null || expected.Symbol == c.Symbol)).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException($"The saved contract could not be verified against {string.Join(", ", paths)}.");
            selected = matches[0];
        }
        else if (contracts.Length == 0)
        {
            errors.Add($"No mapped contracts in {string.Join(", ", paths)}.");
            throw new InvalidDataException(string.Join("\n", errors));
        }
        else if (contracts.Length == 1) selected = contracts[0];
        else selected = await Dispatcher.UIThread.InvokeAsync(() => choose(contracts));
        if (selected is null) return (null, null);
        stop.ThrowIfCancellationRequested();

        foreach (var group in headers.GroupBy(h => h.Header.DeclaredStart / HistoryProjection.Day).Where(g => g.Count() > 1))
            errors.Add($"Duplicate or overlapping UTC day. Select one of: {string.Join(", ", group.Select(h => h.Header.Path))}.");
        var valid = new List<ChartRecording>();
        foreach (var file in headers)
        {
            var mappings = file.Header.Contracts;
            if (!mappings.Contains(selected) || mappings.Count(c => c.Id == selected.Id || c.Symbol == selected.Symbol) != 1)
                errors.Add($"{file.Header.Path}: Missing or ambiguous mapping for {selected}. Select files for one contract.");
            else valid.Add(file);
        }

        var dates = calendar?.Dates ?? expected?.CalendarDates;
        if (dates != null && (year == null || dates.First.Year < 1970 || dates.Last.Year > 2554 ||
            dates.First > DateOnly.FromDateTime(DbnTime.ToInstant(headers[0].Header.DeclaredStart).ToDateTimeUtc()) ||
            dates.Last < DateOnly.FromDateTime(DbnTime.ToInstant(headers[^1].Header.DeclaredStart).ToDateTimeUtc())))
            throw new InvalidDataException("Invalid calendar selection. Reopen the Data Library.");

        // Check the remaining bodies even when a different file failed header validation.
        ChartHistory? history = null;
        await Slots.WaitAsync(stop);
        try
        {
            if (valid.Count > 0)
                history = library.ReadChartHistory(selected, valid, stop, count =>
                    progress.Report($"Processed {count} of {paths.Length} recordings"),
                    includeDayLocalPrices: restoreAnchors && expected is { UsesSharedHistory: false }, savedYear: year,
                    calendarYear: dates == null ? null : year, retain: retain);
        }
        catch (InvalidDataException ex) { errors.Add(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"Check access to the selected recordings and local history. {ex.Message}");
        }
        finally { Slots.Release(); }
        stop.ThrowIfCancellationRequested();
        if (errors.Count != 0) throw new InvalidDataException(string.Join("\n", errors));
        // An automatic calendar preview can be refined by the first read of
        // live definitions or a late exchange event. Restores keep the saved year.
        return Combine(history!, headers, selected, expected, calendar == null ? year : null, restoreAnchors, stop, dates);
    }

    private static (WorkspaceSource, CsvInputReference) Combine(ChartHistory history, List<ChartRecording> headers,
        RecordedContract selected, CsvInputReference? expected, int? year, bool restoreAnchors, CancellationToken stop,
        RecordingDates? dates)
    {
        var identity = history.Instrument;
        if (year.HasValue && identity.ContractMonth?.Year != year)
            throw new InvalidDataException($"The saved maturity for {selected} could not be verified in {string.Join(", ", history.Recordings.Select(r => r.Origin.Path))}.");
        var files = history.Recordings.Select(r =>
            new CsvInputReference(r.Origin.Path, r.Origin.Revision.ToLowerInvariant(), r.Length)).ToArray();
        var reference = files.Length == 1 ? files[0] : CsvInputReference.Selection(files) with { UsesSharedHistory = true };
        if (dates != null) reference = reference with { CalendarDates = dates };
        if (expected is not null && !reference.MatchesContent(expected)) throw new ChangedCsvInputException();
        var source = new DataSourceIdentity("Databento", "GLBX.MDP3", "mbo",
            files.Length == 1 ? Path.GetFileName(files[0].Path) : $"{files.Length} daily recordings",
            selected.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var start = DbnTime.ToInstant(headers[0].Header.DeclaredStart);
        Instant? end = headers[^1].Header.DeclaredEnd is { } until ? DbnTime.ToInstant(until) : null;
        Instant? last = history.LastIndex is { } index ? DbnTime.ToInstant(index) : null;
        var firstInstant = start.ToDateTimeOffset();
        var finalInstant = (end - Duration.Epsilon ?? last ?? DbnTime.ToInstant(headers[^1].Header.DeclaredStart)).ToDateTimeOffset();
        var views = new Dictionary<ChartTimeframe, WorkspaceSource.Projection>();
        foreach (var (timeframe, rows) in history.Views)
        {
            stop.ThrowIfCancellationRequested();
            bool Included(TimeBarInterval bar) => bar.Values is not null || bar.Coverage != TradeCoverageStatus.Missing ||
                (bar.StartUtc <= finalInstant && bar.StartUtc + bar.Interval > firstInstant);
            var first = rows.First(Included).StartUtc;
            var final = rows.Last(Included).StartUtc;
            var intervals = rows.Where(b => b.StartUtc >= first && b.StartUtc <= final).ToArray();
            var priced = intervals.Select(i => i.Values).OfType<Bar>().ToArray();
            var extent = new ChartTimeRange(first.Ticks, (final + timeframe.Width()).Ticks);
            if (dates != null)
            {
                var left = dates.First < DateOnly.FromDateTime(first.UtcDateTime)
                    ? dates.First.ToDateTime(TimeOnly.MinValue).Ticks : extent.StartUtcTicks;
                var right = dates.Last > DateOnly.FromDateTime(final.UtcDateTime)
                    ? dates.Last.AddDays(1).ToDateTime(TimeOnly.MinValue).Ticks : extent.EndUtcTicks;
                extent = new(left, right);
            }
            var overview = priced.Length == 0 ? null : new BarDataset(identity, source, priced);
            // An anchor may belong to another width than the saved viewport.
            BarDataset? dayLocal = null;
            if (history.PreviousBars is { } old)
            {
                var prices = priced.Select(b => old.GetValueOrDefault((timeframe, b.StartUtc), b)).OfType<Bar>().ToArray();
                if (prices.Length > 0) dayLocal = new(identity, source, prices);
            }
            var binding = restoreAnchors
                ? WorkspaceSource.StudyBindingFor(overview, expected, year, stop, dayLocal) : null;
            // Study identity belongs to the immutable width. Do not start a new fingerprint
            // scan on every selection, especially when cycling through a month of M1 bars.
            var fingerprint = binding?.Overview ?? (overview is null ? null : ChartStudies.Fingerprint(overview, stop));
            views.Add(timeframe, new(intervals, overview, extent, binding, fingerprint));
        }
        var initial = views[ChartTimeframe.M5];
        var workspace = new WorkspaceSource(identity, source, initial.Extent, start, end, last,
            initial.Intervals, initial.Overview, history.Timeline)
        {
            History = views, LegacyBinding = initial.Binding,
            MissingContractYearOnly = identity.ContractMonth is null && FuturesContract.TryResolve(selected.Symbol, null, out _)
        };
        return (workspace, reference);
    }

    private static string Explain(string label, Exception ex) => $"{label}: " + (ex switch
    {
        ChangedCsvInputException => "Recording changed. Select the complete set again to accept the current files.",
        InvalidDataException invalid => invalid.Message,
        IOException or UnauthorizedAccessException => "Cannot read recording. Check the file and access permissions.",
        _ => "Cannot decode recording. Check that this is a complete daily GLBX.MDP3 MBO file."
    });
}
