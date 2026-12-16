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
        var groups = this.FindControl<ReplayGroupControl>("ReplayGroups")!;
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        void Show(Guid? selected) => groups.ShowGroups([new(id, "Synthetic replay")], selected, true, false);
        Show(null);
        groups.CreateRequested += () => { Show(id); if (DataContext is GalleryState state) state.Report("Created synthetic replay group."); };
        groups.JoinRequested += selected => Show(selected);
        groups.LeaveRequested += () => Show(null);
        groups.StepRequested += () => { if (DataContext is GalleryState state) state.Report("Step event requested."); };
        groups.SeekRequested += utc => { if (DataContext is GalleryState state) state.Report("Seek UTC requested: " + utc); };
        var chart = this.FindControl<BarChart>("PreviewChart")!;
        chart.SetDataset(SyntheticBars.Create("gallery-synthetic-fixture"));
        this.FindControl<BarChart>("RightChart")!.SetDataset(SyntheticBars.Create("gallery-right-fixture"));
        this.FindControl<WidgetChooser>("LeftChooser")!.ChartRequested += () => Fill(_left);
        this.FindControl<WidgetChooser>("RightChooser")!.ChartRequested += () => Fill(_right);
        ShowPanes();
        InitializePrices(chart);
        this.FindControl<ChartToolbar>("Toolbar")!.FitCommand = new PresentationCommand(chart.FitToData);
    }
    private void InitializePrices(BarChart chart)
    {
        var control = this.FindControl<ReplayPriceControl>("ReplayPrices")!;
        decimal? pinned = 100.25m;
        var choice = new ReplayPriceChoice("12:00:01.000000037 UTC  ·  #5  ·  Bid 0 → 12 (+12)  ·  Offer 0 → 0 (0)  ·  Reported volume 0",
            () => (DataContext as GalleryState)?.Report("Inspected synthetic event 5."));
        void Show()
        {
            chart.WatchedPrice = pinned;
            bool sample = pinned == 100.25m;
            var price = pinned?.ToString("G29", System.Globalization.CultureInfo.InvariantCulture);
            control.Show(true, chart.PickingPrice, price, chart.PickingPrice ? "Click a price on the plot." :
                pinned is null ? "Resting liquidity" : $"{price}  ·  Bid {(sample ? 12 : 0)}  ·  Offer 0",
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
        var chart = this.FindControl<BarChart>("PreviewChart")!;
        Grid.SetColumnSpan(chart, single ? 3 : 1);
        chart.IsVisible = _left.Contains(_selected);
        this.FindControl<WidgetChooser>("LeftChooser")!.IsVisible = !chart.IsVisible;
        this.FindControl<Border>("Divider")!.IsVisible = !single;
        this.FindControl<BarChart>("RightChart")!.IsVisible = _right.Contains(_selected);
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
