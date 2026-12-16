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

internal sealed partial class ChartView : UserControl
{
    private readonly ChartDocument _document;
    private readonly ChartToolbar _toolbar = new();
    private readonly TextBlock _summary = new() { Name = "DatasetSummary", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _status = new() { Name = "LoadStatus", FontSize = 11 };
    private readonly TextBlock _error = new() { Name = "LoadError", Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly TextBlock _seekError = new() { Text = "Enter a UTC time within the selected interval.",
        TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly Button _clearSavedReplay = new() { Content = "Clear saved replay", HorizontalAlignment = HorizontalAlignment.Left,
        Classes = { "tau", "tauCompact" } };
    private readonly StackPanel _legend = new() { Spacing = 2 };
    private readonly ReplayGroupControl _groups = new();
    private readonly WrapPanel _transport = new();
    private readonly ComboBox _timeframe = new() { Name = "Timeframe", ItemsSource = ChartTimeframes.Choices,
        MinWidth = 68, Margin = new(0, 0, 8, 0) };
    // The status depends on plot size, so changing its text must preserve the plot's height.
    private readonly TextBlock _detail = new() { Name = "FootprintStatus", FontSize = 12, Height = 18,
        TextTrimming = TextTrimming.CharacterEllipsis };
    private const string FootprintLegend = "Bid × Ask · ? unknown · * partial · † missing";
    private readonly TextBlock _interval = new() { Name = "ReplayRange", FontSize = 12, TextWrapping = TextWrapping.Wrap };
    // Reserve one line before Play so the replay status cannot shrink the plot.
    private readonly TextBlock _clock = new() { Name = "ReplayClock", FontSize = 12, Height = 18,
        TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _select, _start, _end, _play, _pause, _stop, _overview;
    private WorkspaceSource? _shownSource;
    private (ReplayOwner Owner, RecordedInterval Range)? _invalidSeek;
    private bool _refreshing;
    private bool _attached;

    internal ChartView(ChartDocument document, Func<Control?>? commands = null)
    {
        _document = document;
        AutomationProperties.SetAutomationId(_clearSavedReplay, "ClearSavedReplay");
        _clearSavedReplay.Click += (_, _) => { document.Activate?.Invoke(); document.ClearSavedReplay(); };
        _groups.CreateRequested += async () => await RequestCreateGroup();
        _groups.LeaveRequested += document.LeaveReplayGroup;
        _groups.StepRequested += document.StepReplay;
        _groups.JoinRequested += id =>
        {
            if (document.Workspace?.ReplayGroups.FirstOrDefault(g => g.GroupId == id) is { } group) document.JoinReplayGroup(group);
        };
        _groups.SeekRequested += text =>
        {
            if (document.Replay is not { CanSeek: true, Selection: { } range } owner) return;
            if (DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var clock)
                && clock >= range.StartUtc && clock <= range.EndUtc)
            {
                _invalidSeek = null;
                RefreshNotice();
                document.SeekReplay(clock);
            }
            else
            {
                _invalidSeek = (owner, range);
                RefreshNotice();
            }
        };
        Chart = new BarChart { Name = "BarChart", Focusable = true };
        WirePrices();
        document.SurfaceCreated(Chart);
        _toolbar.ShowContractYear = false;
        Chart.BarClicked += document.Pick;
        var label = new TextBlock { Text = "Timeframe", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 4, 0) };
        AutomationProperties.SetName(_timeframe, "Timeframe");
        AutomationProperties.SetAutomationId(_timeframe, "Timeframe");
        _transport.Children.Add(label);
        _transport.Children.Add(_timeframe);
        _timeframe.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && _timeframe.SelectedItem is ChartTimeframe selected) document.SetTimeframe(selected);
        };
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
        var header = new StackPanel { Spacing = 2, Margin = new(6, 3), Children = { _toolbar, _summary, _status, _error, _notice, _clearSavedReplay, _groups, _seekError, _transport, _interval, _clock, _prices, _detail, _legend } };
        var panel = new DockPanel();
        DockPanel.SetDock(header, Avalonia.Controls.Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(Chart);
        Content = panel;
        _toolbar.OpenRequested += async (_, _) => { document.Activate?.Invoke(); await document.OpenInputAsync(); };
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
                await document.OpenInputAsync();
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

    private async Task RequestCreateGroup()
    {
        if (_document.Source is not { MissingContractYearOnly: true } source)
        {
            _document.CreateReplayGroup();
            return;
        }
        if (!_document.CanChangeMembership || _document.Replay is { GroupId: not null } or { Busy: true } ||
            TopLevel.GetTopLevel(this) is not Window host) return;

        var dialog = new Window { Title = "Sync the same recording?", Width = 420, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        var sync = new Button { Content = "Sync same recording" };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        AutomationProperties.SetAutomationId(sync, "ConfirmRecordingSync");
        sync.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel { Margin = new(16), Spacing = 12, Children =
        {
            new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                $"The contract year for {source.Instrument.Symbol} is unresolved. Only charts with the same recording bytes " +
                $"and instrument ID {source.Source.InstrumentId} can join this group." },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { sync, cancel } }
        } };
        if (await dialog.ShowDialog<bool>(host) && ReferenceEquals(_document.Source, source))
            _document.Workspace?.CreateReplayGroup(_document, sameRecordingOnly: true);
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
        var source = _document.Source;
        var range = _document.Selection;
        var frame = _document.Frame;
        var picking = _document.Picking;
        Chart.PickingBars = picking != RangePick.None && _document.CanPick;
        Chart.HighlightRange(range is null ? null : new(range.StartUtc.Ticks, range.EndUtc.Ticks));
        _groups.IsVisible = source is not null;
        var owner = _document.Replay;
        var choices = _document.Workspace?.ReplayChoices ?? [];
        _groups.ShowGroups(choices, owner?.GroupId, owner?.CanSeek == true, owner?.Busy == true,
            canStep: owner?.CanStep == true, canChangeMembership: _document.CanChangeMembership);
        var target = (choices.FirstOrDefault(g => g.Id == owner?.GroupId)?.Name ?? owner?.Name ?? "Independent") + " · ";
        _select.Content = _document.Replay?.GroupId is not null ? "Select group range" : "Select range";
        _overview.Content = _document.Replay?.GroupId is not null ? "Group Overview" : "Overview";
        _transport.IsVisible = source?.Day is not null;
        _timeframe.SelectedItem = source?.Timeframe ?? ChartTimeframe.M5;
        _timeframe.IsEnabled = _document.CanChangeTimeframe;
        _select.IsEnabled = _document.CanPick;
        _start.IsEnabled = _end.IsEnabled = range is not null && _select.IsEnabled;
        _play.IsEnabled = owner?.CanPlay == true;
        _pause.IsEnabled = owner?.CanPause == true;
        _stop.IsEnabled = owner?.CanStop == true;
        _overview.IsEnabled = owner?.CanOverview ?? (!_document.AwaitingReplayRestore && (frame is not null || picking != RangePick.None));
        var prompt = picking switch
        {
            RangePick.First => $"Click the first {source?.Timeframe} candle.",
            RangePick.Last => $"Click the last {source?.Timeframe} candle, or play this candle.",
            RangePick.AdjustStart => $"Click the new first {source?.Timeframe} candle.",
            RangePick.AdjustEnd => $"Click the new last {source?.Timeframe} candle.",
            _ => ""
        };
        _interval.IsVisible = source is not null;
        _interval.Text = source?.Day is null ? "Event replay and resting liquidity require the underlying MBO recording."
            : target + (_document.DisplayedReplay is null ? "Overview · " : "Replay · ") + (range is null ? "" : $"[{range.StartUtc:yyyy-MM-dd HH:mm}, {range.EndUtc:yyyy-MM-dd HH:mm}) UTC  ") + prompt;
        _clock.IsVisible = range is not null || frame is not null || owner?.RestoreError is not null;
        _clock.Text = frame switch
        {
            null => owner?.RestoreError ?? "",
            { State: PlaybackState.Preparing } => "Preparing the opening book…",
            { Error: { } error } => error,
            _ => $"{frame.State} · {ReplayFrame.LocalClock(frame.Clock)} · record {frame.Cursor?.Record ?? 0} · book {frame.Depth} · bid {Level(frame.Bid)} · ask {Level(frame.Ask)}"
        };
        ToolTip.SetTip(_clock, string.IsNullOrEmpty(_clock.Text) ? null : _clock.Text);
        RefreshPrices();
    }

    private void RefreshDetail()
    {
        var source = _document.Source;
        _detail.IsVisible = source is not null;
        var status = DetailStatus(source);
        _detail.Text = status;
        ToolTip.SetTip(_detail, status == FootprintLegend
            ? "Executed at bid (sellers, left) × ask (buyers, right). ? unknown aggressor. * partial, † missing coverage."
            : status);
    }

    private string? DetailStatus(WorkspaceSource? source)
    {
        if (source is null || !Chart.CloseFootprintZoom) return null;
        if (source.Day is null) return "Candles · minute CSV has no execution-by-price detail.";
        if (Chart.CrowdedFootprintRows) return "Candles · stretch the price axis to read footprint rows.";
        _document.RequestFootprints();
        if (_document.Footprints is null)
        {
            if (_document.WaitingForReplayFootprints) return "Waiting for the first replay frame…";
            return _document.FootprintError ?? (_document.DisplayedReplay?.State == PlaybackState.Failed
                ? "Footprint detail unavailable for this replay." : "Preparing footprint detail…");
        }
        return Chart.ShowingFootprints ? FootprintLegend
            : _document.Dataset is null ? "No published price levels. Hover an interval for coverage."
            : "Candles · widen bars to fit footprint quantities.";
    }

    private static string Level(BookLevel? level) => level is { } v ? $"{v.Quantity} @ {v.PriceNanos / 1_000_000_000m}" : "—";

    internal BarChart Chart { get; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_attached) return;
        _attached = true;
        _document.Changed += Refresh;
        _document.TransportAvailabilityChanged += RefreshTransport;
        _document.Studies.Changed += RefreshStudies;
        _document.FitRequested += Chart.FitToData;
        Chart.ViewportChanged += RangeChanged;
        Chart.FootprintZoomChanged += RefreshDetail;
        if (!_document.IsWorkspaceHosted) _document.WindowOwner = GetWindow;
        _document.SurfaceCreated(Chart);
        Refresh();
        RefreshStudies();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _document.Changed -= Refresh;
        _document.TransportAvailabilityChanged -= RefreshTransport;
        _document.Studies.Changed -= RefreshStudies;
        _document.FitRequested -= Chart.FitToData;
        Chart.ViewportChanged -= RangeChanged;
        Chart.FootprintZoomChanged -= RefreshDetail;
        if (_document.WindowOwner == GetWindow) _document.WindowOwner = null;
        _shownSource = null;
        Chart.ClearDataset();
        base.OnDetachedFromVisualTree(e);
    }

    private void RefreshStudies()
    {
        if (!ReferenceEquals(Chart.Dataset, _document.Dataset))
        {
            Refresh();
            return;
        }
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
            if (!ReferenceEquals(Chart.Dataset, _document.Dataset) || !ReferenceEquals(_shownSource, _document.Source))
            {
                dataChanged = true;
                bool sameRecording = _document.Source?.Day is not null && ReferenceEquals(_shownSource, _document.Source);
                _shownSource = _document.Source;
                if (_document.Dataset is { } data)
                    Chart.SetDataset(data, _document.Source?.Extent, sameRecording, _document.Studies.Visuals);
                else if (_document.Source is { } source) Chart.SetEmptyTimeRange(source.Extent, source.Timeframe.Width(), sameRecording);
                else Chart.ClearDataset();
            }
            if (_document.VisibleTimeRange is { } range && !Equals(Chart.VisibleTimeRange, range)) Chart.TryRestoreTimeRange(range);
            if (_document.ManualPriceRange != Chart.ManualPriceRange) Chart.TryRestorePriceRange(_document.ManualPriceRange);
            _toolbar.CanOpen = _document.CanChangeMembership;
            _toolbar.CanFit = _document.Extent is not null && !session.IsClosed;
            var observations = _document.DisplayedReplay is { } frame ? frame.Intervals : _document.Source?.Intervals;
            Chart.SetIntervals(observations);
            _summary.Text = _document.Source?.Summary(observations) ?? (session.Dataset is { } accepted ? DatasetSummary.Format(accepted)
                : _document.UnavailableRecording is { } file ? $"Recording unavailable · {file}" : "No dataset loaded.");
            Chart.SetFootprints(_document.Source is not null, _document.Footprints);
            RefreshTransport();
            RefreshDetail();
            ToolTip.SetTip(_summary, _summary.Text);
            _status.Text = _document.IsRestoring && !session.IsBusy ? "Waiting to verify saved input…" : session.Status;
            _status.IsVisible = session.IsBusy || session.Error is not null || session.Dataset is null;
            _error.Text = session.Error;
            _error.IsVisible = session.Error is not null;
            RefreshNotice();
            _clearSavedReplay.IsVisible = _document.CanClearSavedReplay;
        }
        finally { _refreshing = false; }
        if (dataChanged) RefreshStudies();
    }

    private void RefreshNotice()
    {
        if (_invalidSeek is { } target && (target.Owner != _document.Replay || target.Range != _document.Selection))
            _invalidSeek = null;
        _seekError.IsVisible = _invalidSeek.HasValue;
        _notice.Text = _document.Notice;
        _notice.IsVisible = _notice.Text is not null;
    }
}
