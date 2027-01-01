using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using TauTick.MarketData;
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
    private readonly MenuItem _loadFootprints = new() { Header = "Load footprint detail" };
    private const string FootprintLegend = "Bid × Ask · ? unknown · * partial · † missing";
    private const string HistoryHint = "Historical candles only. Open one MBO recording for replay, resting liquidity and footprints.";
    private readonly TextBlock _importStatus = new()
    {
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(8, 0)
    };
    private readonly Border _importPanel = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
        Margin = new(4, 8), Padding = new(4), CornerRadius = new(5)
    };
    private string? _coverage;
    private string? _detail;
    private WorkspaceSource? _shownSource;
    private (ReplayOwner Owner, RecordedInterval Range)? _invalidSeek;
    private bool _refreshing;
    private bool _attached;

    internal ChartView(ChartDocument document, Action<ChartToolbar>? configurePane = null)
    {
        _document = document;
        _toolbar.ClearReplayRequested += document.ClearSavedReplay;
        _toolbar.Membership.CreateRequested += async () => await RequestCreateGroup();
        _toolbar.Membership.LeaveRequested += document.LeaveReplayGroup;
        _toolbar.StepRequested += document.StepReplay;
        _toolbar.Membership.JoinRequested += id =>
        {
            if (document.Workspace?.ReplayGroups.FirstOrDefault(g => g.GroupId == id) is { } group) document.JoinReplayGroup(group);
        };
        _toolbar.SeekRequested += text =>
        {
            if (document.Replay is not { CanSeek: true, Selection: { } range } owner) return;
            if (UtcEntry.TryParse(text, out var clock) && clock >= range.StartUtc && clock <= range.EndUtc)
            {
                _invalidSeek = null;
                RefreshFeedback();
                document.SeekReplay(clock);
            }
            else
            {
                _invalidSeek = (owner, range);
                RefreshFeedback();
            }
        };
        Chart = new BarChart { Name = "BarChart", Focusable = true };
        WirePrices();
        document.SurfaceCreated(Chart);
        Chart.BarClicked += document.Pick;
        AutomationProperties.SetAutomationId(Chart, "BarChart");
        _toolbar.TimeframeRequested += value => document.SetTimeframe((ChartTimeframe)value);
        _toolbar.SelectRequested += async () => await document.BeginPick(RangePick.First);
        _toolbar.AdjustStartRequested += async () => await document.BeginPick(RangePick.AdjustStart);
        _toolbar.AdjustEndRequested += async () => await document.BeginPick(RangePick.AdjustEnd);
        _toolbar.PlayRequested += document.Play;
        _toolbar.PauseRequested += document.Pause;
        _toolbar.StopRequested += document.Stop;
        _toolbar.OverviewRequested += document.Overview;
        _toolbar.IndicatorsRequested += (_, _) => document.OpenIndicators();
        var indicatorMenu = new MenuItem { Header = "Indicators… (Ctrl+I)", Icon = new VectorIcon("LucideSlidersHorizontal") };
        indicatorMenu.Click += (_, _) => document.OpenIndicators();
        AutomationProperties.SetAutomationId(_loadFootprints, "LoadFootprints");
        _loadFootprints.Click += (_, _) => document.RequestFootprints();
        Chart.ContextMenu!.Items.Insert(0, indicatorMenu);
        Chart.ContextMenu.Items.Insert(1, _loadFootprints);
        configurePane?.Invoke(_toolbar);
        var cancelImport = new Button { Content = "Cancel", Classes = { "chartAction", "primary" }, Width = 62 };
        AutomationProperties.SetAutomationId(cancelImport, "CancelImport");
        AutomationProperties.SetAutomationId(_importStatus, "ImportProgress");
        cancelImport.Click += (_, _) => document.Session.CancelImport();
        DockPanel.SetDock(cancelImport, Avalonia.Controls.Dock.Right);
        _importPanel.Child = new DockPanel { Children = { cancelImport, _importStatus } };
        _importPanel.Bind(Border.BackgroundProperty, this.GetResourceObservable("TauChartBar"));
        _importStatus.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TauChartText"));
        Grid.SetRow(_importPanel, 1);
        Grid.SetRow(Chart, 1);
        Content = new Grid { RowDefinitions = new("Auto,*"), Children = { _toolbar, Chart, _importPanel } };
        _toolbar.OpenRequested += async (opener, _) => await ChooseInstrumentAsync(opener as Control);
        _toolbar.FitRequested += (_, _) => { document.Activate?.Invoke(); document.FitToData(); };
        AddHandler(PointerPressedEvent, (_, _) => document.Activate?.Invoke(), RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, _) => document.Activate?.Invoke(), RoutingStrategies.Bubble, true);
        KeyDown += ChartShortcut;
        _toolbar.FlyoutKeyDown += ChartShortcut;
        Refresh();
    }

    internal async Task ChooseInstrumentAsync(Control? opener = null)
    {
        if (TopLevel.GetTopLevel(this) is not Window host || !_document.CanChangeMembership) return;
        _document.Activate?.Invoke();
        opener ??= host.FocusManager?.GetFocusedElement() as Control;
        var dialog = new HistoryPickerWindow(DesktopStorage.Root, _document);
        await _document.OpenInputAsync(() => dialog.ShowDialog<HistoryChoice?>(host));
        if (dialog.ImportRequested && _attached && !_document.IsClosed) await _document.OpenInputAsync();
        if (_attached && !_document.IsClosed && host.IsActive && opener?.Focus() != true)
            _toolbar.FindControl<Button>("Instrument")!.Focus();
    }

    private async void ChartShortcut(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control || e.Key is not (Key.O or Key.I or Key.D0)) return;
        e.Handled = true;
        if ((e.Key == Key.O && !_toolbar.CanOpen) || (e.Key == Key.D0 && !_toolbar.CanFit)) return;
        var flyout = sender as Flyout;
        var opener = flyout?.Target;
        flyout?.Hide();
        switch (e.Key)
        {
            case Key.O:
                await ChooseInstrumentAsync(opener);
                break;
            case Key.I:
                _document.OpenIndicators();
                break;
            case Key.D0:
                _document.Activate?.Invoke();
                _document.FitToData();
                break;
        }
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
        var sync = new Button { Classes = { "tau", "primary" }, Content = "Sync same recording" };
        var cancel = new Button { Classes = { "tau" }, Content = "Cancel", IsCancel = true };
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

    private void RefreshTransport()
    {
        var zone = _document.Workspace?.DisplayTime.Current ?? DisplayTimeZone.Utc;
        if (Chart.DisplayZone != zone)
        {
            Chart.DisplayZone = zone;
            _shownHistory = null;
            _choicesByRecord.Clear();
        }
        var source = _document.Source;
        var range = _document.Selection;
        var frame = _document.Frame;
        var picking = _document.Picking;
        Chart.PickingBars = picking != RangePick.None && _document.CanPick;
        Chart.HighlightRange(range is null ? null : new(range.StartUtc.Ticks, range.EndUtc.Ticks));
        var owner = _document.Replay;
        var choices = _document.Workspace?.ReplayChoices ?? [];
        var hint = SourceHint(source);
        _toolbar.Membership.ShowGroups(choices, owner?.GroupId,
            _document.CanChangeMembership && owner?.Busy != true && source?.Day is not null,
            hint);
        var group = choices.FirstOrDefault(g => g.Id == owner?.GroupId);
        var target = group?.Name ?? owner?.Name ?? "Independent";
        var (prompt, shortPrompt) = picking switch
        {
            RangePick.First => ("Pick first candle", "First"),
            RangePick.Last => ("Pick last or play", "Last"),
            RangePick.AdjustStart => ("Pick new start", "Start"),
            RangePick.AdjustEnd => ("Pick new end", "End"),
            _ => ((string?)null, null)
        };
        var interval = range is null ? "" : $"[{zone.Format(range.StartUtc, "yyyy-MM-dd HH:mm")}, " +
            $"{zone.Format(range.EndUtc, "yyyy-MM-dd HH:mm")}) · end exclusive";
        var description = hint ??
            $"{target} · {(_document.DisplayedReplay is null ? "Overview" : "Replay")}\n{interval} {prompt}";
        string? compact = range is null ? prompt : CompactRange(zone, range);
        if (range is not null && prompt is not null)
            compact = picking == RangePick.Last ? compact + " · Pick last" : prompt;
        var clock = frame switch
        {
            null => owner?.RestoreError,
            { State: PlaybackState.Preparing } => "Preparing the opening book…",
            { Error: { } error } => error,
            _ => $"{frame.State} · {zone.Format(frame.Clock, "yyyy-MM-dd HH:mm:ss.fffffff")} · record {frame.Cursor?.Record ?? 0} · book {frame.Depth} · bid {Level(frame.Bid)} · ask {Level(frame.Ask)}"
        };
        if (frame is { ShowOverview: false } && range is not null)
            compact = zone.Format(frame.Clock, "HH:mm:ss");
        _toolbar.ShowReplay(new(target, owner?.GroupId != null, compact, description, clock,
            HasRange: range is not null, Picking: picking != RangePick.None, Playing: frame?.State == PlaybackState.Playing,
            CanSelect: _document.CanPick, CanPlay: owner?.CanPlay == true, CanPause: owner?.CanPause == true,
            CanStep: owner?.CanStep == true, CanStop: owner?.CanStop == true,
            CanOverview: owner?.CanOverview ?? (!_document.AwaitingReplayRestore && (frame != null || picking != RangePick.None)),
            CanSeek: owner?.CanSeek == true,
            ShortTarget: group is null ? null : $"G{choices.TakeWhile(g => g != group).Count() + 1}", ShortPrompt: shortPrompt));
        RefreshPrices();
    }

    internal static string CompactRange(DisplayTimeZone zone, RecordedInterval range)
    {
        var start = zone.LabelAt(range.StartUtc) == zone.LabelAt(range.EndUtc)
            ? zone.Time(range.StartUtc, "HH:mm") : zone.Format(range.StartUtc, "HH:mm");
        return $"{start}–{zone.Format(range.EndUtc, "HH:mm")}";
    }

    private const string CsvHint = "M5 is fixed for minute CSV. Event replay and resting liquidity require the underlying MBO recording. CSV has no execution-by-price detail.";

    private static string? SourceHint(WorkspaceSource? source) => source switch
    {
        { IsMultiDay: true } => HistoryHint,
        { Day: null } => CsvHint,
        _ => null
    };

    private void RefreshDetail()
    {
        _detail = DetailStatus(_document.Source);
        RefreshFeedback();
    }

    private string? DetailStatus(WorkspaceSource? source)
    {
        if (source?.IsMultiDay == true) return HistoryHint;
        if (source is null || !Chart.CloseFootprintZoom) return null;
        if (source.Day is null) return "Candles · minute CSV has no execution-by-price detail.";
        if (Chart.CrowdedFootprintRows) return "Candles · stretch the price axis to read footprint rows.";
        if (_document.CanLoadFootprints) return "Candles · right-click the chart and choose Load footprint detail.";
        if (_document.Footprints is null)
        {
            if (_document.WaitingForReplayFootprints) return "Waiting for the first replay frame…";
            if (_document.DisplayedReplay?.State == PlaybackState.Failed) return "Footprint detail unavailable for this replay.";
            return _document.FootprintError ?? (_document.LoadingFootprints
                ? "Preparing footprint detail…" : "Candles · footprint detail unavailable.");
        }
        return Chart.ShowingFootprints ? FootprintLegend
            : _document.Dataset is null ? "No published price levels. Hover an interval for coverage."
            : "Candles · widen bars to fit footprint quantities.";
    }

    private static string Level(BookLevel? level) => level is { } v ? $"{v.Quantity} @ {v.PriceNanos / 1_000_000_000m}" : "—";

    internal BarChart Chart { get; }
    internal ChartDocument Document => _document;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_attached) return;
        _attached = true;
        _document.Changed += Refresh;
        _document.TransportAvailabilityChanged += RefreshTransport;
        if (_document.Workspace is { } workspace) workspace.DisplayTime.Changed += RefreshTransport;
        _document.Studies.Changed += RefreshStudies;
        _document.FitRequested += Chart.FitToData;
        Chart.FittedToData += _document.ClearTimeFocus;
        Chart.WheelModeChanged += _document.SetWheelMode;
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
        if (_document.Workspace is { } workspace) workspace.DisplayTime.Changed -= RefreshTransport;
        _document.Studies.Changed -= RefreshStudies;
        _document.FitRequested -= Chart.FitToData;
        Chart.FittedToData -= _document.ClearTimeFocus;
        Chart.WheelModeChanged -= _document.SetWheelMode;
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
    }

    private Window? GetWindow() => TopLevel.GetTopLevel(this) as Window;
    private void RangeChanged()
    {
        if (_refreshing) return;
        // The surface already applied this gesture. Avoid echoing every pointer sample through
        // the toolbar, coverage summary and transport. Semantic zoom has its own notification.
        _refreshing = true;
        try { _document.SetViewport(Chart.VisibleTimeRange, Chart.ManualPriceRange); }
        finally { _refreshing = false; }
        if (!ReferenceEquals(_shownSource, _document.Source)) Refresh();
    }

    private void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        bool dataChanged = false;
        try
        {
            var session = _document.Session;
            Chart.WheelMode = _document.WheelMode;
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
            _importPanel.IsVisible = session.CanCancel;
            _importStatus.Text = session.CanCancel ? session.Status : "";
            _toolbar.CanOpen = _document.CanChangeMembership;
            _toolbar.CanFit = _document.Extent is not null && !session.IsClosed;
            _loadFootprints.IsVisible = _document.Source?.Day is not null && _document.DisplayedReplay is null;
            _loadFootprints.IsEnabled = _document.CanLoadFootprints;
            var observations = _document.DisplayedReplay is { } frame ? frame.Intervals : _document.Source?.Intervals;
            Chart.SetIntervals(observations);
            var summary = _document.Source?.Summary(observations) ?? (session.Dataset is { } accepted
                ? DatasetSummary.Format(accepted) : "No dataset loaded.");
            _toolbar.ShowSource(_document.Source?.Instrument.Symbol ?? session.Dataset?.Instrument.Symbol, summary,
                ChartTimeframes.Choices, _document.Source?.Timeframe ?? ChartTimeframe.M5, _document.CanChangeTimeframe,
                SourceHint(_document.Source));
            // CSV aggregation omits entirely missing slots. A quiet MBO interval can still be fully covered.
            _coverage = _document.Source is { Day: null, IsMultiDay: false, Overview.Coverage.HasGaps: true } ||
                _document.Source is { IsMultiDay: true } history &&
                    history.Extent.EndUtcTicks - history.Extent.StartUtcTicks > history.Intervals.Count * history.Timeframe.Width().Ticks ||
                observations?.Any(i => i.Coverage != TradeCoverageStatus.Complete) == true
                ? "Incomplete coverage" : null;
            Chart.SetFootprints(_document.Source is { IsMultiDay: false }, _document.Footprints);
            RefreshTransport();
            RefreshDetail();
        }
        finally { _refreshing = false; }
        if (dataChanged) RefreshStudies();
    }

    private void RefreshFeedback()
    {
        if (_invalidSeek is { } target && (target.Owner != _document.Replay || target.Range != _document.Selection))
            _invalidSeek = null;
        var session = _document.Session;
        var frame = _document.Frame;
        var status = session.CanCancel ? null : _document.IsRestoring && !session.IsBusy ? "Waiting to verify saved input…" :
            session.IsBusy || session.Error is not null ? session.Status : null;
        var error = session.Error ?? frame?.Error ?? _document.Replay?.RestoreError;
        if (_document.UnavailableRecording is { } file)
        {
            var unavailable = $"Recording unavailable · {file}";
            error = error is null ? unavailable : $"{unavailable}\n{error}";
        }
        var replay = frame?.State == PlaybackState.Preparing ? "Preparing replay…" : frame?.PriceError;
        if (_pickingPrice) replay = "Click a price · Esc to cancel";
        else if (_detail is not null && _detail == _document.FootprintError) error ??= _detail;
        _toolbar.ShowFeedback(status, error, _document.Notice, replay,
            _invalidSeek.HasValue ? "Enter a UTC time within the selected interval. " + UtcEntry.Precision : null,
            _coverage, error == _detail ? null : _detail, _document.CanClearSavedReplay);
    }
}
