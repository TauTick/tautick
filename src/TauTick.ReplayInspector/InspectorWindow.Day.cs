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
        notice = $"Opening day from {source.Label}…";
        try
        {
            var result = await Task.Run(async () =>
            {
                using var stream = source.OpenStream();
                var (_, start, end) = DatabentoMboReader.ReadHeader(stream);
                var (recording, hit) = await cache.OpenRecordingAsync(stream, source.Symbol, request.Token);
                var overview = recording.Day;
                bool synthetic = source.Path is null;
                var instrument = synthetic ? new InstrumentIdentity(overview.Symbol, "Synthetic", InstrumentKind.GenericSymbol)
                    : FuturesContract.Resolve(new(overview.Symbol, overview.InstrumentId), source.Path, null, request.Token,
                        FuturesContract.RecordingWindow(start, end, recording));
                var data = overview.Project(instrument,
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
            selectedInterval = result.data is null ? "No priced intervals in this day." : "Select a priced candle on the chart.";
            var range = new ChartTimeRange(day.StartUtc.Ticks, day.StartUtc.AddDays(1).Ticks);
            if (result.data is null) Chart.SetEmptyTimeRange(range, RecordedDay.Width);
            else Chart.SetDataset(result.data, range);
            notice = result.hit ? "Day opened from cache." : "Day imported and cached.";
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
    }
}
