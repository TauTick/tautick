using Avalonia.Controls;
using TauTick.Charting;
using TauTick.SyntheticData;

namespace TauTick.UI.Gallery.Scenes;
public partial class ToolbarScene : UserControl
{
    private readonly WindowHeader _header;
    private bool _tabsWired;
    private readonly HashSet<string> _left = ["chart"];
    private readonly HashSet<string> _right = [];
    private string _selected = "chart";
    public ToolbarScene() : this(new WindowHeader()) { }
    public ToolbarScene(WindowHeader header) { _header = header; InitializeComponent(); InitializeComponentState(); }
    private void InitializeComponentState()
    {
        if (!_tabsWired) { InitializeTabs(); _tabsWired = true; }
        InitializePane("Toolbar", "PreviewChart", "SYN", true);
        InitializePane("OtherToolbar", "RightChart", "SYNTHETIC-LONG-CONTRACT", false);
        this.FindControl<WidgetChooser>("LeftChooser")!.ChartRequested += () => Fill(_left);
        this.FindControl<WidgetChooser>("RightChooser")!.ChartRequested += () => Fill(_right);
        ShowPanes();
    }

    private void InitializePane(string name, string chartName, string symbol, bool loadedRange)
    {
        var chart = this.FindControl<BarChart>(chartName)!;
        chart.SetDataset(SyntheticBars.Create("gallery-synthetic-fixture"));
        var toolbar = this.FindControl<ChartToolbar>(name)!;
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
                picking ? "Pick first" : loadedRange ? "07:00:01 EST" : null,
                loadedRange ? "[12:00, 12:01) UTC · end exclusive" : "Choose the first synthetic candle.",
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
        toolbar.LibraryRequested += _ => Report("Data Library requested.");
        toolbar.SeekRequested += utc => Report("Seek UTC requested: " + utc);
        toolbar.PlayRequested += () => { playing = true; Refresh(); };
        toolbar.PauseRequested += () => { playing = false; Refresh(); };
        toolbar.StopRequested += () => { playing = false; Refresh(); Report("Stop requested."); };
        toolbar.OverviewRequested += () => { playing = picking = false; Refresh(); Report("Overview requested."); };
        toolbar.SelectRequested += () => { picking = true; Refresh(); };
        toolbar.AdjustStartRequested += () => Report("Adjust start requested.");
        toolbar.AdjustEndRequested += () => Report("Adjust end requested.");
        toolbar.SplitRightRequested += () => Fill(_right);
        toolbar.SplitBelowRequested += () => Report("Split below requested.");
        toolbar.CloseRequested += () => Report("Close chart requested.");
        chart.BarClicked += _ => { if (picking) { picking = false; loadedRange = true; Refresh(); } };
        Refresh();
        InitializePrices(chart, toolbar, loadedRange);
    }

    private void InitializePrices(BarChart chart, ChartToolbar toolbar, bool pinnedInitially)
    {
        var control = toolbar.Inspection;
        decimal? pinned = pinnedInitially ? 100.25m : null;
        var choice = new ReplayPriceChoice("12:00:01.000000037 UTC  ·  #5  ·  Bid 0 → 12 (+12)  ·  Offer 0 → 0 (0)  ·  Reported volume 0",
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
    private void Fill(HashSet<string> pane)
    {
        pane.Add(_selected);
        ShowPanes();
    }

    private void ShowPanes()
    {
        var single = _selected == "chart" && !_right.Contains(_selected);
        var chart = this.FindControl<Grid>("LeftPane")!;
        Grid.SetColumnSpan(chart, single ? 3 : 1);
        chart.IsVisible = _left.Contains(_selected);
        this.FindControl<WidgetChooser>("LeftChooser")!.IsVisible = !chart.IsVisible;
        this.FindControl<Border>("Divider")!.IsVisible = !single;
        this.FindControl<Grid>("RightPane")!.IsVisible = _right.Contains(_selected);
        this.FindControl<WidgetChooser>("RightChooser")!.IsVisible = !single && !_right.Contains(_selected);
    }

    private void InitializeTabs()
    {
        var tabs = _header.Tabs;
        var items = new List<ContentTabItem> { new("chart", "Synthetic chart"), new("empty", "Long content tab label") };
        var number = 2;
        void Select(string id)
        {
            _selected = id;
            tabs.SetTabs(items, id);
            ShowPanes();
        }
        tabs.SelectionRequested += Select;
        tabs.AddRequested += () => { var id = "empty-" + ++number; items.Add(new(id, "Empty " + number)); Select(id); };
        tabs.NewChartRequested += () => Fill(_left.Contains(_selected) ? _right : _left);
        tabs.CloseRequested += id =>
        {
            items.RemoveAll(t => t.Id == id);
            _left.Remove(id);
            _right.Remove(id);
            if (items.Count == 0) items.Add(new("empty", "Empty"));
            Select(items[0].Id);
        };
        tabs.RenameRequested += (id, name) => { var i = items.FindIndex(t => t.Id == id); items[i] = items[i] with { Title = name }; Select(_selected); };
        tabs.DetachRequested += _ => { if (DataContext is GalleryState state) state.Report("Detach requested; cross-window ownership is exercised in Desktop."); };
        _header.AddChartRequested += () =>
        {
            if (items.All(item => item.Id != "chart")) items.Add(new("chart", "Synthetic chart"));
            _left.Add("chart");
            Select("chart");
        };
        _header.ResearchRequested += () => (DataContext as GalleryState)?.Report("Research workspace requested.");
        _header.SaveWorkspaceRequested += () => (DataContext as GalleryState)?.Report("Save workspace requested.");
        _header.LoadWorkspaceRequested += () => (DataContext as GalleryState)?.Report("Load workspace requested.");
        _header.ExitRequested += () => (TopLevel.GetTopLevel(this) as Window)?.Close();
        tabs.DragMoved += drag => tabs.ShowInsertion(tabs.InsertionAt(drag.Position));
        tabs.DragCompleted += drag =>
        {
            tabs.ShowInsertion(null);
            if (tabs.InsertionAt(drag.Position) is not { } insertion) return;
            var index = items.FindIndex(t => t.Id == drag.Id); var item = items[index];
            items.RemoveAt(index); if (insertion > index) insertion--;
            items.Insert(insertion, item); Select(_selected);
        };
        Select(_selected);
    }
}
