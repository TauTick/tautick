using DatabentoDotNet.Dbn;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed class CalendarSource
{
    internal CalendarSource(RecordingInventory item, RecordingHeader header, FileSnapshot? snapshot, bool changedOnScan,
        RecordingFacts? facts, IReadOnlyList<FuturesContract.Definition> definitions, ExchangeCalendar? schedule)
    {
        // A rescan can replace an unverified header. The new stamp is usable,
        // but the picker should still identify the change until verification.
        Inventory = changedOnScan && item.Availability == RecordingAvailability.Registered
            ? item with { Availability = RecordingAvailability.Changed } : item;
        Observation = new(header, facts);
        Definitions = definitions;
        Day = DateOnly.FromDateTime(DateTimeOffset.UnixEpoch.AddDays(item.DeclaredStart / HistoryProjection.Day).Date);
        // Inventory retains the exact raw complement of checked coverage.
        // Never manufacture an exchange schedule from weekdays or inactivity.
        var interruptions = new List<TradeCoverageRange>();
        var edges = new List<TradeCoverageRange>();
        var closures = new List<TradeCoverageRange>();
        void Classify(ulong from, ulong to, List<TradeCoverageRange> open)
        {
            if (from >= to) return;
            var gap = new TradeCoverageRange(from, to);
            if (schedule != null && !schedule.Sessions(Day.AddDays(-1), Day.AddDays(3)).Any(session =>
                NodaTime.Instant.FromDateTimeOffset(session.StartUtc) < DbnTime.ToInstant(to) &&
                NodaTime.Instant.FromDateTimeOffset(session.EndUtc) > DbnTime.ToInstant(from)))
                closures.Add(gap);
            else open.Add(gap);
        }

        if (facts != null)
        {
            // WithTradeCoverage starts at the header and advances through every
            // completed exchange event, including quiet ones. Only channel loss
            // can leave a hole before the observed boundary. A trailing notice
            // on that channel also proves loss, without closing a chart candle.
            ulong cursor = item.DeclaredStart;
            foreach (var span in item.Coverage)
            {
                Classify(cursor, span.StartNanoseconds, interruptions);
                cursor = span.EndNanoseconds;
            }
            ulong observed = Math.Max(facts.FinalClock?.Watermark ?? 0, facts.LastActivity ?? 0);
            observed = Math.Max(observed, facts.Boundary.TrailingNoticeTime);
            Classify(cursor, observed, interruptions);
            if (item.DeclaredEnd is { } end) Classify(Math.Max(cursor, observed), end, edges);
        }
        Interruptions = interruptions;
        UnconfirmedEdges = edges;
        KnownClosures = closures;
        Ambiguous = header.UniqueInstrument(item.Contract.Symbol) != item.Contract.Id;
        if (!Ambiguous && snapshot.HasValue)
            Recording = new(header, item.Availability == RecordingAvailability.Verified ? item.Revision : null)
                { ExpectedSnapshot = snapshot };
    }

    internal CalendarObservation Observation { get; }
    internal IReadOnlyList<FuturesContract.Definition> Definitions { get; }

    public IReadOnlyList<TradeCoverageRange> Interruptions { get; }
    public IReadOnlyList<TradeCoverageRange> UnconfirmedEdges { get; }
    public IReadOnlyList<TradeCoverageRange> KnownClosures { get; }

    public RecordingInventory Inventory { get; }
    public DateOnly Day { get; }
    public bool Ambiguous { get; }
    public bool Available => Recording != null;
    internal ChartRecording? Recording { get; }
}

public sealed record CalendarPreset(RecordingDates Dates, int? VerifiedYear, IReadOnlyDictionary<DateOnly, string> Choices);

public sealed record RecordingDates(DateOnly First, DateOnly Last);

public sealed record CalendarSelection(RecordedContract Contract, RecordingDates Dates, int Year,
    IReadOnlyList<ChartRecording> Files);

public sealed record CalendarPreview(CalendarSelection? Selection, IReadOnlyList<CalendarSource> Included,
    IReadOnlyList<DateOnly> Conflicts, int MissingDays, string? Problem)
{
    public DateOnly? Expiry { get; init; }
    public bool NeedsConfirmation { get; init; }
    public bool PossibleReuse { get; init; }
}

/// <summary>One raw symbol and mapping. Receive dates locate recordings but cannot prove a maturity.</summary>
public sealed class RecordingCalendar
{
    internal RecordingCalendar(RecordedContract contract, CalendarSource[] sources)
    {
        Contract = contract;
        FuturesContract.TryResolve(contract.Symbol, null, out var identity);
        Maturity = identity.ContractMonth;
        Days = sources.GroupBy(s => s.Day).ToDictionary(g => g.Key,
            g => (IReadOnlyList<CalendarSource>)g.ToArray());
        First = sources[0].Day;
        Last = sources[^1].Day;
        // A short code can recur decades later. Give each recording year a navigation
        // entry without hiding late arrivals when a selection crosses a boundary.
        StartingPoints = Maturity == null
            ? Days.Keys.GroupBy(day => day.Year).Select(g => new RecordingDates(g.Min(), g.Max())).ToArray()
            : [new(First, Last)];
    }

    public RecordedContract Contract { get; }
    public DateOnly? Maturity { get; }
    public IReadOnlyDictionary<DateOnly, IReadOnlyList<CalendarSource>> Days { get; }
    public DateOnly First { get; }
    public DateOnly Last { get; }
    public IReadOnlyList<RecordingDates> StartingPoints { get; }

    public string? FriendlyName => FuturesContract.FriendlyName(Contract.Symbol);

    /// <summary>Reconcile an accepted chart against this inventory. A newly
    /// registered file must never fill a hole on behalf of the user.</summary>
    public CalendarPreset? Reopen(RecordingDates? dates, int? year, IEnumerable<(string Path, string Revision)> files)
    {
        var selected = files.ToDictionary(f => f.Path, f => f.Revision, LocalMarketData.PathComparer);
        var matches = Days.Values.SelectMany(day => day).Where(s => selected.ContainsKey(s.Inventory.Path)).ToArray();
        bool Verified(CalendarSource source) => source.Available &&
            source.Inventory.Availability == RecordingAvailability.Verified &&
            string.Equals(selected[source.Inventory.Path], source.Inventory.Revision, StringComparison.OrdinalIgnoreCase);
        // Preserve the entire accepted set or let the host present it as unavailable.
        // Losing a selected day must never turn it into a deliberate omission.
        if (matches.Length == 0 || matches.Length != selected.Count || !matches.All(Verified)) return null;
        dates ??= new(matches.Min(s => s.Day), matches.Max(s => s.Day));
        var choices = new Dictionary<DateOnly, string>();
        foreach (var (day, sources) in Days)
        {
            if (day < dates.First || day > dates.Last) continue;
            var chosen = sources.FirstOrDefault(s => selected.ContainsKey(s.Inventory.Path));
            if (chosen == null) choices[day] = "";
            else if (sources.Count > 1) choices[day] = chosen.Inventory.Path;
        }
        return new(dates, year, choices);
    }

    // An empty path explicitly omits a conflict. An absent choice is still pending.
    public CalendarPreview Preview(RecordingDates dates, int? year, IReadOnlyDictionary<DateOnly, string> choices)
    {
        if (dates.First > dates.Last) throw new ArgumentException("Reversed recording dates.", nameof(dates));
        var included = new List<CalendarSource>();
        var conflicts = new List<DateOnly>();
        int pending = 0;
        foreach (var (day, sources) in Days)
        {
            if (day < dates.First || day > dates.Last) continue;
            var usable = sources.Where(s => s.Available).ToArray();
            if (usable.Length == 0) continue;
            if (sources.Count == 1 && !choices.ContainsKey(day)) included.Add(usable[0]);
            else
            {
                conflicts.Add(day);
                if (choices.TryGetValue(day, out var path) && path == "") continue;
                if (usable.SingleOrDefault(s => s.Inventory.Path == path) is { } chosen) included.Add(chosen);
                else pending++;
            }
        }

        CalendarResolution? resolution = null;
        DateOnly? expiry = Maturity;
        bool ambiguous = false;
        string? conflict = null;
        if (year == null)
        {
            try
            {
                if (Maturity == null && included.Count > 0)
                {
                    resolution = CalendarObservation.Resolve(Contract, included.Select(s => s.Observation).ToArray(),
                        included.SelectMany(s => s.Definitions).Distinct().ToArray(), default);
                    expiry = resolution.Value.Month;
                    ambiguous = resolution.Value.Ambiguous;
                }
            }
            catch (InvalidDataException ex) { conflict = ex.Message; ambiguous = false; }
            if (!ambiguous) year = expiry?.Year;
        }
        string? problem = null;
        bool possibleReuse = false;
        if (pending > 0) problem = $"Choose one source or omit the day for each conflict ({pending} left).";
        else if (included.Count == 0) problem = "No usable recordings in these dates.";
        else if (conflict != null) problem = conflict;
        else if (year == null || !FuturesContract.TryResolve(Contract.Symbol, year, out var dated))
            problem = $"Confirm the contract year for {Contract.Symbol}.";
        else if (Maturity == null)
        {
            // Earlier coverage can rule out a later decade. A late receive date alone
            // cannot rule out the earlier contract. Verify its exchange activity on load.
            var start = DbnTime.ToInstant(included[0].Inventory.DeclaredStart);
            var maturity = dated.ContractMonth!.Value;
            expiry = maturity;
            if (FuturesContract.CrossesEarlierMaturity(Contract.Symbol, start, maturity))
                problem = "Contract year conflicts with the selected recording dates.";
            else
                possibleReuse = FuturesContract.AtOrAfterExpectedExpiry(Contract.Symbol, maturity,
                    DbnTime.ToInstant(included[^1].Inventory.DeclaredStart));
        }

        int holes = dates.Last.DayNumber - dates.First.DayNumber + 1 - included.Count - pending;
        CalendarSelection? selection = problem == null
            ? new(Contract, dates, year!.Value, included.Select(s => s.Recording! with
                { Resolution = resolution }).ToArray())
            : null;
        return new(selection, included, conflicts, holes, problem)
            { PossibleReuse = possibleReuse, Expiry = expiry, NeedsConfirmation = ambiguous };
    }
}

public sealed partial class LocalMarketData
{
    /// <summary>Read catalog evidence and current file stamps only. Month navigation uses the returned snapshot.</summary>
    public IReadOnlyList<RecordingCalendar> RecordingCalendars(CancellationToken cancellation = default,
        ExchangeCalendar? schedule = null)
    {
        var changed = FolderInventory(cancellation).Where(f => f.State == FolderScanState.Complete)
            .SelectMany(f => f.Files).Where(f => f.Change == FileChange.Changed)
            .Select(f => f.Path).ToHashSet(PathComparer);
        using var catalog = new HistoryCatalog(root);
        var sources = catalog.Discover(null, cancellation, calendar: true)
            .GroupBy(row => (Directory: Path.GetDirectoryName(row.Header.Path)!, row.Item.Contract))
            .SelectMany(group =>
            {
                cancellation.ThrowIfCancellationRequested();
                var evidence = catalog.CalendarDefinitions(group.Key.Directory, group.Key.Contract);
                return group.Select(row => new CalendarSource(row.Item, row.Header, row.Snapshot,
                    changed.Contains(row.Header.Path), row.Facts, evidence, schedule));
            });
        var result = new List<RecordingCalendar>();
        foreach (var group in sources.GroupBy(s => s.Inventory.Contract)
            .OrderBy(g => g.Key.Symbol, StringComparer.Ordinal).ThenBy(g => g.Key.Id))
        {
            cancellation.ThrowIfCancellationRequested();
            result.Add(new(group.Key, group.OrderBy(s => s.Inventory.DeclaredStart).ToArray()));
        }
        return result;
    }
}
