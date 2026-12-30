using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using TauTick.Charting;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Research;

internal sealed class ResearchPane
{
    // Null means the field still follows the chart. Even an empty edit, or
    // picking the entire provisional range, is an explicit choice.
    internal sealed class Edits
    {
        public (string From, string Until)? Range { get; set; }
        public string? Tick { get; set; }
        public string? Year { get; set; }
    }

    private sealed record Saved(HistoryView View, ChartTimeRange? Range, ChartPriceRange? Price,
        IReadOnlyList<DetailSlice> Detail, DetailTape Tape, DateTimeOffset From, DateTimeOffset Until, bool ShowRows,
        (DateTimeOffset Time, decimal Price)? Marker, Edits Draft,
        (ActivityView View, string? Title)? Activity);
    private readonly Stack<Saved> previous = [];
    private readonly TextBlock title = new() { Margin = new(6, 2), TextTrimming = TextTrimming.CharacterEllipsis };
    public BarChart Chart { get; } = new();
    public ActivityChart Activity { get; } = new() { IsVisible = false };
    public Grid Container { get; } = new() { RowDefinitions = new("Auto,*") };
    public HistoryView? View { get; private set; }
    public IReadOnlyList<DetailSlice> Detail { get; private set; } = [];
    public DetailTape Tape { get; private set; } = new();
    public DateTimeOffset From, Until;
    public bool ShowRows = true;
    public Edits Draft { get; private set; } = new();
    public bool CanGoBack => previous.Count != 0;
    public string Name { get; }

    public ResearchPane(int number)
    {
        Name = $"Chart {number}";
        title.Text = "Register a folder of daily MBO recordings or open a minute CSV.";
        AutomationProperties.SetAutomationId(Chart, $"ResearchChart{number}");
        Grid.SetRow(Chart, 1);
        Grid.SetRow(Activity, 1);
        Container.Children.Add(title);
        Container.Children.Add(Chart);
        Container.Children.Add(Activity);
    }

    public void Open(HistoryView view, bool append = false, Edits? inherit = null)
    {
        var marker = Chart.PriceMarker;
        if (!append && View != null)
            previous.Push(new(View, Chart.VisibleTimeRange, Chart.ManualPriceRange, Detail, Tape, From, Until, ShowRows,
                marker, Draft, Activity.IsVisible ? (Activity.View, title.Text) : null));
        var range = append && Chart.VisibleTimeRange is { } visible && View != null &&
            (visible.StartUtcTicks != View.Start.Ticks || visible.EndUtcTicks != View.End.Ticks) ? visible : null;
        View = view;
        Detail = [];
        Tape = new();
        TimeBars();
        Present(Chart, view, append);
        if (!append) Draft = new() { Tick = inherit?.Tick, Year = inherit?.Year };
        if (Draft.Range == null) (From, Until) = (view.Start, view.End);
        if (append)
        {
            if (range != null) Chart.TryRestoreTimeRange(range);
            Chart.SetPriceMarker(marker);
        }
        RenderDetail();
    }

    public void TimeBars()
    {
        Activity.IsVisible = false;
        Activity.Show(new([], []));
        Chart.IsVisible = true;
        Relabel(Chart.DisplayZone);
    }

    public void Relabel(DisplayTimeZone zone)
    {
        Chart.DisplayZone = zone;
        if (Chart.IsVisible && View is { } view)
            title.Text = $"{Name}    {view.Input.Instrument.Symbol}   ·   {view.Width:g}   ·   {zone.Format(view.Start)} – {zone.Format(view.End)}" +
                (view.Provisional ? "   ·   provisional prefix" : "");
    }

    public void ShowActivity(ActivitySeries values, string description)
    {
        title.Text = $"{Name}    {description}   ·   {values.Bars.Count:N0} bars   ·   gold dot = partial   ·   purple = uncertain   ·   wheel to zoom";
        Chart.IsVisible = false;
        Activity.IsVisible = true;
        Activity.Show(values);
    }

    public void Back()
    {
        if (!previous.TryPop(out var saved)) return;
        Open(saved.View, true);
        if (saved.Range != null) Chart.TryRestoreTimeRange(saved.Range);
        Chart.TryRestorePriceRange(saved.Price);
        Chart.SetPriceMarker(saved.Marker);
        Draft = saved.Draft;
        Tape = saved.Tape;
        (Detail, From, Until, ShowRows) = (saved.Detail, saved.From, saved.Until, saved.ShowRows);
        RenderDetail();
        if (saved.Activity is { } activity)
        {
            Activity.Restore(activity.View);
            title.Text = activity.Title;
            Chart.IsVisible = false;
            Activity.IsVisible = true;
        }
    }

    public async Task Replace(DetailKind kind, DateTimeOffset start, DateTimeOffset end, DetailSlice? slice,
        CancellationToken stop)
    {
        if (kind == DetailKind.Footprint)
        {
            long width = View!.Width.Ticks;
            start = start.AddTicks(-(start.Ticks % width));
            end = end.AddTicks((width - end.Ticks % width) % width);
        }
        var existing = Detail;
        var source = View!.Input.Source ?? throw new InvalidOperationException("Candle-only source. Executions and depth unavailable.");
        var (next, tape) = await Task.Run(() =>
        {
            var slices = existing.SelectMany(d => d.Remove(kind, start, end, stop)).ToList();
            if (slice != null) slices.Add(slice);
            return (slices, DetailTape.Prepare(source, slices, stop));
        }, stop);
        stop.ThrowIfCancellationRequested();
        if (slice?.Kind == DetailKind.Footprint) ShowRows = true;
        Detail = next;
        Tape = tape;
        RenderDetail();
    }

    public void RenderDetail()
    {
        if (View is not { } view) return;
        Chart.HighlightRange(From == view.Start && Until == view.End ? null : new(From.Ticks, Until.Ticks));
        Chart.SetLiquidity(Detail.SelectMany(d => d.Depth ?? []).ToArray());
        var prints = Detail.Where(d => d.Levels != null).SelectMany(d => d.Levels!).ToDictionary();
        var levels = prints.Count == 0 ? null : view.Rows.Select(r => prints.GetValueOrDefault(r.StartUtc, PriceLevels.Empty));
        Footprint(Chart, view, ShowRows ? levels : null);
    }

    public static void Present(BarChart chart, HistoryView view, bool preserve)
    {
        var range = new ChartTimeRange(view.Start.Ticks, view.End.Ticks);
        var bars = view.Rows.Select(b => b.Values).OfType<Bar>().ToArray();
        if (bars.Length == 0) chart.SetEmptyTimeRange(range, view.Width, preserve);
        else chart.SetDataset(new(view.Input.Instrument, view.Input.Identity, bars), range, preserve);
        chart.SetIntervals(view.Rows);
    }

    public static void Footprint(BarChart chart, HistoryView view, IEnumerable<PriceLevels>? levels, ReplayPosition? cursor = null)
    {
        var detail = levels != null && view.Input.Source is { } source ?
            new FootprintSeries(source.Cursor.SelectionRevision ?? source.Revision, source.Symbol, source.InstrumentId,
                view.Start, view.Width, cursor, [.. levels]) : null;
        chart.SetFootprints(detail != null, detail);
    }
}
