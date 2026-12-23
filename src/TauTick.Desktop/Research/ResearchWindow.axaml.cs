using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TauTick.Adapters.Databento;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Research;

internal partial class ResearchWindow : Window
{
    private static readonly string[] WidthNames = ["15 s", "M1", "M5", "M15", "M30", "H1", "H4"];
    private static readonly TimeSpan[] Widths = [TimeSpan.FromSeconds(15), .. new[] { 1, 5, 15, 30, 60, 240 }.Select(m => TimeSpan.FromMinutes(m))];
    private readonly HistoryWorkspace history;
    private readonly ResearchJournal journal;
    private readonly List<ResearchPane> panes = [];
    private ResearchPane active = null!;
    private ResearchPane? companion;
    private int serial;
    private CancellationTokenSource? pending;
    private bool switching;
    private bool writingFields;
    private bool closed;
    private DateTimeOffset? firstPick;
    private HistoryView Current => active.View ?? throw new InvalidOperationException("Load a chart first.");
    internal static string Format(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(TextBox field) =>
        UtcEntry.TryParse(field.Text, out var value) ? value : throw new ArgumentException(UtcEntry.Hint);
    private static int Number(TextBox field, int min = 1, int max = 1000000) =>
        int.TryParse(field.Text, out int n) && n >= min && n <= max ? n :
            throw new ArgumentException($"Enter a whole number from {min} to {max} for {field.Name}.");
    internal static decimal? OptionalPrice(TextBox field)
    {
        var text = field.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        // Decimal's default parser treats a comma as a thousands separator
        // even in "0,01". Never discard separators or round significant digits.
        int dot = text.IndexOf('.');
        if (dot >= 0) text = text.TrimEnd('0');
        int places = dot < 0 ? 0 : text.Length - dot - 1;
        if (places > 9 || !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value) || value.Scale != places)
            throw new ArgumentException("Use a decimal point and up to nine decimal places, without thousands separators.");
        return value;
    }

    public ResearchWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TauTick")) { }

    internal ResearchWindow(string root)
    {
        InitializeComponent();
        history = new(new(Path.Combine(root, "history")));
        journal = new(history.Library, new(Path.Combine(root, "research.sqlite")));
        OverviewWidth.ItemsSource = InspectWidth.ItemsSource = WidthNames;
        OverviewWidth.SelectedIndex = 1;
        InspectWidth.SelectedIndex = 0;
        Kind.ItemsSource = new[] { "Executions", "Bid × Ask footprint", "Resting liquidity" };
        Kind.SelectedIndex = 0;
        ActivatePane(AddPane());
        From.PropertyChanged += TrackEdit;
        Until.PropertyChanged += TrackEdit;
        Tick.PropertyChanged += TrackEdit;
        Year.PropertyChanged += TrackEdit;
        ActivePane.SelectionChanged += (_, _) =>
        {
            if (!switching && ActivePane.SelectedIndex >= 0) ActivatePane(panes[ActivePane.SelectedIndex]);
        };
        ClosePane.Click += (_, _) =>
        {
            if (panes.Count < 2) return;
            Cancel();
            panes.Remove(active);
            ActivatePane(panes[0]);
        };
        Back.Click += (_, _) => { Cancel(); active.Back(); UpdatePane(); };
        Fit.Click += (_, _) =>
        {
            if (!active.Activity.IsVisible) { active.Chart.FitToData(); return; }
            active.Activity.Show(active.Activity.View.Series);
            DescribeActivity();
        };
        Pick.Click += (_, _) =>
        {
            ClearPick();
            active.Chart.PickingBars = true;
            Status.Text = "Pick the first and last candles. Both are included.";
        };
        WireLibrary();
        WireDetail();
        WireJournal();
        CancelWork.Click += (_, _) => Cancel();
        Opened += (_, _) => Run("Reading local library", RefreshLibrary);
        Closed += (_, _) => { closed = true; Cancel(); };
    }

    private void Cancel()
    {
        if (pending == null) return;
        pending.Cancel();
        pending = null;
        Status.Text = "Canceled. Last displayed data retained.";
        CancelWork.IsEnabled = false;
    }

    private async void Run(string label, Func<CancellationToken, Task> work)
    {
        Cancel();
        using var owner = pending = new();
        Status.Text = label + "…";
        CancelWork.IsEnabled = true;
        try
        {
            await work(owner.Token);
            if (pending == owner && Status.Text == label + "…") Status.Text = "Ready";
        }
        catch (Exception ex) { if (pending == owner) Status.Text = ex.Message; }
        finally
        {
            if (pending == owner) { pending = null; CancelWork.IsEnabled = false; }
        }
    }

    private ResearchPane AddPane()
    {
        var pane = new ResearchPane(++serial);
        panes.Add(pane);
        pane.Chart.FootprintZoomChanged += () =>
        {
            if (pane == active) DescribeFootprint();
        };
        pane.Container.AddHandler(PointerPressedEvent, (_, _) =>
        {
            if (pane != active) ActivatePane(pane);
        }, RoutingStrategies.Tunnel, true);
        pane.Chart.BarClicked += bar =>
        {
            if (active != pane) return;
            if (pane.Chart.PickingBars && firstPick == null)
            {
                firstPick = bar.StartUtc;
                SetRange(bar.StartUtc, bar.EndUtc);
                Status.Text = "Pick the last candle.";
                return;
            }
            var first = firstPick ?? bar.StartUtc;
            SetRange(first < bar.StartUtc ? first : bar.StartUtc, first > bar.StartUtc ? first + bar.Interval : bar.EndUtc);
            ClearPick();
            Status.Text = "Selection updated. Choose Inspect, Journal or Open paused replay.";
        };
        pane.Activity.Inspected += bar =>
        {
            if (pane != active) return;
            ActivityInfo.Text = $"Session {bar.Session:u} · prints {bar.Prints} · volume {bar.Volume} · {(bar.Partial ? "partial" : "threshold met")}\n" +
                $"Coverage from session open · {bar.Coverage}{(bar.Coverage == TradeCoverageStatus.Complete ? "" : " · uncertain boundaries")}\n" +
                $"Open {bar.Open}   High {bar.High}   Low {bar.Low}   Close {bar.Close}\n" +
                $"First {bar.First.Print.Position.EventNanoseconds} ns · record {bar.First.Print.Position.Record}\n" +
                $"Last {bar.Last.Print.Position.EventNanoseconds} ns · record {bar.Last.Print.Position.Record}\n" +
                string.Join("\n", bar.Levels.Rows.Reverse().Select(l =>
                    $"{l.PriceNanos / 1e9m}    {l.SellVolume} × {l.BuyVolume}   ?{l.UnknownVolume}"));
        };
        return pane;
    }

    private void ActivatePane(ResearchPane pane, bool completed = false)
    {
        if (active != null && active != pane)
        {
            if (!completed) Cancel();
            ClearPick();
            companion = panes.Contains(active) ? active : null;
        }
        active = pane;
        switching = true;
        ActivePane.ItemsSource = panes.Select(p => p.Name).ToArray();
        ActivePane.SelectedIndex = panes.IndexOf(pane);
        Target.ItemsSource = new[] { "Same chart", "New chart" }.Concat(panes.Select(p => p.Name)).ToArray();
        Target.SelectedIndex = 1;
        switching = false;
        Plot.Children.Clear();
        var visible = panes.Where(p => p == active || p == companion).ToArray();
        Plot.RowDefinitions = new(visible.Length == 1 ? "*" : "*,*");
        for (int i = 0; i < visible.Length; i++)
        {
            Grid.SetRow(visible[i].Container, i);
            Plot.Children.Add(visible[i].Container);
        }
        UpdatePane();
    }

    private void UpdatePane(bool continuing = false)
    {
        if (!continuing) ClearPick();
        ClosePane.IsEnabled = panes.Count > 1;
        Back.IsEnabled = active.CanGoBack;
        Fit.IsEnabled = Replay.IsEnabled = active.View != null;
        Pin.IsEnabled = active.View?.Input.Source != null;
        Tape.IsVisible = false;
        Summary.Text = LoadedDetail.Text = "";
        DescribeActivity();
        if (active.View is not { } view) return;
        ShowFields();
        Summary.Text = $"{view.Rows.Count(r => r.Values != null):N0} priced   ·   {view.Rows.Count(r => r.IsKnownQuiet):N0} quiet   ·   " +
            $"{view.Rows.Count(r => r.Coverage == TradeCoverageStatus.Partial):N0} partial   ·   {view.Rows.Count(r => r.Coverage == TradeCoverageStatus.Missing):N0} missing   ·   " +
            (view.Input.Source is { } source ? $"{source.Segments.Count} recordings · {(source.CacheHit ? "cache hit" : "prepared")} · {source.Warning}" :
                "Candle-only CSV · executions and depth unavailable");
        DescribeSource();
        DescribeDetail();
    }

    private void ClearPick()
    {
        active.Chart.PickingBars = false;
        firstPick = null;
    }

    private void TrackEdit(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (writingFields || e.Property != TextBox.TextProperty) return;
        if (sender == Tick) active.Draft.Tick = Tick.Text ?? "";
        else if (sender == Year) active.Draft.Year = Year.Text ?? "";
        else active.Draft.Range = (From.Text ?? "", Until.Text ?? "");
    }

    private void ShowFields()
    {
        writingFields = true;
        try
        {
            var draft = active.Draft;
            From.Text = draft.Range?.From ?? Format(active.From);
            Until.Text = draft.Range?.Until ?? Format(active.Until);
            Tick.Text = draft.Tick ?? Current.Input.Instrument.TickSize?.ToString(CultureInfo.InvariantCulture);
            Year.Text = draft.Year ?? Current.Input.Instrument.ContractMonth?.Year.ToString(CultureInfo.InvariantCulture);
        }
        finally { writingFields = false; }
    }

    private void SetRange(DateTimeOffset from, DateTimeOffset until)
    {
        (active.From, active.Until) = (from, until);
        active.Draft.Range = (Format(from), Format(until));
        ShowFields();
        active.Chart.HighlightRange(from == Current.Start && until == Current.End ? null : new(from.Ticks, until.Ticks));
    }

    private (DateTimeOffset Start, DateTimeOffset End) Selection()
    {
        var start = Parse(From);
        var end = Parse(Until);
        if (start >= end || start < Current.Start || end > Current.End)
            throw new ArgumentException("Enter a nonempty interval inside the active chart.");
        SetRange(start, end);
        return (start, end);
    }
}
