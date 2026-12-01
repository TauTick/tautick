using System.Globalization;
using Avalonia.Input;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.MarketData;

namespace TauTick.ReplayInspector;

public partial class InspectorWindow
{
    private readonly RecordedDayCache cache;
    private CancellationTokenSource? dayLoad;
    private RecordedDay? day;
    private InspectorSource? daySource;
    private RecordedInterval? selection;
    private string? dayTitle;

    private void ConfigureDayControls()
    {
        BrowseSample.Click += async (_, _) => await OpenDayAsync(InspectorSource.Fixture);
        CancelOpen.Click += (_, _) =>
        {
            CancelDayLoad();
            notice = "Day opening canceled.";
            Refresh();
        };
        Chart.BarClicked += ChooseBar;
        GoTime.Click += (_, _) => JumpToTime();
        JumpTime.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; JumpToTime(); }
        };
        FitDay.Click += (_, _) => Chart.FitToData();
        FitTrades.Click += (_, _) =>
        {
            if (Chart.Dataset is { } data)
                Chart.TryRestoreTimeRange(new(data.Coverage.StartUtc.Ticks, data.Coverage.EndUtc.Ticks));
        };
        ReplayInterval.Click += (_, _) =>
        {
            if (selection is null || daySource is null) return;
            CancelDayLoad();
            StopReplay();
            pending = new InspectorRun(daySource, selected, selection);
            notice = "Preparing interval…";
            Refresh();
        };
        Back.Click += (_, _) =>
        {
            CancelDayLoad();
            StopReplay();
            notice = null;
            Refresh();
        };
    }

    internal Task OpenDayAsync(DbnInspectorSource source) => StartDayLoad(source.Label, () => source);

    private Task StartDayLoad(string label, Func<InspectorSource> resolveSource, bool saveRecipe = false)
    {
        CancelDayLoad();
        Retire(pending);
        pending = null;
        active?.Play(false);
        dayLoad = new CancellationTokenSource();
        notice = $"Opening {label}…";
        var load = LoadDayAsync(resolveSource, saveRecipe, dayLoad);
        retiring.Add(load);
        Refresh();
        return load;
    }

    private async Task LoadDayAsync(Func<InspectorSource> resolveSource, bool saveRecipe, CancellationTokenSource request)
    {
        try
        {
            var (source, result) = await Task.Run(async () =>
            {
                var input = resolveSource();
                var opened = await input.ReadDayAsync(cache, request.Token).ConfigureAwait(false);
                if (saveRecipe && input is GeneratedInspectorDay generated)
                {
                    string path = recipes.Save(generated.Recipe, request.Token);
                    opened = opened with { Notice = $"Recipe saved to {path}" };
                }
                return (input, opened);
            }, request.Token);
            if (dayLoad != request) return;
            StopReplay();
            day = result.Day;
            daySource = source;
            selection = null;
            dayTitle = FormattableString.Invariant($"{day.Symbol}  ·  ID {day.InstrumentId}  ·  {day.StartUtc:yyyy-MM-dd} UTC  ·  {source.Label}");
            Identity.Text = dayTitle;
            SetRecipeNavigation(source as GeneratedInspectorDay);
            selectedInterval = result.Data is null ? "No priced intervals in this day." : "Select a priced candle on the chart.";
            var range = new ChartTimeRange(day.StartUtc.Ticks, day.StartUtc.AddDays(1).Ticks);
            if (result.Data is null) Chart.SetEmptyTimeRange(range, RecordedDay.Width);
            else Chart.SetDataset(result.Data, range);
            notice = result.Notice;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) { if (dayLoad == request) notice = error.Message; }
        finally
        {
            if (dayLoad == request) dayLoad = null;
            request.Dispose();
            if (!closing) Refresh();
        }
    }

    private void CancelDayLoad()
    {
        dayLoad?.Cancel();
        dayLoad = null;
    }

    private void ChooseBar(Bar bar)
    {
        if (day is null) return;
        CancelDayLoad();
        StopReplay();
        selection = day.Select(bar.StartUtc);
        Chart.Highlight(bar);
        var interval = day.Bars[(int)((bar.StartUtc - day.StartUtc).Ticks / RecordedDay.Width.Ticks)];
        selectedInterval = FormattableString.Invariant($"Historical  {bar.StartUtc:HH:mm:ss}–{bar.EndUtc:HH:mm:ss} UTC   ·   O {bar.Open}   H {bar.High}   L {bar.Low}   C {bar.Close}   V {bar.Volume}   ·   Coverage {interval.Coverage}");
        notice = null;
        Refresh();
    }

    private void JumpToTime()
    {
        if (day is null) return;
        if (!TimeOnly.TryParseExact(JumpTime.Text?.Trim(), "HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time))
        {
            notice = "Enter a UTC time as HH:mm:ss (00:00:00–23:59:59) within the open day.";
            Refresh();
            return;
        }

        var interval = day.Bars[(int)(time.Ticks / RecordedDay.Width.Ticks)];
        if (interval.Values is not { } bar)
        {
            string activity = interval.IsKnownQuiet ? "Known quiet (no trades; volume 0)." : "No observed trades; volume unavailable.";
            notice = FormattableString.Invariant(
                $"No priced candle in {interval.StartUtc:HH:mm:ss}–{interval.StartUtc + interval.Interval:HH:mm:ss} UTC. {activity} Coverage {interval.Coverage}.");
            Refresh();
            return;
        }

        // Keep a closer zoom, but make an overview's target wide enough to identify.
        long span = Math.Min(TimeSpan.FromMinutes(5).Ticks,
            Chart.VisibleTimeRange is { } visible ? visible.EndUtcTicks - visible.StartUtcTicks : TimeSpan.TicksPerDay);
        long start = Math.Clamp(bar.StartUtc.Ticks + bar.Interval.Ticks / 2 - span / 2,
            day.StartUtc.Ticks, day.StartUtc.AddDays(1).Ticks - span);
        ChooseBar(bar);
        Chart.TryRestoreTimeRange(new(start, start + span));
        Chart.TryRestorePriceRange(null);
    }

    private void StopReplay()
    {
        Retire(pending);
        Retire(active);
        active = pending = null;
        displayed = null;
        Chart.SetPriceMarker(null);
        replayDetails = null;
        if (day is not null) Identity.Text = dayTitle;
    }

    private void LeaveDay()
    {
        day = null;
        daySource = null;
        selection = null;
        dayTitle = null;
        SetRecipeNavigation(null);
    }
}
