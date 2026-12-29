using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.ReplayInspector;

public partial class InspectorWindow : Window
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly List<Task> retiring = [];
    private InspectorRun? active, pending;
    private InspectorFrame? displayed;
    private string? selectedInterval, replayDetails, notice;
    private long selected = 99_000_000_000;
    private bool closing, drained;

    public InspectorWindow() : this(new RecordedDayCache(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TauTick", "RecordedDays"))) { }

    internal InspectorWindow(RecordedDayCache cache, SyntheticRecipeStore? recipes = null)
    {
        this.cache = cache;
        this.recipes = recipes ?? new SyntheticRecipeStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TauTick", "SyntheticRecipes"));
        InitializeComponent();
        UI.WindowHeader.ConfigureWindow(this);
        // Keep a usable plot when date navigation and replay observations wrap in a small window.
        InspectionArea.SizeChanged += (_, e) =>
            ReadoutScroll.MaxHeight = Math.Max(64, e.NewSize.Height - InspectionArea.RowSpacing - 160);
        ConfigureDayControls();
        ConfigureSyntheticControls();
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
            await OpenDayAsync(new DbnInspectorSource(System.IO.Path.GetFileName(path), path,
                string.IsNullOrEmpty(symbol) ? null : symbol));
        }
        catch (Exception error) { notice = error.Message; }
    }

    private void Retire(InspectorRun? run)
    {
        if (run is not null) retiring.Add(run.StopAsync());
        retiring.RemoveAll(task => task.IsCompletedSuccessfully);
    }

    private void Switch(InspectorSource source)
    {
        CancelDayLoad();
        active?.Play(false);
        Retire(pending);
        pending = new InspectorRun(source, selected);
        notice = $"Opening {source.Label}…";
        Refresh();
    }

    private void Clear()
    {
        CancelDayLoad();
        StopReplay();
        LeaveDay();
        Identity.Text = "No session";
        Chart.ClearDataset();
        notice = null;
        Refresh();
    }

    private void SelectPrice()
    {
        const decimal scale = 1_000_000_000m;
        if (!decimal.TryParse(Price.Text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) || value < long.MinValue / scale || value > long.MaxValue / scale
            || (Price.Text?.Split('.') is [_, var fraction] && fraction.Length > 9))
        {
            notice = "Enter a price with up to nine decimal places (for example 99.25).";
            return;
        }
        selected = (long)(value * scale);
        active?.Select(selected);
        pending?.Select(selected);
        notice = null;
    }

    private void Refresh()
    {
        if (pending is not null)
        {
            var candidate = pending.Read();
            if (candidate.Error is not null || (pending.Interval is null && candidate.Frame is { Cursor: null, Ended: true }))
            {
                notice = candidate.Error ?? "No complete event for this contract.";
                Retire(pending);
                pending = null;
            }
            else if (candidate.Frame is not null)
            {
                Retire(active);
                if (pending.Interval is null) LeaveDay();
                displayed = null;
                active = pending;
                pending = null;
                notice = null;
            }
        }
        var state = active?.Read() ?? default;
        var frame = state.Frame;
        if (frame is not null && !ReferenceEquals(frame, displayed))
        {
            Draw(frame);
            displayed = frame;
        }
        bool canReplay = dayLoad is null && pending is null && frame is { Source.Live: false, Ended: false } && state.Error is null;
        Step.IsEnabled = Play.IsEnabled = canReplay && !state.Playing && !state.Stepping;
        Pause.IsEnabled = canReplay && state.Playing;
        CloseSource.IsEnabled = dayLoad is not null || day is not null || pending is not null || active is not null;
        CancelOpen.IsVisible = dayLoad is not null;
        FitDay.IsVisible = FitTrades.IsVisible = ReplayInterval.IsVisible = day is not null;
        DayNavigation.IsVisible = day is not null;
        FitTrades.IsEnabled = Chart.Dataset is not null;
        ReplayInterval.IsEnabled = selection is not null && pending is null && dayLoad is null;
        PriceControls.IsVisible = day is null || frame is not null;
        Back.IsVisible = day is not null && (active is not null || pending is not null);

        string transport = state.Error is not null ? "Source failed" : frame is null ? (day is null ? "" : "Browsing day") :
            frame.Ended && active?.Interval is not null ? "End of interval" :
            frame.Ended ? (frame.Source.Live ? "Disconnected · end of feed" : "End of recording") :
            frame.Source.Live ? "Connected · following" : state.Playing ? "Playing" :
            state.Stepping ? "Finishing event" : "Paused";
        if (state.Error is not null && pending is null) notice = state.Error;
        string details = string.Join(Environment.NewLine,
            new[] { transport, day is null ? null : selectedInterval, replayDetails, notice }
                .Where(text => !string.IsNullOrEmpty(text)));
        Details.Text = details.Length == 0 ? null : Environment.NewLine + details;
    }

    private void Draw(InspectorFrame f)
    {
        var cursor = f.Cursor.GetValueOrDefault();
        Identity.Text = dayTitle ?? $"{f.Source.Label}  /  {f.Symbol}  ·  ID {f.Instrument}";
        string eventPosition = f.Cursor is null ? "Record 0   ·   Before first completed event" : $"Record {cursor.Record}   ·   Sequence {cursor.Sequence}   ·   {(cursor.IsSnapshot ? "Snapshot" : "Event")}   ·   Depth {f.Depth}";
        string? clocks = f.Cursor is null ? null : $"Exchange {Clock(cursor.EventNanoseconds)}   ·   Receive {Clock(cursor.ReceiveNanoseconds)}{(cursor.ReceiveTimeUnreliable ? " (unreliable)" : "")}";
        string quotes = $"Best bid  {Quote(f.Bid)}     Best offer  {Quote(f.Ask)}";
        string quantities = $"At {FormatPrice(f.Price)}   ·   Bid {Qty(f.BidQuantity)}   ·   Offer {Qty(f.AskQuantity)}";
        string lastTrade = f.Trade is { Print: var print } ? $"Latest trade   {FormatPrice(print.PriceNanos)} × {print.Quantity}   ·   record {print.Position.Record}" : "Latest trade   —";
        var bar = f.Candle?.Values;
        string candle = f.Candle is null ? "15 s candle   ·   Interval unavailable (missing exchange time)" :
            bar is null ? "15 s candle   ·   No observed trades in this interval" :
            FormattableString.Invariant($"15 s candle   {bar.StartUtc:HH:mm:ss} UTC   ·   O {bar.Open}   H {bar.High}   L {bar.Low}   C {bar.Close}   V {bar.Volume}");
        if (f.Candle is { } interval) candle += $"   ·   Coverage {interval.Coverage}   ·   {(interval.IsClosed ? "Closed" : "Forming")}";
        string? signal = null;
        if (day is not null)
        {
            if (f.Signal is { Print: var signalPrint })
                Chart.SetPriceMarker((DateTimeOffset.UnixEpoch.AddTicks((long)(signalPrint.Position.EventNanoseconds / 100)),
                    signalPrint.PriceNanos / 1_000_000_000m));
            signal = f.Signal is { } marker
                ? $"First trade ≥ 3   ·   {FormatPrice(marker.Print.PriceNanos)} × {marker.Print.Quantity}   ·   Trade record {marker.Print.Position.Record}   ·   Event closed at {marker.VisibleAt.Record}"
                : f.Ended ? "No qualifying trade observed through this cursor." : "No qualifying trade yet.";
        }
        else if (bar is null)
        {
            if (f.Candle is { } quiet)
                Chart.SetEmptyTimeRange(new(quiet.StartUtc.Ticks, (quiet.StartUtc + quiet.Interval).Ticks),
                    quiet.Interval, preserveNavigation: displayed is not null);
            else Chart.ClearDataset();
        }
        else if (displayed?.Candle?.Values != bar || displayed.Source != f.Source)
        {
            bool localRecording = f.Source is DbnInspectorSource { Path: not null };
            Chart.SetDataset(new BarDataset(new(f.Symbol, localRecording ? "GLBX" : "Synthetic", InstrumentKind.GenericSymbol),
                new(f.Source.Label, localRecording ? "GLBX.MDP3" : "Synthetic", "MBO", f.Source.Label), [bar]), null, preserveNavigation: displayed is not null);
        }

        replayDetails = string.Join(Environment.NewLine,
            new[] { eventPosition, clocks, quotes, quantities, lastTrade, candle, signal }
                .Where(text => !string.IsNullOrEmpty(text)));

        static string Qty(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "unavailable";
        static string Quote(BookLevel? level) => level is { } l ? $"{FormatPrice(l.PriceNanos)} × {l.Quantity}" : "—";
        static string Clock(ulong ns) => ns == ulong.MaxValue ? "unavailable" : $"{ns} ns";
    }

    private static string FormatPrice(long nanos) => (nanos / 1_000_000_000m).ToString(CultureInfo.InvariantCulture);
}
