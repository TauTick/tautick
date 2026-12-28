using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using TauTick.Adapters.Databento;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.UI;

namespace TauTick.Desktop;

internal sealed record HistoryChoice(CalendarSelection Selection, ChartTimeframe Timeframe);

internal sealed class HistoryPickerWindow : Window
{
    private readonly HistoryPicker picker = new();
    private readonly Dictionary<PickerContract, RecordingCalendar> contracts = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly string root;
    private readonly ChartTimeframe timeframe;
    private readonly CsvInputReference? input;
    private readonly WorkspaceSource? current;
    private readonly int? inputYear;
    internal bool ImportRequested { get; private set; }

    public HistoryPickerWindow(string root, ChartDocument chart)
        : this(root, chart.TimeframePreference, chart.InputReference, chart.Source, chart.InputContractYear) { }

    public HistoryPickerWindow(string root, ChartTimeframe timeframe, CsvInputReference? input = null,
        WorkspaceSource? current = null, int? inputYear = null)
    {
        this.root = root;
        this.timeframe = timeframe;
        this.input = input;
        this.current = current;
        this.inputYear = inputYear;
        Title = "Select instrument";
        Width = 744; Height = 554; MinWidth = 390; MinHeight = 430;
        WindowDecorations = WindowDecorations.BorderOnly;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = picker;
        picker.PointerPressed += (_, e) =>
        {
            if (e.GetPosition(this).Y < 48 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        picker.FoldersRequested += async () =>
        {
            var library = new DataLibraryWindow(root);
            await library.ShowDialog(this);
            if (lifetime.IsCancellationRequested) return;
            if (library.ImportRequested) { ImportRequested = true; Close(); }
            else await Refresh();
        };
        picker.OpenRequested += (contract, dates) =>
        {
            if (!contracts.TryGetValue(contract, out var calendar)) { Close(); return; }
            if (Preview(calendar, dates, contract.Saved).Selection is { } selection)
                Close(new HistoryChoice(selection, Enum.Parse<ChartTimeframe>(dates.Timeframe)));
        };
        picker.Canceled += Close;
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        Opened += async (_, _) =>
        {
            // Request activation only at open, never on catalog completion.
            if (!IsActive && Owner is Window { IsActive: true }) Activate();
            await Refresh();
        };
        Closed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
    }

    private async Task Refresh()
    {
        var stop = lifetime.Token;
        picker.BeginRefresh();
        picker.FocusFilter();
        try
        {
            var items = await Task.Run(() => Items(DesktopStorage.History(root).RecordingCalendars(stop)), stop);
            if (stop.IsCancellationRequested) return;
            contracts.Clear();
            foreach (var pair in items) contracts.Add(pair.Key, pair.Value);
            var choices = contracts.Keys.ToList();
            if (current is { History: null } csv) choices.Insert(0, CurrentCsv(csv));
            else if (choices.All(c => c.Saved == null) && UnavailableSelection() is { } saved)
                choices.Insert(0, saved);
            picker.ShowContracts(choices, ChartTimeframes.Choices.Select(t => t.ToString()).ToArray(),
                timeframe.ToString());
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            picker.ShowContracts([], [timeframe.ToString()], timeframe.ToString());
            picker.ShowError($"Cannot read the catalog. Check local storage and reopen. {ex.Message}");
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
    }

    private static string? Expiry(DateOnly? expiry) => expiry?.ToString("MMM yyyy", CultureInfo.InvariantCulture);

    private Dictionary<PickerContract, RecordingCalendar> Items(IReadOnlyList<RecordingCalendar> calendars)
    {
        var result = new Dictionary<PickerContract, RecordingCalendar>();
        var repeated = calendars.GroupBy(c => c.Contract.Symbol).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var calendar in calendars)
        {
            var saved = SavedDates(calendar);
            var periods = calendar.StartingPoints;
            var preferred = saved == null ? null : periods.MinBy(p => Math.Abs(p.First.DayNumber - saved.First.DayNumber));
            foreach (var period in periods)
            {
                var day = period.First;
                var expiry = Expiry(calendar.Preview(new(day, day), null, new Dictionary<DateOnly, string>()).Expiry);
                var symbol = calendar.Contract.Symbol;
                // Each calendar is one symbol and instrument ID. Never let a symbol
                // match alone choose between distinct mappings.
                string? mapping = null;
                if (repeated.Contains(symbol))
                {
                    mapping = $"ID {calendar.Contract.Id}";
                    if (calendar.Days.Count == 1 && calendar.Days[day].Count == 1)
                        mapping = $"{Path.GetFileName(calendar.Days[day][0].Inventory.Path)} · {mapping}";
                }
                var label = string.Join(" · ", new[] { symbol, calendar.FriendlyName, expiry,
                    periods.Count > 1 ? day.ToString("MMM yyyy", CultureInfo.InvariantCulture) : null,
                    mapping }.OfType<string>());
                var initial = period == preferred ? saved : null;
                var item = new PickerContract(symbol, calendar.FriendlyName, label, day,
                    d => Describe(calendar, d), dates => Describe(calendar, dates, initial), initial, mapping);
                result.Add(item, calendar);
            }
        }
        return result;
    }

    private PickerContract? UnavailableSelection()
    {
        var dates = input?.CalendarDates;
        InstrumentIdentity instrument;
        if (current != null)
        {
            instrument = current.Instrument;
            dates ??= new(DateOnly.FromDateTime(current.CoverageStart.ToDateTimeUtc()),
                DateOnly.FromDateTime((current.LastIndexedRecord ?? current.CoverageStart).ToDateTimeUtc()));
        }
        else if (dates == null || input?.Symbol is not { } savedSymbol ||
            !FuturesContract.TryResolve(savedSymbol, inputYear, out instrument)) return null;

        var symbol = instrument.Symbol;
        var expiry = Expiry(instrument.ContractMonth);
        var (first, last) = dates;
        return new(symbol, FuturesContract.FriendlyName(symbol), $"{symbol} · {expiry} · Saved selection unavailable",
            first, _ => null, _ => new("Saved recordings unavailable or changed. Choose a replacement or restore the originals.",
                false, [], expiry), new(first, last, "", timeframe.ToString(), new Dictionary<DateOnly, string>()));
    }

    // A CSV is an existing single, fixed M5 view, outside the daily catalog.
    // Keep its identity visible without advertising MBO or inventing daily files.
    private static PickerContract CurrentCsv(WorkspaceSource source)
    {
        var symbol = source.Instrument.Symbol;
        var name = FuturesContract.FriendlyName(symbol);
        string? expiry = Expiry(source.Instrument.ContractMonth);
        var first = DateOnly.FromDateTime(source.CoverageStart.ToDateTimeUtc());
        var last = DateOnly.FromDateTime(source.ExclusiveEnd!.Value.ToDateTimeUtc().AddTicks(-1));
        var days = source.Intervals.Where(i => i.Values != null)
            .Select(i => DateOnly.FromDateTime(i.StartUtc.UtcDateTime)).ToHashSet();
        return new(symbol, name, $"{symbol} · {name} · {expiry} · CSV", first,
            day => days.Contains(day) ? new(DayMark.Available, "Minute CSV · loaded prices") : null,
            dates => new("Minute CSV · full file at 5 min", dates.First == first && dates.Last == last &&
                dates.Timeframe == "M5", [], expiry), new(first, last, "", "M5", new Dictionary<DateOnly, string>()));
    }

    private PickerDates? SavedDates(RecordingCalendar calendar)
    {
        if (input == null || current?.History == null ||
            input.Symbol != calendar.Contract.Symbol || input.InstrumentId != calendar.Contract.Id) return null;
        var saved = calendar.Reopen(input.CalendarDates, current.Instrument.ContractMonth?.Year,
            (input.Recordings ?? [input]).Select(f => (f.Path, f.Sha256)));
        return saved == null ? null : new(saved.Dates.First, saved.Dates.Last,
            saved.VerifiedYear?.ToString(CultureInfo.InvariantCulture) ?? "", timeframe.ToString(), saved.Choices);
    }

    private static CalendarPreview Preview(RecordingCalendar calendar, PickerDates dates, PickerDates? saved)
    {
        var range = new RecordingDates(dates.First, dates.Last);
        var preview = calendar.Preview(range, null, dates.Choices);
        if (saved is { Year.Length: 4 } && dates.First == saved.First && dates.Last == saved.Last &&
            saved.Choices.Count == dates.Choices.Count && saved.Choices.All(pair => dates.Choices.GetValueOrDefault(pair.Key) == pair.Value))
        {
            int accepted = int.Parse(saved.Year, CultureInfo.InvariantCulture);
            if (preview.Problem == null && preview.Expiry?.Year != accepted)
                return preview with { Problem = "The saved expiry differs from the current evidence.", Selection = null };
            if (preview.NeedsConfirmation || preview.Problem == null)
                return calendar.Preview(range, accepted, dates.Choices);
        }
        if (!preview.NeedsConfirmation || dates.Year.Length != 4 || !dates.Year.All(char.IsAsciiDigit)) return preview;
        return calendar.Preview(range, int.Parse(dates.Year, CultureInfo.InvariantCulture), dates.Choices)
            with { NeedsConfirmation = true };
    }

    private static PickerPreview Describe(RecordingCalendar calendar, PickerDates dates, PickerDates? saved)
    {
        var preview = Preview(calendar, dates, saved);
        var prompts = preview.Conflicts.Select(day => new SourcePrompt(day,
            [.. calendar.Days[day].Where(s => s.Available).Select(s => new SourceChoice(s.Inventory.Path, Description(s, true))),
                new("", "Omit this day")])).ToArray();
        return new(preview.Problem ?? "", preview.Selection != null, prompts, Expiry(preview.Expiry), preview.NeedsConfirmation);
    }

    private static DayLabel? Describe(RecordingCalendar calendar, DateOnly day)
    {
        if (!calendar.Days.TryGetValue(day, out var sources)) return null;
        var usable = sources.Where(s => s.Available).ToArray();
        var mark = usable.Length == 0 ? DayMark.None :
            usable.Length > 1 || !usable[0].Inventory.CoverageChecked ? DayMark.Unchecked :
            usable[0].Interruptions.Count > 0 ? DayMark.Partial :
            usable[0].Inventory.Coverage.Count == 0 ? DayMark.Unchecked : DayMark.Available;
        return new(mark, string.Join("\n", sources.Select(s => Description(s, sources.Count > 1))));
    }

    private static string Description(CalendarSource source, bool identify)
    {
        var item = source.Inventory;
        var status = source.Ambiguous ? "Ambiguous mapping" : item.Availability switch
        {
            RecordingAvailability.Missing => "Missing or unreadable",
            RecordingAvailability.Changed when !source.Available => "Changed · rescan",
            RecordingAvailability.Changed => "Changed · verify on load",
            _ => item.CoverageChecked ? "Checked" : "Unchecked"
        };
        static string Stamp(ulong value) => DataLibraryWindow.Timestamp(value);
        static string Intervals(string label, IReadOnlyList<TradeCoverageRange> ranges) => ranges.Count == 0 ? "" :
            $"\n{label} ({ranges.Count}) · {Stamp(ranges[0].StartNanoseconds)} – {Stamp(ranges[0].EndNanoseconds)}" +
            (ranges.Count > 1 ? " (first)" : "");
        var end = item.DeclaredEnd is { } value ? Stamp(value) : "unknown end";
        var evidence = item.CoverageChecked
            ? Intervals("Exchange coverage", item.Coverage) + Intervals("Quiet", item.Quiet) +
                Intervals("Interruption", source.Interruptions) +
                Intervals("Known closure", source.KnownClosures) + Intervals("Unconfirmed edge", source.UnconfirmedEdges)
            : "\nCoverage unconfirmed";
        return $"{status} · receive {Stamp(item.DeclaredStart)} – {end} UTC{evidence}" +
            (identify ? $"\n{item.Path}" : "");
    }
}
