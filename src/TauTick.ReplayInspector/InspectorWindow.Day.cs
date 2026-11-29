using System.Globalization;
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
        Chart.BarClicked += ChooseBar;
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
            Notice.Text = "Preparing interval…";
            Refresh();
        };
        Back.Click += (_, _) =>
        {
            CancelDayLoad();
            StopReplay();
            Notice.Text = null;
            Refresh();
        };
    }

    internal Task OpenDayAsync(InspectorSource source)
    {
        CancelDayLoad();
        Retire(pending);
        pending = null;
        active?.Play(false);
        dayLoad = new CancellationTokenSource();
        var load = LoadDayAsync(source, dayLoad);
        retiring.Add(load);
        Refresh();
        return load;
    }

    private async Task LoadDayAsync(InspectorSource source, CancellationTokenSource request)
    {
        Notice.Text = $"Opening day from {source.Label}…";
        try
        {
            var result = await Task.Run(async () =>
            {
                using var stream = source.OpenStream();
                var (overview, hit) = await cache.OpenAsync(stream, source.Symbol, request.Token);
                bool synthetic = source.Path is null;
                var data = overview.Project(new(overview.Symbol, synthetic ? "Synthetic" : "GLBX", InstrumentKind.GenericSymbol),
                    new(synthetic ? "Synthetic" : "Databento", synthetic ? "Synthetic" : "GLBX.MDP3", "MBO",
                        source.Label, overview.InstrumentId.ToString(CultureInfo.InvariantCulture)));
                return (overview, hit, data);
            }, request.Token);
            if (dayLoad != request) return;
            StopReplay();
            day = result.overview;
            daySource = source;
            selection = null;
            dayTitle = $"{day.Symbol}  ·  ID {day.InstrumentId}  ·  {day.StartUtc:yyyy-MM-dd} UTC  ·  {source.Label}";
            Identity.Text = dayTitle;
            SelectedInterval.Text = result.data is null ? "No priced intervals in this day." : "Select a priced candle on the chart.";
            var range = new ChartTimeRange(day.StartUtc.Ticks, day.StartUtc.AddDays(1).Ticks);
            if (result.data is null) Chart.SetEmptyTimeRange(range, RecordedDay.Width);
            else Chart.SetDataset(result.data, range);
            Notice.Text = result.hit ? "Day opened from cache." : "Day imported and cached.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) { if (dayLoad == request) Notice.Text = error.Message; }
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
        SelectedInterval.Text = FormattableString.Invariant($"Historical  {bar.StartUtc:HH:mm:ss}–{bar.EndUtc:HH:mm:ss} UTC   ·   O {bar.Open}   H {bar.High}   L {bar.Low}   C {bar.Close}   V {bar.Volume}   ·   Coverage {interval.Coverage}");
        Notice.Text = null;
        Refresh();
    }

    private void StopReplay()
    {
        Retire(pending);
        Retire(active);
        active = pending = null;
        displayed = null;
        Chart.SetPriceMarker(null);
        EventPosition.Text = Clocks.Text = Quotes.Text = Quantities.Text = LastTrade.Text = Candle.Text = Signal.Text = null;
        if (day is not null) Identity.Text = dayTitle;
    }

    private void LeaveDay()
    {
        day = null;
        daySource = null;
        selection = null;
        dayTitle = null;
    }
}
