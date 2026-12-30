using Avalonia.Automation;
using Avalonia.Controls;
using Dock.Controls.ProportionalStackPanel;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Avalonia.Core;
using Dock.Model.Core;
using TauTick.Charting;
using TauTick.SyntheticData;

namespace TauTick.UI.Gallery.Scenes;

public partial class LayoutsScene : UserControl
{
    public LayoutsScene()
    {
        InitializeComponent();
        InitializeComponentState();
    }

    private void InitializeComponentState()
    {
        var factory = new Factory();
        var left = Pane("Left", Chart("SYN", false), Chart("Pinned", true));
        var right = Pane("Right", Chart("Reference", true));
        var split = new ProportionalDock
        {
            Id = "Split", Orientation = Dock.Model.Core.Orientation.Horizontal,
            VisibleDockables = factory.CreateList<IDockable>(left, new ProportionalDockSplitter(), right),
            ActiveDockable = left
        };
        var root = factory.CreateRootDock();
        root.Id = "Gallery";
        root.VisibleDockables = factory.CreateList<IDockable>(split);
        root.ActiveDockable = split;
        root.Window = new DockWindow { Id = "GallerySurface", Layout = root, Factory = factory };
        factory.InitLayout(root);
        Surface.Styles.Add(FluentDesign.PaneSplitter<ProportionalStackPanelSplitter>(ProportionalStackPanelSplitter.ThicknessProperty));
        StackPanes.IsCheckedChanged += (_, _) => split.Orientation = StackPanes.IsChecked == true
            ? Dock.Model.Core.Orientation.Vertical : Dock.Model.Core.Orientation.Horizontal;
        Surface.Factory = factory;
        Surface.Layout = root;

        DocumentDock Pane(string id, params Document[] charts) => new()
        {
            Id = id, Proportion = 0.5, CanCreateDocument = false, EnableWindowDrag = false,
            VisibleDockables = factory.CreateList<IDockable>(charts), ActiveDockable = charts[0]
        };
    }

    private static Document Chart(string title, bool pinned) => new()
    {
        Id = title, Title = title, CanClose = false, CanPin = false, CanFloat = false, CanDrag = false,
        Content = new Func<IServiceProvider, object>(_ =>
        {
            var chart = new BarChart { Focusable = true };
            chart.SetDataset(SyntheticBars.Create("gallery-synthetic-fixture"));
            if (pinned) chart.WatchedPrice = 100.25m;
            AutomationProperties.SetAutomationId(chart, "DockChart-" + title);
            return chart;
        })
    };
}
