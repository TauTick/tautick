using Avalonia.Threading;
using DatabentoDotNet.Dbn;
using NodaTime;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

/// <summary>One atomic historical import. Only the daily projections survive each worker.</summary>
internal static class RecordingSelection
{
    private const int Workers = 4;
    private static readonly SemaphoreSlim Slots = new(Workers, Workers);
    private sealed record Header(string Path, string Label, CsvInputReference? Expected, RecordedContract[] Contracts,
        ulong Start, ulong? End)
    {
        internal LocalDate Date => DbnTime.ToInstant(Start).InUtc().Date;
        internal bool Maps(RecordedContract contract) => Contracts.Contains(contract) &&
            Contracts.Count(c => c.Id == contract.Id || c.Symbol == contract.Symbol) == 1;
    }

    private sealed record Prepared(Header Header, CsvInputReference Reference, InstrumentIdentity Instrument,
        decimal? ApplicableTick, Instant? LastIndexed, Instant FirstActivity, Instant LastActivity,
        Dictionary<ChartTimeframe, IReadOnlyList<TimeBarInterval>> Views);

    internal static async Task<(WorkspaceSource? Source, CsvInputReference? Input)> LoadAsync(
        string[] paths, CsvInputReference? expected, int? year,
        Func<IReadOnlyList<RecordedContract>, Task<RecordedContract?>> choose,
        IProgress<string> progress, CancellationToken stop, RecordedDayCache? cache = null)
    {
        if (paths.Length < 2 || expected is not null && !expected.IsValid)
            throw new InvalidDataException("Invalid multi-file selection. Select the daily recordings again.");

        var errors = new List<string>();
        // Workspace restore starts charts concurrently. Share the file budget from
        // the first header, but never hold a slot while waiting for a user choice.
        List<Header> headers;
        await Slots.WaitAsync(stop);
        try { headers = ReadHeaders(paths, expected, progress, stop, errors); }
        finally { Slots.Release(); }
        if (headers.Count == 0) throw new InvalidDataException(string.Join("\n", errors));
        stop.ThrowIfCancellationRequested();
        var selected = await SelectContractAsync(headers, expected, choose, errors);
        if (selected is null) return (null, null);
        stop.ThrowIfCancellationRequested();

        FuturesContract.HistoryDefinitions definitions;
        await Slots.WaitAsync(stop);
        try { definitions = new(selected, headers.Select(h => h.Path), stop); }
        finally { Slots.Release(); }

        // Check the remaining bodies even if another file failed header or mapping validation.
        cache ??= WorkspaceSource.DayCache;
        var days = new Prepared?[headers.Count];
        var failures = new string?[headers.Count];
        int completed = paths.Length - headers.Count;
        var options = new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = Workers };
        await Parallel.ForEachAsync(Enumerable.Range(0, headers.Count), options, async (i, token) =>
        {
            var header = headers[i];
            await Slots.WaitAsync(token);
            try
            {
                days[i] = await PrepareAsync(header, definitions, cache, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures[i] = Explain(header.Label, ex);
            }
            finally { Slots.Release(); }
            lock (days) progress.Report($"Processed {++completed} of {paths.Length} recordings");
        });
        stop.ThrowIfCancellationRequested();
        errors.AddRange(failures.OfType<string>());
        var prepared = days.OfType<Prepared>().ToArray();
        if (prepared.Length > 0) ValidateIdentity(prepared, selected, year, errors);
        if (errors.Count > 0) throw new InvalidDataException(string.Join("\n", errors));

        return Combine(prepared, selected, expected, stop);
    }

    private static List<Header> ReadHeaders(string[] paths, CsvInputReference? expected, IProgress<string> progress,
        CancellationToken stop, List<string> errors)
    {
        var headers = new List<Header>();
        progress.Report($"Checking {paths.Length} recordings…");
        var repeatedNames = paths.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < paths.Length; i++)
        {
            stop.ThrowIfCancellationRequested();
            string path = paths[i];
            string name = Path.GetFileName(path);
            string label = repeatedNames.Contains(name) ? path : name;
            try
            {
                if (!path.EndsWith(".dbn.zst", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Choose only daily MBO .dbn.zst files together.");
                using var input = File.OpenRead(path);
                var (contracts, start, end) = DatabentoMboReader.ReadHeader(input);
                headers.Add(new(path, label, expected?.Recordings?[i], contracts, start, end));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add(Explain(label, ex)); }
        }
        foreach (var group in headers.GroupBy(h => h.Date).Where(g => g.Count() > 1))
            errors.Add($"Duplicate or overlapping UTC day {group.Key:yyyy-MM-dd}. Select one of: {Names(group)}.");

        headers.Sort((a, b) => a.Start.CompareTo(b.Start));
        return headers;
    }

    private static async Task<RecordedContract?> SelectContractAsync(List<Header> headers, CsvInputReference? expected,
        Func<IReadOnlyList<RecordedContract>, Task<RecordedContract?>> choose, List<string> errors)
    {
        var contractsAvailable = headers.SelectMany(h => h.Contracts).Distinct()
            .Where(c => FuturesContract.TryResolve(c.Symbol, null, out _)).OrderBy(c => c.Symbol, StringComparer.Ordinal).ToArray();
        RecordedContract? selected;
        if (expected is { Symbol: { } symbol, InstrumentId: { } id }) selected = new(symbol, id);
        else if (contractsAvailable.Length == 0)
        {
            errors.Add($"No mapped outright futures contracts in {Names(headers)}.");
            throw new InvalidDataException(string.Join("\n", errors));
        }
        else if (contractsAvailable.Length == 1) selected = contractsAvailable[0];
        else selected = await Dispatcher.UIThread.InvokeAsync(() => choose(contractsAvailable));
        if (selected is null) return null;
        if (!contractsAvailable.Contains(selected))
        {
            errors.Add($"No matching futures contract for {selected} in {Names(headers)}.");
            throw new InvalidDataException(string.Join("\n", errors));
        }

        return selected;
    }

    private static void ValidateIdentity(Prepared[] days, RecordedContract selected, int? year, List<string> errors)
    {
        var identity = days[0].Instrument;
        if (days.Any(d => d.Instrument.ContractMonth != identity.ContractMonth))
            errors.Add($"Conflicting maturities for {selected} in {Names(days.Select(d => d.Header))}.");
        else if (days.Length > 1 && identity.ContractMonth is null && FuturesContract.CrossesPossibleMaturity(selected.Symbol,
            days.Min(d => d.FirstActivity), days.Max(d => d.LastActivity)))
            errors.Add($"Cannot verify one maturity for {selected} across {Names([days[0].Header, days[^1].Header])}.");
        var knownTicks = days.Where(d => d.ApplicableTick.HasValue).ToArray();
        if (knownTicks.Select(d => d.ApplicableTick).Distinct().Count() > 1)
            errors.Add($"Conflicting tick sizes for {selected} in {Names(knownTicks.Select(d => d.Header))}.");
        if (year.HasValue && identity.ContractMonth?.Year != year)
            errors.Add($"The saved maturity for {selected} could not be verified.");
    }

    private static (WorkspaceSource, CsvInputReference) Combine(Prepared[] days, RecordedContract selected,
        CsvInputReference? expected, CancellationToken stop)
    {
        // A tick can label the entire chart only when every day certifies it.
        var identity = days.FirstOrDefault(d => d.Instrument.TickSize is null)?.Instrument ?? days[0].Instrument;
        var reference = CsvInputReference.Selection(days.Select(d => d.Reference).ToArray());
        if (expected is not null && !reference.MatchesContent(expected)) throw new ChangedCsvInputException();
        var source = new DataSourceIdentity("Databento", "GLBX.MDP3", "mbo", $"{days.Length} daily recordings",
            selected.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var views = new Dictionary<ChartTimeframe, WorkspaceSource.Projection>();
        foreach (var timeframe in ChartTimeframes.Choices)
        {
            stop.ThrowIfCancellationRequested();
            var intervals = days.SelectMany(d => d.Views[timeframe]).ToArray();
            var priced = intervals.Select(i => i.Values).OfType<Bar>().ToArray();
            var extent = new ChartTimeRange(intervals[0].StartUtc.Ticks, (intervals[^1].StartUtc + timeframe.Width()).Ticks);
            views.Add(timeframe, new(intervals, priced.Length == 0 ? null : new BarDataset(identity, source, priced), extent));
        }
        var initial = views[ChartTimeframe.M5];
        return (new WorkspaceSource(identity, source, initial.Extent, DbnTime.ToInstant(days[0].Header.Start),
            days[^1].Header.End is { } endNs ? DbnTime.ToInstant(endNs) : null, days[^1].LastIndexed,
            initial.Intervals, initial.Overview, null) { History = views }, reference);
    }

    private static async Task<Prepared> PrepareAsync(Header header, FuturesContract.HistoryDefinitions definitions,
        RecordedDayCache cache, CancellationToken stop)
    {
        var selected = definitions.Contract;
        if (!header.Maps(selected))
            throw new InvalidDataException($"Missing or ambiguous mapping for {selected}. Select files for one contract.");
        // A replacement while the picker was open must still match the selected header.
        using var input = File.OpenRead(header.Path);
        var (contracts, start, end) = DatabentoMboReader.ReadHeader(input);
        if (start != header.Start || end != header.End || !contracts.SequenceEqual(header.Contracts))
            throw new ChangedCsvInputException();
        var (recording, _) = await cache.OpenRecordingAsync(input, selected.Symbol, stop, selected.Id, header.Expected?.Sha256);
        var reference = new CsvInputReference(Path.GetFullPath(header.Path), recording.Day.Revision, input.Length);
        if (header.Expected is not null && !reference.MatchesContent(header.Expected)) throw new ChangedCsvInputException();
        if (recording.Day.StartUtc != header.Date.AtMidnight().InUtc().ToDateTimeOffset())
            throw new InvalidDataException("Cached UTC day does not match the recording.");
        if (!recording.Day.HasCompletedEvents)
            throw new InvalidDataException($"No completed events for {selected}.");
        var (instrument, applicableTick) = definitions.Resolve(start, end, recording, stop);
        Instant? last = recording.LastFileIndexNanoseconds is { } index ? DbnTime.ToInstant(index) : null;
        var firstActivity = DbnTime.ToInstant(Math.Min(start, recording.FirstSelectedEventNanoseconds ?? start));
        var lastActivity = DbnTime.ToInstant(recording.LastSelectedEventNanoseconds ?? start);
        var views = ChartTimeframes.Choices.ToDictionary(t => t, t =>
            WorkspaceSource.ProjectDay(recording.Day, t, DbnTime.ToInstant(start),
                end is { } until ? DbnTime.ToInstant(until) : null, last).Item1);
        return new(header, reference, instrument, applicableTick, last, firstActivity, lastActivity, views);
    }

    private static string Names(IEnumerable<Header> headers) => string.Join(", ", headers.Select(h => h.Label));

    private static string Explain(string label, Exception ex) => $"{label}: " + (ex switch
    {
        ChangedCsvInputException => "Recording changed. Select the complete set again to accept the current files.",
        InvalidDataException invalid => invalid.Message,
        IOException or UnauthorizedAccessException => "Cannot read recording. Check the file and access permissions.",
        _ => "Cannot decode recording. Check that this is a complete daily GLBX.MDP3 MBO file."
    });
}
