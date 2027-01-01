using Avalonia.Controls;
using TauTick.Desktop.Studies;
using Avalonia.Threading;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

/// <summary>Lifetime owner of one chart. Controls can disappear or be recreated without closing this document.</summary>
public sealed partial class ChartDocument : IChartDocument
{
    private readonly Dictionary<string, IChartSettingsParticipant> _participants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SavedChartSettings> _settings = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unappliedSettings = new(StringComparer.Ordinal);
    private object? _accepted;
    private int? _attemptYear;
    private int? _acceptedYear;
    private int? _restoreYear;
    private int? _unresolvedYear;
    private CsvInputReference? _unresolvedInput;
    internal CsvInputReference? InputReference => Session.InputReference ?? _unresolvedInput;
    internal int? InputContractYear => _acceptedYear ?? _unresolvedYear;
    internal string? UnavailableRecording => !IsRestoring && _unresolvedInput is { } input
        ? input.Recordings is { } files ? $"{files.Length} MBO recordings" : Path.GetFileName(input.Path) : null;
    internal UnreadableChartInput? UnreadableInput { get; private set; }
    internal const string InputRecoveryNotice = "The saved input reference could not be read. Choose a replacement instrument.";
    private ChartTimeRange? _range;
    // Keep the requested interval while a wider candle constrains it.
    private ChartTimeRange? _requestedRange;
    private string _year = "";

    internal ChartDocument(Guid id, IHistoricalBarReader? reader = null, ICsvFilePicker? picker = null,
        Func<RecordingTimeline, string, CancellationToken, Task<FootprintSeries>>? prepareFootprints = null,
        LocalMarketData? historyCache = null)
    {
        Id = id;
        this.prepareFootprints = prepareFootprints;
        var files = picker ?? new CurrentWindowPicker(this);
        Session = reader is null
            ? new CsvViewerSession(files, () => _restoreYear, ChooseContract, historyCache)
            : new CsvViewerSession(() => { _attemptYear = _restoreYear ?? ContractYear; return reader; }, files);
        Session.Changed += SessionChanged;
    }

    private ChartStudies? _studies;
    private IndicatorManager? _indicatorManager;
    public ChartStudies Studies
    {
        get
        {
            if (_studies is null)
            {
                _studies = new ChartStudies(this);
                RegisterSettings(_studies);
            }
            return _studies;
        }
    }
    internal void OpenIndicators(StudyInstance? instance = null)
    {
        if (IsClosed || WindowOwner?.Invoke() is not { } owner) return;
        Activate?.Invoke();
        if (_indicatorManager is null)
        {
            _indicatorManager = new IndicatorManager(this);
            _indicatorManager.Closed += (_, _) => _indicatorManager = null;
            _indicatorManager.Show(owner);
        }
        _indicatorManager.Select(instance);
        _indicatorManager.Activate();
    }
    public Guid Id { get; }
    public BarDataset? Dataset => DisplayedReplay is { } frame ? frame.Dataset : (Source is null ? Session.Dataset : Source.Overview);
    internal WorkspaceSource? Source { get; private set; }
    internal ChartTimeframe TimeframePreference { get; private set; } = ChartTimeframe.M5;
    internal ChartTimeRange? Extent => Source?.Extent ?? (Session.Dataset is { } data
        ? new(data.Coverage.StartUtc.Ticks, data.Coverage.EndUtc.Ticks) : null);
    private Task<RecordedContract?> ChooseContract(IReadOnlyList<RecordedContract> contracts, CancellationToken stop) => WindowOwner?.Invoke() is { } window ? ContractPicker.Choose(window, contracts, stop)
            : throw new InvalidOperationException("Contract selection requires a chart window.");
    public ChartTimeRange? VisibleTimeRange => _range;
    internal ChartPriceRange? ManualPriceRange { get; private set; }
    internal ChartWheelMode WheelMode { get; private set; }
    public bool IsClosed => Session.IsClosed;
    public bool IsRestoring { get; private set; }
    public CsvViewerSession Session { get; }
    public string ContractYearText
    {
        get => _year;
        set { VerifyAccess(); if (_year == value || Session.IsBusy || IsRestoring || IsClosed) return; _year = value; Changed?.Invoke(); }
    }
    public int? ContractYear => _year is { Length: 4 } text && text.All(c => c is >= '0' and <= '9')
        && int.TryParse(text, out var year) && year > 0 ? year : null;
    private string? notice;
    public string? Notice
    {
        get => pendingRange is not null ? "Preparing replay boundaries…" : rangeError ?? notice ?? (UnreadableInput is not null ? InputRecoveryNotice :
            Replay?.IsPreparingDeparture(this) == true ? ReplayOwner.DepartureNotice : null);
        private set => notice = value;
    }
    public event Action? Changed;
    public event Action? DatasetChanged;
    public event Action? Closed;
    internal Func<Window?>? WindowOwner { get; set; }
    internal bool IsWorkspaceHosted { get; set; }
    internal BarChart LatestChart { get; private set; } = new();
    internal Action? Activate { get; set; }
    // Managers are native children of their chart's current host. Reopen against the
    // receiving window after a transfer; chart studies/settings themselves stay alive.
    internal void HostChanged() => _indicatorManager?.Close();
    internal event Action? FitRequested;

    internal void SurfaceCreated(BarChart chart) => LatestChart = chart;

    internal void SetWheelMode(ChartWheelMode mode)
    {
        VerifyAccess();
        if (IsClosed || WheelMode == mode || !Enum.IsDefined(mode)) return;
        WheelMode = mode;
        Changed?.Invoke();
    }

    internal void SetVisibleTimeRange(ChartTimeRange? range) => SetViewport(range, ManualPriceRange);

    internal void SetViewport(ChartTimeRange? range, ChartPriceRange? price)
    {
        VerifyAccess();
        if (IsClosed) return;
        if (_range == range && ManualPriceRange == price) return;
        if (_range != range) ClearTimeFocus();
        ManualPriceRange = price;
        _range = range;
        Changed?.Invoke();
    }

    // At coarse widths the visible range can already span the recording. Only a
    // time change or an explicit Fit should discard the finer timeframe's focus.
    internal void ClearTimeFocus() => _requestedRange = null;

    public void FitToData()
    {
        VerifyAccess();
        if (IsClosed || Extent is not { } extent) return;
        ClearTimeFocus();
        SetViewport(extent, null);
        FitRequested?.Invoke();
    }

    public void RegisterSettings(IChartSettingsParticipant participant)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(IsClosed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(participant.Key);
        if (!_participants.TryAdd(participant.Key, participant)) throw new InvalidOperationException("Settings key already registered.");
        if (_settings.TryGetValue(participant.Key, out var saved))
        {
            try { participant.Restore(saved); }
            catch (Exception)
            {
                _unappliedSettings.Add(participant.Key);
                Notice = $"Saved settings for {participant.Key} could not be applied; the saved value is retained.";
            }
        }
        RefreshSettingsNotice();
        Changed?.Invoke();
    }

    private void RefreshSettingsNotice()
    {
        const string pending = "Saved feature settings are retained until their chart feature is available.";
        if (_unappliedSettings.Count > 0)
            Notice = "Saved feature settings could not be applied; the saved value is retained.";
        else if (_settings.Keys.Any(key => !_participants.ContainsKey(key))) Notice = pending;
        else if (Notice == pending) Notice = null;
    }

    internal ChartState Capture(Func<ReplayOwner, ReplaySetup>? captureShared = null)
    {
        VerifyAccess();
        // Materialize legacy study bindings even when a restored chart has no attached view yet.
        if (_settings.ContainsKey("indicators") && (Source?.LegacyBinding is not null ||
            Source?.History?.Values.Any(view => view.Binding is not null) == true)) _ = Studies;
        foreach (var (key, participant) in _participants)
            if (!_unappliedSettings.Contains(key)) _settings[key] = participant.Capture();
        var setup = Replay is { GroupId: not null } group
            ? group.CaptureMember(this, captureShared?.Invoke(group) ?? group.Capture()) : Replay?.Capture() ?? UnresolvedReplay;
        return new(Id, "candles", ContractYearText, InputContractYear, InputReference, _range,
            new Dictionary<string, SavedChartSettings>(_settings, StringComparer.Ordinal), ManualPriceRange, TimeframePreference, Replay?.GroupId ?? UnresolvedGroup, setup)
        {
            ReplayOrigin = Replay is null && HasSavedReplay ? savedReplayOrigin : new(Replay?.GroupId),
            PinnedPriceNanos = PinnedPriceNanos,
            WheelMode = WheelMode,
            UnreadableReplay = UnreadableReplay, UnreadableInput = UnreadableInput
        };
    }

    internal void PrepareRestore(ChartState state)
    {
        IsRestoring = state.Input is not null;
        PinnedPriceNanos = state.Input is not null && state.PinnedPriceNanos != long.MaxValue ? state.PinnedPriceNanos : null;
        TimeframePreference = Enum.IsDefined(state.Timeframe) ? state.Timeframe : ChartTimeframe.M5;
        WheelMode = state.WheelMode is { } mode && Enum.IsDefined(mode) ? mode : ChartWheelMode.ZoomXY;
        UnresolvedGroup = state.ReplayGroup;
        UnresolvedReplay = state.Replay;
        UnreadableReplay = state.UnreadableReplay;
        savedReplayOrigin = state.ReplayOrigin;
        unverifiedGroup = state.UnverifiedGroup;
        Frame = PendingRestoreFrame();
        _year = state.ContractYearText;
        foreach (var (key, value) in state.Settings) _settings[key] = value;
        foreach (var (key, participant) in _participants)
            if (_settings.TryGetValue(key, out var value))
                try { participant.Restore(value); }
                catch (Exception) { _unappliedSettings.Add(key); }
        RefreshSettingsNotice();
        _unresolvedInput = state.Input;
        UnreadableInput = state.UnreadableInput;
        _restoreYear = _unresolvedYear = state.InputContractYear;
        _range = state.TimeRange;
        ManualPriceRange = state.ManualPriceRange;
        Changed?.Invoke();
    }

    internal Task RestoreAsync(ChartState state)
    {
        PrepareRestore(state);
        return RestorePreparedInputAsync(state);
    }

    internal async Task<string?> RestorePreparedInputAsync(ChartState state, ReplaySetup? groupSetup = null)
    {
        if (state.Input is null) { _restoreYear = null; return null; }
        if (_restoreYear is not (>= 1 and <= 9999) && state.Input is { Symbol: null, InstrumentId: null })
        {
            _restoreYear = null;
            IsRestoring = false;
            Notice = "The saved input has no valid full contract year. Use Data Library to import it again.";
            Changed?.Invoke();
            return null;
        }
        string? memberError = null;
        bool restoreAnchors = _settings.TryGetValue("indicators", out var indicators) && ChartStudies.HasAnchors(indicators);
        if (state.Replay is { } member && groupSetup is not null && !member.SameSavedSetup(groupSetup) && state.UnreadableReplay is null)
            await Session.RestoreAsync(state.Input, (source, snapshot, stop) =>
                memberError = ChartReplay.VerifyMemberCopy(member, source, snapshot, stop), restoreAnchors);
        else await Session.RestoreAsync(state.Input, null, restoreAnchors);
        IsRestoring = false;
        if (IsClosed) return null;
        if (Extent is not null)
        {
            var interval = Source?.Timeframe.Width() ?? Dataset?.Interval ?? FiveMinuteBars.Width;
            if (state.TimeRange is { } range && range.IsValidFor(interval)) _range = range;
            else if (state.TimeRange is not null || state.UnreadableTimeRange)
                Notice = "The saved viewport was invalid; the verified data was fitted.";
            if (state.ManualPriceRange is { } price)
            {
                if (price.High > price.Low) ManualPriceRange = price;
                else Notice = "The saved price range was invalid; automatic price fitting resumed.";
            }
        }
        // Keep unresolved reference/year/range for a future restart instead of forgetting missing data.
        _restoreYear = null;
        Changed?.Invoke();
        return memberError;
    }

    internal void Close()
    {
        VerifyAccess();
        if (IsClosed) return;
        Session.Changed -= SessionChanged;
        pendingRange?.Cancel();
        pendingRange = null;
        RetireReplay();
        Frame = null;
        Selection = null;
        RetireFootprints();
        Source = null;
        Session.Close();
        IsRestoring = false;
        _accepted = null;
        _range = null;
        ManualPriceRange = null;
        _unresolvedInput = null;
        UnreadableInput = null;
        LatestChart.ClearDataset();
        Changed?.Invoke();
        foreach (var participant in _participants.Values)
        {
            try { participant.Dispose(); }
            catch (Exception) { /* A feature cleanup failure cannot retain the other chart resources. */ }
        }
        _participants.Clear();
        Closed?.Invoke();
        Changed = null;
        DatasetChanged = null;
        TransportAvailabilityChanged = null;
        Closed = null;
        FitRequested = null;
        WindowOwner = null;
        Activate = null;
    }

    private void SessionChanged()
    {
        object? accepted = (object?)Session.Source ?? Session.Dataset;
        if (!ReferenceEquals(_accepted, accepted))
        {
            pendingRange?.Cancel();
            pendingRange = null;
            rangeError = null;
            Selection = null;
            Frame = IsRestoring ? PendingRestoreFrame() : null;
            Picking = RangePick.None;
            RetireFootprints();
            if (!IsRestoring && Session.Source?.History is not null) TimeframePreference = Session.Source.Timeframe;
            Source = Session.Source?.WithTimeframe(TimeframePreference);
            _accepted = accepted;
            if (!IsRestoring) { ClearReplayReference(); PinnedPriceNanos = null; }
            _acceptedYear = Session.Source?.Instrument.ContractMonth?.Year ?? _attemptYear;
            _unresolvedInput = null;
            UnreadableInput = null;
            _unresolvedYear = null;
            _range = Extent;
            _requestedRange = null;
            ManualPriceRange = null;
            // Detaching can immediately notify every chart that the group catalog changed.
            _studies?.StageDataset();
            RetireReplay();
            DatasetChanged?.Invoke();
        }
        Changed?.Invoke();
    }

    private static void VerifyAccess() => Dispatcher.UIThread.VerifyAccess();

    private sealed class CurrentWindowPicker(ChartDocument document) : ICsvFilePicker
    {
        public Task<CsvFile?> PickAsync() => document.WindowOwner?.Invoke() is { } window
            ? new NativeCsvFilePicker(window).PickAsync()
            : throw new NotSupportedException("The chart is not attached to a window.");
    }
}
