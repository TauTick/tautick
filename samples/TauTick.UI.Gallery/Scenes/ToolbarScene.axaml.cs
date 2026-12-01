using Avalonia.Controls;
using TauTick.Charting;
using TauTick.SyntheticData;

namespace TauTick.UI.Gallery.Scenes;
public partial class ToolbarScene : UserControl
{
    private readonly WindowHeader _header;
    private bool _tabsWired;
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
    private void InitializeTabs()
    {
        var tabs = _header.Tabs;
        var items = new List<ContentTabItem> { new("chart", "Synthetic chart"), new("empty", "Long content tab label") };
        var selected = "chart";
        var number = 2;
        void Select(string id)
        {
            selected = id;
            tabs.SetTabs(items, id);
            this.FindControl<BarChart>("PreviewChart")!.IsVisible = id == "chart";
            this.FindControl<TextBlock>("EmptyTab")!.IsVisible = id != "chart";
        }
        tabs.SelectionRequested += Select;
        tabs.AddRequested += () => { var id = "empty-" + ++number; items.Add(new(id, "Empty " + number)); Select(id); };
        tabs.CloseRequested += id => { items.RemoveAll(t => t.Id == id); if (items.Count == 0) items.Add(new("empty", "Empty")); Select(items[0].Id); };
        tabs.RenameRequested += (id, name) => { var i = items.FindIndex(t => t.Id == id); items[i] = items[i] with { Title = name }; Select(selected); };
        tabs.DetachRequested += _ => { if (DataContext is GalleryState state) state.Report("Detach requested; cross-window ownership is exercised in Desktop."); };
        _header.AddChartRequested += () =>
        {
            if (items.All(item => item.Id != "chart")) items.Add(new("chart", "Synthetic chart"));
            Select("chart");
        };
        _header.ExitRequested += () => (TopLevel.GetTopLevel(this) as Window)?.Close();
        tabs.DragMoved += drag => tabs.ShowInsertion(tabs.InsertionAt(drag.Position));
        tabs.DragCompleted += drag =>
        {
            tabs.ShowInsertion(null);
            if (tabs.InsertionAt(drag.Position) is not { } insertion) return;
            var index = items.FindIndex(t => t.Id == drag.Id); var item = items[index];
            items.RemoveAt(index); if (insertion > index) insertion--;
            items.Insert(insertion, item); Select(selected);
        };
        Select(selected);
    }
}
