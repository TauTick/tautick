using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace TauTick.UI;

/// <summary>Formatted display values and host-owned command availability for a single pane.</summary>
public sealed record ToolbarReplay(string Target, bool Linked, string? Position, string Range, string? Clock,
    bool HasRange, bool Picking, bool Playing, bool CanSelect, bool CanPlay, bool CanPause,
    bool CanStep, bool CanStop, bool CanOverview, bool CanSeek, string? ShortTarget = null, string? ShortPrompt = null);

public partial class ChartToolbar : UserControl
{
    public static readonly StyledProperty<string?> ContractYearTextProperty = AvaloniaProperty.Register<ChartToolbar, string?>(nameof(ContractYearText));
    public static readonly StyledProperty<bool> ShowContractYearTextProperty = AvaloniaProperty.Register<ChartToolbar, bool>(nameof(ShowContractYear), true);
    public static readonly StyledProperty<bool> CanOpenProperty = AvaloniaProperty.Register<ChartToolbar, bool>(nameof(CanOpen), true);
    public static readonly StyledProperty<bool> CanFitProperty = AvaloniaProperty.Register<ChartToolbar, bool>(nameof(CanFit), true);
    public static readonly StyledProperty<ICommand?> OpenCommandProperty = AvaloniaProperty.Register<ChartToolbar, ICommand?>(nameof(OpenCommand));
    public static readonly StyledProperty<ICommand?> FitCommandProperty = AvaloniaProperty.Register<ChartToolbar, ICommand?>(nameof(FitCommand));
    public static readonly StyledProperty<ICommand?> IndicatorsCommandProperty = AvaloniaProperty.Register<ChartToolbar, ICommand?>(nameof(IndicatorsCommand));

    public static readonly StyledProperty<bool> CanEditYearProperty = AvaloniaProperty.Register<ChartToolbar, bool>(nameof(CanEditYear), true);
    public bool CanEditYear { get => GetValue(CanEditYearProperty); set => SetValue(CanEditYearProperty, value); }
    public event EventHandler? OpenRequested;
    public event Action<Button>? LibraryRequested;
    public event EventHandler? FitRequested;
    public event EventHandler? IndicatorsRequested;
    public event Action? SelectRequested, AdjustStartRequested, AdjustEndRequested, PlayRequested, PauseRequested,
        StepRequested, StopRequested, OverviewRequested, ClearReplayRequested;
    public event Action? SplitRightRequested, SplitBelowRequested, CloseRequested;
    public event Action<string>? SeekRequested;
    public event Action<object>? TimeframeRequested;
    public event EventHandler<KeyEventArgs>? FlyoutKeyDown;

    public ReplayGroupControl Membership => this.FindControl<ReplayGroupControl>("Groups")!;
    public ReplayPriceControl Inspection => this.FindControl<ReplayPriceControl>("Prices")!;
    private ToolbarReplay? replay;
    private bool updatingTimeframe;
    private string? instrument;
    private string? price, quantities, message;
    private bool pickingPrice;

    public ChartToolbar()
    {
        InitializeComponent();
        InitializeComponentState();
        SizeChanged += (_, _) => ArrangeActions();
    }

    private Button ActionButton(string name) => this.FindControl<Button>(name)!;
    private TextBlock Label(string name) => this.FindControl<TextBlock>(name)!;
    private static void Describe(Button button, string name)
    {
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
    }

    // Use the current namescope after each markup reload.
    private void InitializeComponentState()
    {
        // Popup content has its own input route. Let the owning pane handle its shortcuts.
        foreach (var button in this.FindControl<Grid>("Actions")!.GetVisualDescendants().OfType<Button>())
        {
            if (button.Flyout is Flyout { Content: Control content } flyout)
                content.AddHandler(KeyDownEvent, (_, e) => FlyoutKeyDown?.Invoke(flyout, e), RoutingStrategies.Tunnel);
        }

        void Wire(string name, Action request, string? flyout = null)
        {
            ActionButton(name).Click += (_, _) =>
            {
                if (flyout is not null) ActionButton(flyout).Flyout!.Hide();
                request();
            };
        }
        void Alternate(string name, string target, Action request, string flyout = "Pane")
        {
            var original = ActionButton(target);
            var menu = ActionButton(name);
            menu.Bind(IsEnabledProperty, original.GetObservable(IsEnabledProperty));
            menu.Bind(Button.CommandProperty, original.GetObservable(Button.CommandProperty));
            Wire(name, request, flyout);
        }
        void RequestOpenCsv() => OpenRequested?.Invoke(this, EventArgs.Empty);
        void RequestFitData() => FitRequested?.Invoke(this, EventArgs.Empty);
        void RequestOpenIndicators() => IndicatorsRequested?.Invoke(this, EventArgs.Empty);
        void RequestSelectRange() => SelectRequested?.Invoke();
        void RequestStep() => StepRequested?.Invoke();
        void RequestStop() => StopRequested?.Invoke();
        void RequestOverview() => OverviewRequested?.Invoke();

        Wire("OpenCsv", RequestOpenCsv);
        Wire("Library", () => LibraryRequested?.Invoke(ActionButton("Library")));
        Alternate("InstrumentLibrary", "Library", () => LibraryRequested?.Invoke(ActionButton("Instrument")), "Instrument");
        Alternate("MenuLibrary", "Library", () => LibraryRequested?.Invoke(ActionButton("Pane")));
        Wire("FitData", RequestFitData);
        Wire("OpenIndicators", RequestOpenIndicators);
        Wire("SelectRange", RequestSelectRange);
        Wire("Step", RequestStep);
        Wire("Stop", RequestStop);
        Wire("Overview", RequestOverview);
        Wire("Play", () => PlayRequested?.Invoke());
        Wire("Pause", () => PauseRequested?.Invoke());
        Wire("AdjustStart", () => AdjustStartRequested?.Invoke(), "Position");
        Wire("AdjustEnd", () => AdjustEndRequested?.Invoke(), "Position");
        Wire("ClearSavedReplay", () => ClearReplayRequested?.Invoke(), "Feedback");
        Wire("SplitRight", () => SplitRightRequested?.Invoke(), "Pane");
        Wire("SplitBelow", () => SplitBelowRequested?.Invoke(), "Pane");
        Wire("CloseChart", () => CloseRequested?.Invoke(), "Pane");
        Alternate("ReplaceFile", "OpenCsv", RequestOpenCsv, "Instrument");
        Alternate("RecoverFile", "OpenCsv", RequestOpenCsv, "Feedback");
        Alternate("NewRange", "SelectRange", RequestSelectRange, "Position");
        Alternate("MenuOpen", "OpenCsv", RequestOpenCsv);
        Alternate("MenuFit", "FitData", RequestFitData);
        Alternate("MenuIndicators", "OpenIndicators", RequestOpenIndicators);
        Alternate("MenuStep", "Step", RequestStep);
        Alternate("MenuStop", "Stop", RequestStop);
        Alternate("MenuOverview", "Overview", RequestOverview);

        var time = this.FindControl<TextBox>("SeekUtc")!;
        Wire("SeekReplay", () => SeekRequested?.Invoke(time.Text ?? ""));
        time.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !ActionButton("SeekReplay").IsEnabled) return;
            e.Handled = true;
            SeekRequested?.Invoke(time.Text ?? "");
        };
        var timeframe = this.FindControl<ComboBox>("Timeframe")!;
        timeframe.SelectionChanged += (_, _) =>
        {
            if (updatingTimeframe || timeframe.SelectedItem is not { } item) return;
            ActionButton("Interval").Flyout!.Hide();
            TimeframeRequested?.Invoke(item);
        };
        Inspection.PickRequested += () => ActionButton("Price").Flyout!.Hide();
        Membership.CreateRequested += () => ActionButton("Target").Flyout!.Hide();
        Membership.LeaveRequested += () => ActionButton("Target").Flyout!.Hide();
        Membership.JoinRequested += _ => ActionButton("Target").Flyout!.Hide();
        if (replay is { } current)
        {
            replay = null;
            ShowReplay(current);
        }
        else ArrangeActions();
    }

    public void ShowSource(string? symbol, string summary, System.Collections.IEnumerable timeframes,
        object current, bool canChange, string? hint = null)
    {
        bool changed = instrument != symbol;
        instrument = symbol;
        Describe(ActionButton("Instrument"), $"{symbol} · Recording details and file actions");
        SetText("DatasetSummary", summary);
        SetText("SourceHint", hint);
        ActionButton("Interval").Content = current.ToString();
        Describe(ActionButton("Interval"), $"Timeframe · {current}");
        SetText("TimeframeHint", canChange ? null : hint ?? "Return to Overview to change timeframe.");
        updatingTimeframe = true;
        try
        {
            var selector = this.FindControl<ComboBox>("Timeframe")!;
            selector.ItemsSource = timeframes;
            selector.SelectedItem = current;
            selector.IsEnabled = canChange;
        }
        finally { updatingTimeframe = false; }
        if (changed) ArrangeActions();
    }

    public void ShowReplay(ToolbarReplay state)
    {
        if (replay == state) return;
        var transport = this.FindControl<Panel>("Transport")!;
        bool keepFocus = transport.IsKeyboardFocusWithin && state.HasRange;
        // While both actions are disabled, keep focus at their shared location. Moving
        // elsewhere during preparation leaves the panel and cancels the handoff.
        if (keepFocus && !state.CanPlay && !state.CanPause) transport.Focus(NavigationMethod.Tab);
        replay = state;
        var target = state.Target;
        Describe(ActionButton("Target"), $"Replay target · {target}");
        ActionButton("Target").Classes.Set("linked", state.Linked);
        void Transport(string name, string label, bool enabled)
        {
            var button = ActionButton(name);
            button.IsEnabled = enabled;
            Describe(button, $"{label} · {target}");
        }
        Transport("SelectRange", "Select range", state.CanSelect);
        Transport("Play", "Play", state.CanPlay);
        Transport("Pause", "Pause", state.CanPause);
        Transport("Step", "Step event", state.CanStep);
        Transport("Stop", "Stop", state.CanStop);
        Transport("Overview", "Overview", state.CanOverview);
        Describe(ActionButton("MenuStep"), $"Step event · {target}");
        Describe(ActionButton("MenuStop"), $"Stop · {target}");
        Describe(ActionButton("MenuOverview"), $"Overview · {target}");
        ActionButton("AdjustStart").IsEnabled = ActionButton("AdjustEnd").IsEnabled = state.HasRange && state.CanSelect;
        ActionButton("SeekReplay").IsEnabled = state.CanSeek;
        SetText("ReplayRange", state.Range);
        SetText("ReplayClock", state.Clock);
        Describe(ActionButton("Position"), $"{state.Range} {state.Clock} · Range and UTC seek");
        ActionButton("Position").Classes.Set("primary", state.Picking);
        ArrangeActions();
        if (keepFocus && (state.CanPlay || state.CanPause))
        {
            var action = ActionButton(state.Playing ? "Pause" : "Play");
            if (!action.IsFocused) action.Focus(NavigationMethod.Tab);
        }
    }

    public void ShowPrice(string? pinned, string? sizes, string readout, bool picking)
    {
        bool changed = price != pinned || quantities != sizes || pickingPrice != picking;
        price = pinned;
        quantities = sizes;
        pickingPrice = picking;
        Describe(ActionButton("Price"), $"Inspect price · {readout}");
        ActionButton("Price").Classes.Set("pin", price is not null || picking);
        if (changed) ArrangeActions();
    }

    public void ShowFeedback(string? status, string? error, string? notice, string? replayStatus,
        string? seekError, string? coverage, string? detail, bool canClear)
    {
        string? previous = message;
        message = error ?? seekError ?? notice ?? replayStatus ?? status ?? coverage ?? detail;
        var button = ActionButton("Feedback");
        if (message is null && button.Flyout is Flyout { IsOpen: true, Content: Control content } flyout)
        {
            // Check focus before hiding any recovery action. The opener is about to disappear too.
            bool returnFocus = content.IsKeyboardFocusWithin;
            flyout.Hide();
            if (returnFocus) ActionButton("Pane").Focus(NavigationMethod.Tab);
        }

        SetText("LoadStatus", status);
        SetText("LoadError", error);
        SetText("Notice", notice);
        SetText("ReplayStatus", replayStatus);
        SetText("SeekError", seekError);
        SetText("SeekNotice", seekError);
        SetText("Coverage", coverage);
        SetText("FootprintStatus", detail);
        ActionButton("ClearSavedReplay").IsVisible = canClear;
        ActionButton("RecoverFile").IsVisible = error is not null || canClear;
        button.Classes.Set("warning", error != null || seekError != null || canClear || notice != null || replayStatus != null || coverage != null);
        Describe(button, string.Join("\n", new[] { error, seekError, notice, replayStatus, status, coverage, detail }.Where(t => t != null)));
        if (previous != message) ArrangeActions();
    }

    private void SetText(string name, string? text)
    {
        var label = Label(name);
        label.Text = text;
        label.IsVisible = !string.IsNullOrEmpty(text);
    }

    // Reserve compact targets first. Grow labels and promote secondary actions only
    // when the pane (independent of its host window) has room for the entire item.
    private void ArrangeActions()
    {
        // Below the width of the seven compact actions and the symbol, let
        // the Viewbox shrink the whole strip together, keeping every target.
        double width = Math.Max(180, Math.Floor(Bounds.Width));
        this.FindControl<Grid>("Actions")!.Width = width;
        double remaining = width;
        var state = replay;
        bool loaded = instrument != null;
        bool range = state?.HasRange == true;
        bool picking = state?.Picking == true;
        bool position = state?.Position is not null;
        bool select = loaded && !position && state?.CanSelect == true;
        bool inspect = range || price is not null;
        bool tight = width < 260;
        double icon = tight ? 20 : width < 340 ? 24 : 28;
        double Reserve(double amount) { remaining -= amount; return amount; }
        double Grow(double amount) => Reserve(Math.Clamp(remaining, 0, amount));
        bool Fits(double width) => remaining >= width;
        void Slot(string name, double width)
        {
            var button = ActionButton(name);
            button.IsVisible = width > 0;
            if (width > 0) button.Width = width;
        }

        Slot("Pane", Reserve(icon));
        double feedback = message is null ? 0 : Reserve(icon);
        double pin = inspect ? Reserve(icon) : 0;
        double clock = position ? Reserve(icon) : 0;
        double primary = range || select ? Reserve(icon) : 0;
        // Fix everything to the left of Play by pane width. Adding Stop, a
        // warning or a resting quantity must not move Pause under the pointer.
        double target = loaded ? Reserve(tight ? 24 : width < 620 ? 36 : 92) : 0;
        double timeframe = loaded ? Reserve(34) : 0;
        Slot("Interval", timeframe);
        var divider = this.FindControl<Border>("Divider")!;
        divider.IsVisible = loaded && width >= 300;
        if (divider.IsVisible) Reserve(7);
        double symbolWidth = width >= 760 && instrument?.Length > 8 ? 138 : 66;
        if (range && tight) symbolWidth = Math.Min(symbolWidth, width - target - timeframe - 5 * icon);
        double symbol = loaded ? Grow(symbolWidth) : 0;
        Slot("OpenCsv", loaded ? 0 : Grow(162));
        Slot("Library", !loaded && Fits(108) ? Reserve(108) : 0);
        if (select && Fits(66)) primary += Reserve(66);
        if (picking && position) clock += Grow(142);
        // Keep financial values whole. Allow a full digit per character, and
        // fall back to the named pin when only part of the price would fit.
        var pinText = pickingPrice ? " Pick" : price is null ? "" : $" {price}";
        var labelWidth = Math.Max(0, 18 + pinText.Length * 8 - icon);
        if (Fits(labelWidth)) pin += Reserve(labelWidth);
        else pinText = "";
        if (clock > 0 && !picking && Fits(76)) clock += Reserve(76);
        Slot("Step", range && Fits(28) ? Reserve(28) : 0);
        Slot("Stop", range && state?.Clock != null && Fits(28) ? Reserve(28) : 0);
        Slot("Overview", state?.CanOverview == true && Fits(28) ? Reserve(28) : 0);
        if (pinText.Length > 0 && !pickingPrice && quantities is not null && Fits((quantities.Length + 2) * 8))
        {
            pin += Reserve((quantities.Length + 2) * 8);
            pinText += $"  {quantities}";
        }
        if (feedback > 0 && Fits(72)) feedback += Grow(112);
        Slot("FitData", Fits(40) ? Reserve(40) : 0);
        Slot("OpenIndicators", Fits(86) ? Reserve(86) : 0);
        if (feedback > 0 && Fits(60) && message?.Length > 21) feedback += Grow(180);

        Slot("Instrument", symbol);
        Label("Symbol").Text = symbol < 36 && !string.IsNullOrEmpty(instrument)
            ? System.Globalization.StringInfo.GetNextTextElement(instrument) : instrument;
        Slot("Target", target);
        Slot("SelectRange", select ? primary : 0);
        Slot("Play", range && state?.Playing != true ? primary : 0);
        Slot("Pause", range && state?.Playing == true ? primary : 0);
        Slot("Price", pin);
        Slot("Position", clock);
        Slot("Feedback", feedback);
        ActionButton("OpenCsv").Content = ActionButton("OpenCsv").Width >= 155 ? "Open Databento file…" : "Open…";
        ActionButton("SelectRange").Content = primary > icon ? "Select range" : "[ ]";
        Label("TargetName").Text = state?.Linked == true ?
            (target > 60 ? state.Target : state.ShortTarget ?? "G") :
            target > 60 ? "Independent" : target >= 35 ? "Solo" : "S";
        this.FindControl<PathIcon>("ClockIcon")!.IsVisible = clock < 52 && !picking;
        Label("PositionLabel").Text = picking && clock < 110
            ? clock < 36 ? "?" : state?.ShortPrompt
            : clock < 52 ? "" : state?.Position;
        Label("PinLabel").Text = pinText;
        Label("Message").Text = feedback < 80 ? "!" : message;
        ActionButton("MenuFit").IsVisible = !ActionButton("FitData").IsVisible;
        ActionButton("MenuIndicators").IsVisible = !ActionButton("OpenIndicators").IsVisible;
        ActionButton("MenuStep").IsVisible = range && !ActionButton("Step").IsVisible;
        ActionButton("MenuStop").IsVisible = range && !ActionButton("Stop").IsVisible;
        ActionButton("MenuOverview").IsVisible = state?.CanOverview == true && !ActionButton("Overview").IsVisible;
    }

    public string? ContractYearText { get => GetValue(ContractYearTextProperty); set => SetValue(ContractYearTextProperty, value); }
    public bool ShowContractYear { get => GetValue(ShowContractYearTextProperty); set => SetValue(ShowContractYearTextProperty, value); }
    public bool CanOpen { get => GetValue(CanOpenProperty); set => SetValue(CanOpenProperty, value); }
    public bool CanFit { get => GetValue(CanFitProperty); set => SetValue(CanFitProperty, value); }
    public ICommand? OpenCommand { get => GetValue(OpenCommandProperty); set => SetValue(OpenCommandProperty, value); }
    public ICommand? FitCommand { get => GetValue(FitCommandProperty); set => SetValue(FitCommandProperty, value); }
    public ICommand? IndicatorsCommand { get => GetValue(IndicatorsCommandProperty); set => SetValue(IndicatorsCommandProperty, value); }
}
