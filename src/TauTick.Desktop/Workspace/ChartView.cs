using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using TauTick.MarketData;
using TauTick.Desktop.Studies;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TauTick.Charting;
using TauTick.UI;

namespace TauTick.Desktop.Workspace;

internal sealed class ChartView : UserControl
{
    private readonly ChartDocument _document;
    private readonly ChartToolbar _toolbar = new();
    private readonly TextBlock _summary = new() { Name = "DatasetSummary", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _status = new() { Name = "LoadStatus", FontSize = 11 };
    private readonly TextBlock _error = new() { Name = "LoadError", Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly StackPanel _legend = new() { Spacing = 2 };
    private readonly WrapPanel _transport = new();
    private readonly TextBlock _interval = new() { Name = "ReplayRange", FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _clock = new() { Name = "ReplayClock", FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button _select, _start, _end, _play, _pause, _stop, _overview;
    private WorkspaceSource? _shownSource;
    private bool _refreshing;
    private bool _attached;

    internal ChartView(ChartDocument document, Func<Control?>? commands = null)
    {
        _document = document;
        Chart = new BarChart { Name = "BarChart", Focusable = true };
        document.SurfaceCreated(Chart);
        _toolbar.ShowContractYear = false;
        Chart.BarClicked += document.Pick;
        _select = ReplayButton("Select range", "SelectRange", () => document.BeginPick(RangePick.First));
        _start = ReplayButton("Adjust start", "AdjustStart", () => document.BeginPick(RangePick.AdjustStart));
        _end = ReplayButton("Adjust end", "AdjustEnd", () => document.BeginPick(RangePick.AdjustEnd));
        _play = ReplayButton("Play", "Play", document.Play);
        _pause = ReplayButton("Pause", "Pause", document.Pause);
        _stop = ReplayButton("Stop", "Stop", document.Stop);
        _overview = ReplayButton("Overview", "Overview", document.Overview);
        _toolbar.IndicatorsRequested += (_, _) => document.OpenIndicators();
        var indicatorMenu = new MenuItem { Header = "Indicators… (Ctrl+I)" };
        indicatorMenu.Click += (_, _) => document.OpenIndicators();
        Chart.ContextMenu = new ContextMenu { ItemsSource = new[] { indicatorMenu } };
        if (commands?.Invoke() is { } menu) _toolbar.AdditionalContent = menu;
        var header = new StackPanel { Spacing = 2, Margin = new(6, 3), Children = { _toolbar, _summary, _status, _error, _notice, _transport, _interval, _clock, _legend } };
        var panel = new DockPanel();
        DockPanel.SetDock(header, Avalonia.Controls.Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(Chart);
        Content = panel;
        _toolbar.OpenRequested += async (_, _) => { document.Activate?.Invoke(); await document.Session.OpenAsync(); };
        _toolbar.FitRequested += (_, _) => { document.Activate?.Invoke(); document.FitToData(); };
        AddHandler(PointerPressedEvent, (_, _) => document.Activate?.Invoke(), RoutingStrategies.Tunnel, true);
        AddHandler(GotFocusEvent, (_, _) => document.Activate?.Invoke(), RoutingStrategies.Bubble, true);
        KeyDown += async (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Control) return;
            if (e.Key == Key.O && _toolbar.CanOpen)
            {
                e.Handled = true;
                document.Activate?.Invoke();
                await document.Session.OpenAsync();
            }
            else if (e.Key == Key.I) { e.Handled = true; document.OpenIndicators(); }
            else if (e.Key == Key.D0)
            {
                e.Handled = true;
                document.FitToData();
            }
        };
        Refresh();
    }

    private Button ReplayButton(string label, string id, Action action)
    {
        var button = new Button { Content = label, Classes = { "tau", "tauCompact" }, Margin = new Thickness(0, 0, 4, 0) };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => { _document.Activate?.Invoke(); action(); };
        _transport.Children.Add(button);
        return button;
    }

    private void RefreshTransport()
    {
        var source = _document.Session.Source;
        var range = _document.Selection;
        var frame = _document.Frame;
        var picking = _document.Picking;
        Chart.PickingBars = picking != RangePick.None;
        Chart.HighlightRange(range is null ? null : new(range.StartUtc.Ticks, range.EndUtc.Ticks));
        _transport.IsVisible = source?.Day is not null;
        _start.IsEnabled = _end.IsEnabled = range is not null;
        _play.IsEnabled = range is not null && frame?.State is not (PlaybackState.Playing or PlaybackState.Preparing);
        _pause.IsEnabled = frame?.State == PlaybackState.Playing;
        _stop.IsEnabled = frame?.State is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Ended;
        _overview.IsEnabled = frame is not null || picking != RangePick.None;
        var prompt = picking switch
        {
            RangePick.First => "Click the first M5 candle.",
            RangePick.Last => "Click the last M5 candle, or play this candle.",
            RangePick.AdjustStart => "Click the new first candle.",
            RangePick.AdjustEnd => "Click the new last candle.",
            _ => ""
        };
        _interval.IsVisible = source is not null;
        _interval.Text = source?.Day is null ? "Event replay requires the underlying MBO recording."
            : (range is null ? "" : $"[{range.StartUtc:yyyy-MM-dd HH:mm}, {range.EndUtc:yyyy-MM-dd HH:mm}) UTC  ") + prompt;
        _clock.IsVisible = frame is not null;
        _clock.Text = frame switch
        {
            null => "",
            { State: PlaybackState.Preparing } => "Preparing the opening book…",
            { Error: { } error } => error,
            _ => $"{frame.State} · {ReplayFrame.LocalClock(frame.Clock)} · record {frame.Cursor?.Record ?? 0} · book {frame.Depth} · bid {Level(frame.Bid)} · ask {Level(frame.Ask)}"
        };
    }

    private static string Level(BookLevel? level) => level is { } v ? $"{v.Quantity} @ {v.PriceNanos / 1_000_000_000m}" : "—";

    internal BarChart Chart { get; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_attached) return;
        _attached = true;
        _document.Changed += Refresh;
        _document.Studies.Changed += RefreshStudies;
        _document.FitRequested += Chart.FitToData;
        Chart.ViewportChanged += RangeChanged;
        if (!_document.IsWorkspaceHosted) _document.WindowOwner = GetWindow;
        _document.SurfaceCreated(Chart);
        Refresh();
        RefreshStudies();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _document.Changed -= Refresh;
        _document.Studies.Changed -= RefreshStudies;
        _document.FitRequested -= Chart.FitToData;
        Chart.ViewportChanged -= RangeChanged;
        if (_document.WindowOwner == GetWindow) _document.WindowOwner = null;
        _shownSource = null;
        Chart.ClearDataset();
        base.OnDetachedFromVisualTree(e);
    }

    private void RefreshStudies()
    {
        Chart.SetStudies(_document.Studies.Visuals);
        var rows = _legend.Children;
        var instances = _document.Studies.Instances;
        for (int i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            if (i >= rows.Count || ((StudyLegendRow)rows[i]).Instance != instance)
            {
                var existing = rows.OfType<StudyLegendRow>().FirstOrDefault(row => row.Instance == instance);
                if (existing is null) rows.Insert(i, new StudyLegendRow(_document, instance));
                else rows.Move(rows.IndexOf(existing), i);
            }
            ((StudyLegendRow)rows[i]).Refresh();
        }
        if (rows.Count > instances.Count) rows.RemoveRange(instances.Count, rows.Count - instances.Count);
    }

    private Window? GetWindow() => TopLevel.GetTopLevel(this) as Window;
    private void RangeChanged() { if (!_refreshing) _document.SetViewport(Chart.VisibleTimeRange, Chart.ManualPriceRange); }

    private void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        bool dataChanged = false;
        try
        {
            var session = _document.Session;
            if (!ReferenceEquals(Chart.Dataset, _document.Dataset) || !ReferenceEquals(_shownSource, session.Source))
            {
                dataChanged = true;
                bool sameRecording = session.Source?.Day is not null && ReferenceEquals(_shownSource, session.Source);
                _shownSource = session.Source;
                if (_document.Dataset is { } data) Chart.SetDataset(data, session.Source?.Extent, sameRecording);
                else if (session.Source is { } source) Chart.SetEmptyTimeRange(source.Extent, FiveMinuteBars.Width, sameRecording);
                else Chart.ClearDataset();
            }
            if (_document.VisibleTimeRange is { } range && !Equals(Chart.VisibleTimeRange, range)) Chart.TryRestoreTimeRange(range);
            if (_document.ManualPriceRange != Chart.ManualPriceRange) Chart.TryRestorePriceRange(_document.ManualPriceRange);
            _toolbar.CanOpen = !session.IsBusy && !session.IsClosed && !_document.IsRestoring;
            _toolbar.CanFit = _document.Extent is not null && !session.IsClosed;
            var observations = _document.Frame is { } frame ? frame.Intervals : session.Source?.Intervals;
            Chart.SetIntervals(observations);
            _summary.Text = session.Source?.Summary(observations) ?? (session.Dataset is { } accepted ? DatasetSummary.Format(accepted) : "No dataset loaded.");
            RefreshTransport();
            ToolTip.SetTip(_summary, _summary.Text);
            _status.Text = _document.IsRestoring && !session.IsBusy ? "Waiting to verify saved input…" : session.Status;
            _status.IsVisible = session.IsBusy || session.Error is not null || session.Dataset is null;
            _error.Text = session.Error;
            _error.IsVisible = session.Error is not null;
            _notice.Text = _document.Notice;
            _notice.IsVisible = _document.Notice is not null;
        }
        finally { _refreshing = false; }
        if (dataChanged) RefreshStudies();
    }
}
