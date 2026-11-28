using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TauTick.MarketData;

namespace TauTick.ReplayInspector;

public partial class InspectorWindow : Window
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly List<Task> retiring = [];
    private InspectorRun? active, pending;
    private InspectorFrame? displayed;
    private long selected = 99_000_000_000;
    private bool closing, drained;

    public InspectorWindow()
    {
        InitializeComponent();
        Replay.Click += (_, _) => Switch(InspectorSource.Fixture);
        Trades.Click += (_, _) => Switch(InspectorSource.Trades);
        Live.Click += (_, _) => Switch(InspectorSource.Feed);
        Open.Click += async (_, _) => await PickRecording();
        CloseSource.Click += (_, _) => Clear();
        Apply.Click += (_, _) => SelectPrice();
        Price.KeyDown += (_, e) => { if (e.Key == Key.Enter) SelectPrice(); };
        Play.Click += (_, _) => { active?.Play(true); Refresh(); };
        Pause.Click += (_, _) => { active?.Play(false); Refresh(); };
        Step.Click += (_, _) => { active?.Step(); Refresh(); };
        refresh.Tick += (_, _) => Refresh();
        Opened += (_, _) => { Switch(InspectorSource.Fixture); refresh.Start(); };
        Closing += async (_, e) =>
        {
            if (drained) return;
            e.Cancel = true;
            if (closing) return;
            closing = true;
            IsEnabled = false;
            refresh.Stop();
            Clear();
            await Task.Yield();
            await Task.WhenAll(retiring);
            drained = true;
            Close();
        };
    }

    private async Task PickRecording()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open daily MBO recording",
                FileTypeFilter = [new("Databento MBO recordings") { Patterns = ["*.dbn.zst"] }]
            });
            if (files.Count == 0 || closing) return;
            string path = files[0].TryGetLocalPath() ?? throw new IOException("Select a local recording.");
            string? symbol = Symbol.Text?.Trim();
            Switch(new InspectorSource(System.IO.Path.GetFileName(path), path,
                string.IsNullOrEmpty(symbol) ? null : symbol));
        }
        catch (Exception error) { Notice.Text = error.Message; }
    }

    private void Retire(InspectorRun? run)
    {
        if (run is not null) retiring.Add(run.StopAsync());
        retiring.RemoveAll(task => task.IsCompletedSuccessfully);
    }

    private void Switch(InspectorSource source)
    {
        active?.Play(false);
        Retire(pending);
        pending = new InspectorRun(source, selected);
        Notice.Text = $"Opening {source.Label}…";
        Refresh();
    }

    private void Clear()
    {
        Retire(pending);
        Retire(active);
        active = pending = null;
        displayed = null;
        Identity.Text = "No session";
        EventPosition.Text = Clocks.Text = Quotes.Text = Quantities.Text = LastTrade.Text = Candle.Text = null;
        Chart.ClearDataset();
        Notice.Text = null;
        Refresh();
    }

    private void SelectPrice()
    {
        const decimal scale = 1_000_000_000m;
        if (!decimal.TryParse(Price.Text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) || value < long.MinValue / scale || value > long.MaxValue / scale
            || (Price.Text?.Split('.') is [_, var fraction] && fraction.Length > 9))
        {
            Notice.Text = "Enter a price with up to nine decimal places (for example 99.25).";
            return;
        }
        selected = (long)(value * scale);
        active?.Select(selected);
        pending?.Select(selected);
        Notice.Text = null;
    }

    private void Refresh()
    {
        if (pending is not null)
        {
            var candidate = pending.Read();
            if (candidate.Error is not null || candidate.Frame is { Cursor: null, Ended: true })
            {
                Notice.Text = candidate.Error ?? "No complete event for this contract.";
                Retire(pending);
                pending = null;
            }
            else if (candidate.Frame?.Cursor is not null)
            {
                Retire(active);
                active = pending;
                pending = null;
                Notice.Text = null;
            }
        }
        var state = active?.Read() ?? default;
        var frame = state.Frame;
        if (frame is not null && !ReferenceEquals(frame, displayed))
        {
            Draw(frame);
            displayed = frame;
        }
        bool canReplay = pending is null && frame is { Source.Live: false, Ended: false } && state.Error is null;
        Step.IsEnabled = Play.IsEnabled = canReplay && !state.Playing && !state.Stepping;
        Pause.IsEnabled = canReplay && state.Playing;
        CloseSource.IsEnabled = pending is not null || active is not null;
        Transport.Text = state.Error is not null ? "Source failed" : frame is null ? "" :
            frame.Ended ? (frame.Source.Live ? "Disconnected · end of feed" : "End of recording") :
            frame.Source.Live ? "Connected · following" : state.Playing ? "Playing" :
            state.Stepping ? "Finishing event" : "Paused";
        if (state.Error is not null && pending is null) Notice.Text = state.Error;
    }

    private void Draw(InspectorFrame f)
    {
        var cursor = f.Cursor!.Value;
        Identity.Text = $"{f.Source.Label}  /  {f.Symbol}  ·  ID {f.Instrument}";
        EventPosition.Text = $"Record {cursor.Record}   ·   Sequence {cursor.Sequence}   ·   {(cursor.IsSnapshot ? "Snapshot" : "Event")}   ·   Depth {f.Depth}";
        Clocks.Text = $"Exchange {Clock(cursor.EventNanoseconds)}   ·   Receive {Clock(cursor.ReceiveNanoseconds)}{(cursor.ReceiveTimeUnreliable ? " (unreliable)" : "")}";
        Quotes.Text = $"Best bid  {Quote(f.Bid)}     Best offer  {Quote(f.Ask)}";
        Quantities.Text = $"At {FormatPrice(f.Price)}   ·   Bid {Qty(f.BidQuantity)}   ·   Offer {Qty(f.AskQuantity)}";
        LastTrade.Text = f.Trade is { Print: var print } ? $"Latest trade   {FormatPrice(print.PriceNanos)} × {print.Quantity}   ·   record {print.Position.Record}" : "Latest trade   —";
        var bar = f.Candle?.Values;
        Candle.Text = f.Candle is null ? "15 s candle   ·   Interval unavailable (missing exchange time)" :
            bar is null ? "15 s candle   ·   No observed trades in this interval" :
            FormattableString.Invariant($"15 s candle   {bar.StartUtc:HH:mm:ss} UTC   ·   O {bar.Open}   H {bar.High}   L {bar.Low}   C {bar.Close}   V {bar.Volume}");
        if (f.Candle is { } interval) Candle.Text += $"   ·   Coverage {interval.Coverage}   ·   {(interval.IsClosed ? "Closed" : "Forming")}";
        if (bar is null) Chart.ClearDataset();
        else if (displayed?.Candle?.Values != bar || displayed.Source != f.Source)
            Chart.SetDataset(new BarDataset(new(f.Symbol, f.Source.Path is null ? "Synthetic" : "GLBX", InstrumentKind.GenericSymbol),
                new(f.Source.Label, f.Source.Path is null ? "Synthetic" : "GLBX.MDP3", "MBO", f.Source.Label), [bar]));

        static string Qty(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "unavailable";
        static string Quote(BookLevel? level) => level is { } l ? $"{FormatPrice(l.PriceNanos)} × {l.Quantity}" : "—";
        static string Clock(ulong ns) => ns == ulong.MaxValue ? "unavailable" : $"{ns} ns";
    }

    private static string FormatPrice(long nanos) => (nanos / 1_000_000_000m).ToString(CultureInfo.InvariantCulture);
}
