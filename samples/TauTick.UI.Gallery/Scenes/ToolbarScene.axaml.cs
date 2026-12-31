using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Dock.Controls.ProportionalStackPanel;
using TauTick.Charting;
using TauTick.SyntheticData;

namespace TauTick.UI.Gallery.Scenes;
public partial class ToolbarScene : UserControl
{
    private readonly ContentTabBar _tabs;
    private bool _tabsWired;
    private sealed class SampleTab
    {
        public List<Control> Panes { get; } = [];
        public Grid? ReplayPane { get; set; }
        public Orientation Orientation { get; set; }
    }
    private readonly Dictionary<string, SampleTab> _samples = [];
    private SampleTab Sample => _samples[_selected];
    private string _selected = "chart";
    public ToolbarScene() : this(new ContentTabBar()) { }
    public ToolbarScene(ContentTabBar tabs) { _tabs = tabs; InitializeComponent(); InitializeComponentState(); }
    private void InitializeComponentState()
    {
        Preview.Styles.Add(FluentDesign.PaneSplitter<ProportionalStackPanelSplitter>(ProportionalStackPanelSplitter.ThicknessProperty));
        // Markup reload replaces the panel and its chart template together.
        _samples.Clear();
        var initial = _samples["chart"] = new();
        initial.Panes.Add(CreateChart(initial));
        if (!_tabsWired)
        {
            InitializeTabs();
            _tabsWired = true;
        }
        else
        {
            _samples.TryAdd(_selected, new());
            ShowPanes();
        }
    }

    private Grid CreateChart(SampleTab tab)
    {
        var pane = (Grid)((IDataTemplate)Preview.Resources["ChartPane"]!).Build(DataContext)!;
        bool loadedRange = tab.ReplayPane is null;
        if (loadedRange) tab.ReplayPane = pane;
        var chart = pane.Children.OfType<BarChart>().Single();
        chart.DisplayZone = DisplayTimeZone.FixedOffset(345);
        chart.SetDataset(SyntheticBars.Create("gallery-synthetic-fixture"));
        var symbol = loadedRange ? "SYN" : "SYNTHETIC-LONG-CONTRACT";
        if (!loadedRange) AutomationProperties.SetAutomationId(chart, "RightChart");
        var toolbar = pane.Children.OfType<ChartToolbar>().Single();
        toolbar.FindControl<Button>("ChartGrip")!.Click += (_, _) => Report("Drag chart requested. Docking is available in Desktop.");
        toolbar.FitCommand = new PresentationCommand(chart.FitToData);
        var groups = toolbar.Membership;
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        string[] timeframes = ["M1", "M5", "M30"];
        string timeframe = "M1";
        bool playing = false, picking = false, linked = false;
        void Report(string message) => (DataContext as GalleryState)?.Report(message);
        void Refresh()
        {
            chart.PickingBars = picking;
            toolbar.ShowSource(symbol, "Invented minute bars · Gallery fixture", timeframes, timeframe, !playing);
            groups.ShowGroups([new(id, "Synthetic replay 1")], linked ? id : null, true);
            toolbar.ShowReplay(new(linked ? "Synthetic replay 1" : "Independent", linked,
                picking ? "Pick first" : loadedRange ? "05:45:01 UTC+05:45" : null,
                loadedRange ? "[05:45, 05:46) UTC+05:45 · end exclusive" : "Choose the first synthetic candle.",
                loadedRange ? $"{(playing ? "Playing" : "Paused")} · synthetic record 5" : null,
                HasRange: loadedRange, Picking: picking, Playing: playing, CanSelect: true, CanPlay: !playing,
                CanPause: playing, CanStep: loadedRange, CanStop: loadedRange, CanOverview: picking || loadedRange,
                CanSeek: loadedRange, ShortTarget: "G1", ShortPrompt: "First"));
        }
        groups.CreateRequested += () => { linked = true; Refresh(); Report("Created synthetic replay group."); };
        groups.JoinRequested += _ => { linked = true; Refresh(); };
        groups.LeaveRequested += () => { linked = false; Refresh(); };
        toolbar.TimeframeRequested += item => { timeframe = (string)item; Refresh(); };
        toolbar.StepRequested += () => Report("Step event requested.");
        toolbar.SeekRequested += utc => Report("Seek UTC requested: " + utc);
        toolbar.PlayRequested += () => { playing = true; Refresh(); };
        toolbar.PauseRequested += () => { playing = false; Refresh(); };
        toolbar.StopRequested += () => { playing = false; Refresh(); Report("Stop requested."); };
        toolbar.OverviewRequested += () => { playing = picking = false; Refresh(); Report("Overview requested."); };
        toolbar.SelectRequested += () => { picking = true; Refresh(); };
        toolbar.AdjustStartRequested += () => Report("Adjust start requested.");
        toolbar.AdjustEndRequested += () => Report("Adjust end requested.");
        toolbar.SplitRightRequested += () => Split(Orientation.Horizontal);
        toolbar.SplitBelowRequested += () => Split(Orientation.Vertical);
        toolbar.CloseRequested += () => Close(pane);
        chart.BarClicked += _ => { if (picking) { picking = false; loadedRange = true; Refresh(); } };
        Refresh();
        InitializePrices(chart, toolbar, loadedRange);
        return pane;
    }

    private void InitializePrices(BarChart chart, ChartToolbar toolbar, bool pinnedInitially)
    {
        var control = toolbar.Inspection;
        decimal? pinned = pinnedInitially ? 100.25m : null;
        var choice = new ReplayPriceChoice("05:45:01.000000037 UTC+05:45  ·  #5  ·  Bid 0 → 12 (+12)  ·  Offer 0 → 0 (0)  ·  Reported volume 0",
            () => (DataContext as GalleryState)?.Report("Inspected synthetic event 5."));
        void Show()
        {
            chart.WatchedPrice = pinned;
            bool sample = pinned == 100.25m;
            var price = pinned?.ToString("G29", System.Globalization.CultureInfo.InvariantCulture);
            var readout = chart.PickingPrice ? "Click a price on the plot." :
                pinned is null ? "Resting liquidity" : $"{price}  ·  Bid {(sample ? 12 : 0)}  ·  Offer 0";
            toolbar.ShowPrice(price, sample ? "B 12  O 0" : "B 0  O 0", readout, chart.PickingPrice);
            control.Show(true, chart.PickingPrice, price, readout,
                sample ? "Inspect price history · 1 event" : "No qualifying events since the range opened", sample ? [choice] : []);
        }
        void Set(decimal? price) { pinned = price; chart.PickingPrice = false; Show(); }
        control.PickRequested += () => { chart.PickingPrice = !chart.PickingPrice; Show(); };
        chart.PricePicked += price => Set(price);
        control.ClearRequested += () => Set(null);
        control.PinRequested += text =>
        {
            if (decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture,
                out var price) && price % 0.25m == 0) Set(price);
            else control.ShowError("Enter a multiple of the synthetic 0.25 tick.");
        };
        Show();
    }
    private WidgetChooser EmptyPane()
    {
        var chooser = new WidgetChooser();
        chooser.ChartRequested += () => AddChart(chooser);
        chooser.CloseRequested += () => Close(chooser);
        return chooser;
    }

    private void Split(Orientation orientation)
    {
        Sample.Orientation = orientation;
        if (Sample.Panes.Count == 1) Sample.Panes.Insert(0, EmptyPane());
        ShowPanes();
    }

    private void AddChart(WidgetChooser? target = null)
    {
        var panes = Sample.Panes;
        target ??= panes.OfType<WidgetChooser>().FirstOrDefault();
        if (target is not null) panes[panes.IndexOf(target)] = CreateChart(Sample);
        else if (panes.Count == 1)
        {
            Sample.Orientation = Orientation.Horizontal;
            panes.Add(CreateChart(Sample));
        }
        else return;
        ShowPanes();
    }

    private void Close(Control pane)
    {
        if (Sample.ReplayPane == pane) Sample.ReplayPane = null;
        Sample.Panes.Remove(pane);
        ShowPanes();
        if (Sample.Panes[0] is Grid grid) grid.Children.OfType<BarChart>().Single().Focus();
        else Sample.Panes[0].FindControl<Button>("ChooseWidget")!.Focus();
    }

    private void ShowPanes()
    {
        var panes = Sample.Panes;
        if (panes.Count == 0) panes.Add(EmptyPane());
        Preview.Children.Clear();
        Preview.Orientation = Sample.Orientation;
        foreach (var pane in panes)
        {
            if (Preview.Children.Count > 0) Preview.Children.Add(new ProportionalStackPanelSplitter { ZIndex = 1 });
            if (pane is WidgetChooser chooser) chooser.CanClose = panes.Count > 1;
            ProportionalStackPanel.SetProportion(pane, 1d / panes.Count);
            ProportionalStackPanel.SetCollapsedProportion(pane, 1d / panes.Count);
            Preview.Children.Add(pane);
        }
    }

    private void InitializeTabs()
    {
        var tabs = _tabs;
        var items = new List<ContentTabItem> { new("chart", "Synthetic chart"), new("empty", "Long content tab label") };
        var number = 2;
        void Select(string id)
        {
            _samples.TryAdd(id, new());
            _selected = id;
            tabs.SetTabs(items, id);
            ShowPanes();
        }
        tabs.SelectionRequested += Select;
        tabs.AddRequested += () => { var id = "empty-" + ++number; items.Add(new(id, "Empty " + number)); Select(id); };
        tabs.NewChartRequested += () => AddChart();
        tabs.CloseRequested += id =>
        {
            items.RemoveAll(t => t.Id == id);
            _samples.Remove(id);
            if (items.Count == 0) items.Add(new("empty", "Empty"));
            Select(items[0].Id);
        };
        tabs.RenameRequested += (id, name) => { var i = items.FindIndex(t => t.Id == id); items[i] = items[i] with { Title = name }; Select(_selected); };
        tabs.DetachRequested += _ => { if (DataContext is GalleryState state) state.Report("Detach requested; cross-window ownership is exercised in Desktop."); };
        tabs.DragMoved += drag => tabs.ShowDrop(tabs.InsertionAt(drag.Position), tabs.HeaderAt(drag.Position));
        tabs.DragCompleted += drag =>
        {
            tabs.ShowDrop(null, null);
            if (tabs.HeaderAt(drag.Position) is { } target && target != drag.Id && DataContext is GalleryState state)
                state.Report("Tile requested. Choose a side in Desktop.");
            if (tabs.InsertionAt(drag.Position) is not { } insertion) return;
            var index = items.FindIndex(t => t.Id == drag.Id); var item = items[index];
            items.RemoveAt(index); if (insertion > index) insertion--;
            items.Insert(insertion, item); Select(_selected);
        };
        Select(_selected);
    }
}
