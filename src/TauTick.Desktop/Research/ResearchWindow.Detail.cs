using System.Globalization;
using TauTick.Charting;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Research;

internal partial class ResearchWindow
{
    private ActivityBar? inspected;

    private void DescribeActivity()
    {
        inspected = null;
        DescribeFootprint();
        Pick.IsEnabled = active.View != null && !active.Activity.IsVisible;
        ActivityInfo.Text = active.Activity.IsVisible ? "Hover to inspect observed prints. Purple marks uncertain boundaries." : "";
        SessionCoverage.Text = string.Join("\n", active.Activity.View.Series.Sessions.Select(s =>
            $"{s.Start:yyyy-MM-dd HH:mm} UTC · warmup {s.Warmup?.ToString() ?? "not needed"} · selection {s.Selection}"));
    }

    private void InspectActivity(ActivityBar bar)
    {
        inspected = bar;
        ActivityInfo.Text = $"Session {Zone.Format(bar.Session)} · prints {bar.Prints} · volume {bar.Volume} · {(bar.Partial ? "partial" : "threshold met")}\n" +
            $"Coverage from session open · {bar.Coverage}{(bar.Coverage == TradeCoverageStatus.Complete ? "" : " · uncertain boundaries")}\n" +
            $"Open {bar.Open}   High {bar.High}   Low {bar.Low}   Close {bar.Close}\n" +
            $"First {Zone.FormatNanoseconds(bar.First.Print.Position.EventNanoseconds)} · record {bar.First.Print.Position.Record}\n" +
            $"Last {Zone.FormatNanoseconds(bar.Last.Print.Position.EventNanoseconds)} · record {bar.Last.Print.Position.Record}\n" +
            string.Join("\n", bar.Levels.Rows.Reverse().Select(l =>
                $"{l.PriceNanos / 1e9m}    {l.SellVolume} × {l.BuyVolume}   ?{l.UnknownVolume}"));
    }

    private ResearchInput SelectedInput() => Current.Input.Source == null
        ? Current.Input : Current.Input.WithTickSize(OptionalPrice(Tick));

    private void WireDetail()
    {
        Drill.Click += (_, _) => Run("Preparing selected interval", async stop =>
        {
            var (start, end) = Selection();
            var width = Widths[InspectWidth.SelectedIndex];
            int target = Target.SelectedIndex;
            var input = Current.Input;
            var view = await Task.Run(() => history.Inspect(input, start, end, width, stop), stop);
            stop.ThrowIfCancellationRequested();
            var pane = target switch { 0 => active, 1 => AddPane(), _ => panes[target - 2] };
            pane.Open(view, inherit: active.Draft);
            ActivatePane(pane, completed: true);
            await RefreshInventory(input.Instrument.Symbol, stop);
        });
        LoadDetail.Click += (_, _) => Run($"Loading {Kind.SelectedItem} · may require decoding and warmup", async stop =>
        {
            var (start, end) = Selection();
            var kind = (DetailKind)Kind.SelectedIndex;
            var view = kind == DetailKind.Footprint ? Current with { Input = SelectedInput() } : Current;
            long row = kind == DetailKind.Footprint ? view.Input.RowSize(Number(Grouping)) : 1;
            var detail = await Task.Run(() => history.Prepare(view, kind, start, end, row, stop), stop);
            stop.ThrowIfCancellationRequested();
            await active.Replace(kind, start, end, detail, stop);
            DescribeDetail();
            await RefreshInventory(view.Input.Instrument.Symbol, stop);
        });
        Unload.Click += (_, _) => Run("Unloading", async stop =>
        {
            var (start, end) = Selection();
            await active.Replace((DetailKind)Kind.SelectedIndex, start, end, null, stop);
            DescribeDetail();
        });
        ToggleRows.Click += (_, _) =>
        {
            active.ShowRows = !active.ShowRows;
            active.RenderDetail();
            DescribeFootprint();
        };
        TickBars.Click += (_, _) => Activity(ActivityKind.Tick);
        RangeBars.Click += (_, _) => Activity(ActivityKind.Range);
        TimeBars.Click += (_, _) => { Cancel(); active.TimeBars(); DescribeActivity(); };
    }

    private void Activity(ActivityKind kind) => Run("Building bars from session open", async stop =>
    {
        var (start, end) = Selection();
        var input = Current.Input;
        var anchor = TimeOnly.ParseExact(Anchor.Text!, "HH:mm", CultureInfo.InvariantCulture);
        int size = Number(SizeInput), grouping = Number(Grouping);
        long tick = SelectedInput().TickNanos;
        var values = await Task.Run(() => history.Activity(input, start, end, anchor, kind, size, tick, grouping, stop), stop);
        stop.ThrowIfCancellationRequested();
        ClearPick();
        active.ShowActivity(values, $"{size} {kind} · {anchor:HH:mm} UTC");
        DescribeActivity();
        await RefreshInventory(input.Instrument.Symbol, stop);
    });

    private void DescribeFootprint()
    {
        ToggleRows.Content = active.ShowRows ? "Hide footprint" : "Show footprint";
        var hint = !active.Chart.IsVisible || !active.ShowRows ? "" :
            active.Chart.CrowdedFootprintRows ? "Footprint loaded. Stretch the price axis to separate rows. " :
            "Zoom for Bid × Ask. ";
        DetailHint.Text = hint + "Depth shows resting bids in green, asks in red and gaps in purple.";
    }

    private void DescribeDetail()
    {
        DescribeFootprint();
        var loaded = new List<string>();
        foreach (var slice in active.Detail.OrderBy(d => d.Start))
        {
            loaded.Add($"{slice.Kind} · {Zone.Format(slice.Start)} – {Zone.Format(slice.End)}");
            if (slice.Coverage is { } coverage && !coverage.Any(r => r.StartNanoseconds <= HistoryProjection.Nanos(slice.Start)
                && r.EndNanoseconds >= HistoryProjection.Nanos(slice.End))) loaded.Add("Incomplete coverage · observed prints only");
            if (slice.Trades is { } trades)
                loaded.Add($"{trades.Count:N0} observed executions");
            if (slice.Depth is { } depth)
                loaded.Add($"{depth.Count:N0} samples · {depth.Count(d => d.HasGap)} with gaps");
        }
        LoadedDetail.Text = "Loaded detail\n" + (loaded.Count == 0 ? "None" : string.Join("\n", loaded));
        active.Tape.Zone = Zone;
        Tape.ItemsSource = active.Tape;
        Tape.IsVisible = active.Tape.Count != 0;
    }

    internal static string DepthLine(LiquidityColumn column, DisplayTimeZone? zone = null)
    {
        string Side(IReadOnlyList<BookLevel> levels) => levels.Count == 0 ? "empty" :
            string.Join("  ", levels.Select(l => $"{l.PriceNanos / 1e9m} × {l.Quantity}"));
        var depth = column.Depth;
        var at = (zone ?? DisplayTimeZone.Utc).Format(column.End);
        if (depth.Status != DepthStatus.Available) return $"{at}   Depth unavailable · {depth.Status}";
        return $"{at}   {(column.HasGap ? "Gap within interval   " : "")}Bid {Side(depth.Bids)}   Ask {Side(depth.Asks)}";
    }
}
