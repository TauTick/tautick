using DatabentoDotNet.Dbn;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed class CalendarSource
{
    internal CalendarSource(RecordingInventory item, RecordingHeader header, FileSnapshot? snapshot, bool changedOnScan)
    {
        // A rescan can replace an unverified header. The new stamp is usable,
        // but the picker should still identify the change until verification.
        Inventory = changedOnScan && item.Availability == RecordingAvailability.Registered
            ? item with { Availability = RecordingAvailability.Changed } : item;
        Day = DateOnly.FromDateTime(DateTimeOffset.UnixEpoch.AddDays(item.DeclaredStart / HistoryProjection.Day).Date);
        Ambiguous = header.UniqueInstrument(item.Contract.Symbol) != item.Contract.Id;
        if (!Ambiguous && snapshot.HasValue)
            Recording = new(header, item.Availability == RecordingAvailability.Verified ? item.Revision : null)
                { ExpectedSnapshot = snapshot };
    }

    public RecordingInventory Inventory { get; }
    public DateOnly Day { get; }
    public bool Ambiguous { get; }
    public bool Available => Recording != null;
    internal ChartRecording? Recording { get; }
}

public sealed record RecordingDates(DateOnly First, DateOnly Last);

public sealed record CalendarSelection(RecordedContract Contract, RecordingDates Dates, int Year,
    IReadOnlyList<ChartRecording> Files);

public sealed record CalendarPreview(CalendarSelection? Selection, IReadOnlyList<CalendarSource> Included,
    IReadOnlyList<DateOnly> Conflicts, int MissingDays, string? Problem)
{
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
            if (sources.Count == 1) included.Add(usable[0]);
            else
            {
                conflicts.Add(day);
                if (choices.TryGetValue(day, out var path) && path == "") continue;
                if (usable.SingleOrDefault(s => s.Inventory.Path == path) is { } chosen) included.Add(chosen);
                else pending++;
            }
        }

        year ??= Maturity?.Year;
        string? problem = null;
        bool possibleReuse = false;
        if (pending > 0) problem = $"Choose one source or omit the day for each conflict ({pending} left).";
        else if (included.Count == 0) problem = "No usable recordings in these dates. Check mappings, add a folder or rescan.";
        else if (year == null || !FuturesContract.TryResolve(Contract.Symbol, year, out var dated))
            problem = $"Enter the verified four-digit contract year for {Contract.Symbol}.";
        else if (Maturity == null)
        {
            // Earlier coverage can rule out a later decade. A late receive date alone
            // cannot rule out the earlier contract. Verify its exchange activity on load.
            var start = DbnTime.ToInstant(included[0].Inventory.DeclaredStart);
            var maturity = dated.ContractMonth!.Value;
            if (FuturesContract.CrossesEarlierMaturity(Contract.Symbol, start, maturity))
                problem = "Contract year conflicts with the selected recording dates.";
            else
                possibleReuse = FuturesContract.AtOrAfterExpectedExpiry(Contract.Symbol, maturity,
                    DbnTime.ToInstant(included[^1].Inventory.DeclaredStart));
        }

        int holes = dates.Last.DayNumber - dates.First.DayNumber + 1 - included.Count - pending;
        return new(problem == null ? new(Contract, dates, year!.Value, included.Select(s => s.Recording!).ToArray()) : null,
            included, conflicts, holes, problem) { PossibleReuse = possibleReuse };
    }
}

public sealed partial class LocalMarketData
{
    /// <summary>Read catalog evidence and current file stamps only. Month navigation uses the returned snapshot.</summary>
    public IReadOnlyList<RecordingCalendar> RecordingCalendars(CancellationToken cancellation = default)
    {
        var changed = FolderInventory(cancellation).Where(f => f.State == FolderScanState.Complete)
            .SelectMany(f => f.Files).Where(f => f.Change == FileChange.Changed)
            .Select(f => f.Path).ToHashSet(PathComparer);
        using var catalog = new HistoryCatalog(root);
        var sources = catalog.Discover(null, cancellation, calendar: true)
            .Select(row => new CalendarSource(row.Item, row.Header, row.Snapshot, changed.Contains(row.Header.Path)));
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
