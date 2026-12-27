using Avalonia.Controls;
using Avalonia.Input;
using TauTick.Adapters.Databento;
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

    public HistoryPickerWindow(string root, ChartTimeframe timeframe)
    {
        this.root = root;
        this.timeframe = timeframe;
        Title = "TauTick — Data Library · Open chart";
        Width = 680; Height = 800; MinWidth = 440; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = picker;
        picker.FoldersRequested += async () =>
        {
            await new DataLibraryWindow(root).ShowDialog(this);
            if (!lifetime.IsCancellationRequested) await Refresh();
        };
        picker.OpenRequested += (contract, dates) =>
        {
            if (Preview(contracts[contract], dates).Selection is { } selection)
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
            // After a pointer click, X11 can leave keyboard input with the disabled
            // owner even though the filter has logical focus. Request activation once,
            // while that owner is still active, never on catalog completion.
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
            var calendars = await Task.Run(() => DesktopStorage.History(root).RecordingCalendars(stop), stop);
            if (stop.IsCancellationRequested) return;
            contracts.Clear();
            foreach (var calendar in calendars)
            foreach (var period in calendar.StartingPoints)
            {
                string maturity = calendar.Maturity?.ToString("yyyy-MM") ?? "short code";
                string navigation = calendar.StartingPoints.Count > 1 ? "Go to " : "";
                var label = $"{calendar.Contract.Symbol} · ID {calendar.Contract.Id} · {maturity} · " +
                    $"{navigation}{FormatDates(period.First, period.Last)}";
                var item = new PickerContract(calendar.Contract.Symbol, label, calendar.Maturity == null,
                    period.First, day => Describe(calendar, day), dates => Describe(calendar, dates));
                contracts.Add(item, calendar);
            }
            picker.ShowContracts(contracts.Keys.ToArray(), ChartTimeframes.Choices.Select(t => t.ToString()).ToArray(),
                timeframe.ToString());
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            picker.ShowContracts([], [timeframe.ToString()], timeframe.ToString());
            picker.ShowError($"Cannot read the catalog. Check local storage and reopen. {ex.Message}");
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
    }

    private static CalendarPreview Preview(RecordingCalendar calendar, PickerDates dates) =>
        calendar.Preview(new(dates.First, dates.Last),
            dates.Year.Length == 4 && dates.Year.All(char.IsAsciiDigit) ? int.Parse(dates.Year) : null, dates.Choices);

    private static string FormatDates(DateOnly first, DateOnly last) =>
        first == last ? $"{first:yyyy-MM-dd}" : $"{first:yyyy-MM-dd} – {last:yyyy-MM-dd}";

    private static PickerPreview Describe(RecordingCalendar calendar, PickerDates dates)
    {
        var preview = Preview(calendar, dates);
        var prompts = preview.Conflicts.Select(day => new SourcePrompt(day,
            [.. calendar.Days[day].Where(s => s.Available).Select(s => new SourceChoice(s.Inventory.Path, Description(s))),
                new("", "Omit this day · leave a gap")])).ToArray();
        string period = FormatDates(dates.First, dates.Last);
        var files = preview.Included;
        string year = dates.Year.Length == 4 ? $"year {dates.Year}" : "year unresolved";
        var summary = $"{calendar.Contract.Symbol} · ID {calendar.Contract.Id}" +
            (calendar.Maturity == null ? $" · {year}" : "") + $" · {period} UTC · {dates.Timeframe}\n" +
            $"{Count(files.Count, "recording")} · {Count(preview.MissingDays, "missing day")} · " +
            Count(files.Sum(s => s.Inventory.Gaps.Count), "checked gap") +
            $" · {files.Count(s => !s.Inventory.CoverageChecked)} provisional";
        if (preview.Problem != null) summary += "\n" + preview.Problem;
        if (preview.PossibleReuse) summary += "\nPossible late trade or symbol reuse at expiry. Checked on open.";
        return new(summary, preview.Selection != null, prompts);
    }

    private static DayLabel? Describe(RecordingCalendar calendar, DateOnly day)
    {
        if (!calendar.Days.TryGetValue(day, out var sources)) return null;
        var source = sources[0];
        var item = source.Inventory;
        var badge = sources.Count > 1 && sources.Any(s => s.Available) ? "Choice" : source.Ambiguous ? "Map?" :
            item.Availability == RecordingAvailability.Missing ? "Missing" :
            item.Availability == RecordingAvailability.Changed ? "Changed" :
            !item.CoverageChecked ? "Header" : item.Gaps.Count > 0 ? "Gaps" :
            item.Quiet.Count > 0 ? "Quiet" : "Checked";
        return new(badge, string.Join("\n", sources.Select(Description)));
    }

    private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    private static string Description(CalendarSource source)
    {
        var item = source.Inventory;
        var status = source.Ambiguous ? "Ambiguous mapping" : item.Availability switch
        {
            RecordingAvailability.Missing => "Missing or unreadable",
            RecordingAvailability.Changed when !source.Available => "Changed · rescan",
            RecordingAvailability.Changed => "Changed · verify on load",
            _ => item.Availability.ToString()
        };
        var evidence = item.CoverageChecked
            ? $"Checked · {Count(item.Coverage.Count, "covered interval")} · {Count(item.Quiet.Count, "quiet interval")} · {Count(item.Gaps.Count, "gap")}"
            : "Provisional header · coverage unknown";
        var cache = item.MinutesCached ? "Cached candles" : "No cached candles";
        var end = item.DeclaredEnd is { } value ? DataLibraryWindow.Timestamp(value) : "unknown end";
        return $"{status} · {evidence} · {cache} · {DataLibraryWindow.Timestamp(item.DeclaredStart)} to {end} UTC · {item.Path}";
    }
}
