using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Controls.ProportionalStackPanel;
using Dock.Model.Controls;
using TauTick.Charting;
using TauTick.Desktop.Workspace;
using TauTick.UI;

namespace TauTick.Desktop.Tests;

public sealed partial class WorkspaceTests
{
    private static void InvokeItem(Control parent, string name) =>
        parent.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void ChartCommand(BarChart chart, string label)
    {
        var toolbar = WorkspaceTestUi.Toolbar(chart.FindAncestorOfType<ChartView>()!);
        toolbar.FindControl<Button>(label)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void CheckIndicators(MainWindow host, Guid expected)
    {
        // Route the shortcut through the window, outside either chart's own key handler.
        Assert.True(host.GetVisualDescendants().OfType<ContentTabBar>().Single().Focus());
        host.KeyPress(Key.I, RawInputModifiers.Control, PhysicalKey.I, null);
        var manager = Assert.Single(host.OwnedWindows);
        Assert.Equal($"Indicators · {expected.ToString()[..6]}", manager.Title);
        manager.Close();
        host.Activate();
    }

    private static async Task<(ChartDocument Left, ChartDocument Right)> GroupAndSplit(MainWindow host)
    {
        await WorkspaceTestUi.Ready(host);
        InvokeItem(host.GetVisualDescendants().OfType<WindowHeader>().Single(), "AddChart");
        var left = (ChartDocument)host.ChartHost.ActiveChart!;
        await Panes<DocumentTabStrip>(host, 1);
        InvokeItem(host.GetVisualDescendants().OfType<ContentTabBar>().Single(), "NewChart");
        var charts = await Panes<BarChart>(host, 2);
        Assert.Same(left.LatestChart, charts[0]);
        var right = (ChartDocument)host.ChartHost.ActiveChart!;
        Assert.Same(right.LatestChart, charts[1]);
        Assert.True(charts[1].Focus());
        return (left, right);
    }

    [AvaloniaFact]
    public async Task OverflowArrowsStayInsideTheDocumentTabRowWhenSelectingANarrowChart()
    {
        var host = new MainWindow { Width = 560 };
        host.Show();
        var owner = host.Controller;
        try
        {
            await GroupAndSplit(host);
            owner.SelectedTab!.Views[owner.InitialChart.Id].Title = "Chart 1 · LONG CONTRACT NAME · M5";
            var strip = Assert.Single(await Panes<DocumentTabStrip>(host, 1));
            var first = (Control)strip.ContainerFromIndex(0)!;
            Assert.True(first.Focus());
            WorkspaceTestUi.Press(host, Key.Left, PhysicalKey.ArrowLeft);
            WorkspaceTestUi.Press(host, Key.Right, PhysicalKey.ArrowRight);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            host.UpdateLayout();

            var arrows = strip.GetVisualDescendants().OfType<RepeatButton>().Where(b => b.IsEffectivelyVisible);
            Assert.NotEmpty(arrows);
            Assert.All(arrows, b => Assert.True(b.Bounds.Width <= 24 && b.Bounds.Height <= 24));
            Assert.Equal(24, strip.Bounds.Height);
            Assert.All(await Panes<BarChart>(host, 2), chart => Assert.True(chart.Bounds.Height > 0));
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task ClosingTheFocusedPaneKeepsTheVisibleGroupedChartForCommandsAndRestore()
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            var (left, right) = await GroupAndSplit(host);
            ChartCommand(right.LatestChart, "CloseChart");
            await Panes<WidgetChooser>(host, 1);
            Assert.True(right.IsClosed);
            Assert.Same(left.LatestChart, Assert.Single(await Panes<BarChart>(host, 1)));
            var saved = owner.Capture();
            Assert.Equal(left.Id, saved.ActiveChart);
            Assert.Equal(left.Id, saved.Windows[0].Tabs[0].Layout.FocusedView);
            Assert.Equal(1, saved.Windows[0].Tabs[0].Layout.Root.Children.Single().Children[0].ActiveIndex);
            CheckIndicators(host, left.Id);
            await owner.RestoreAsync(saved);
            var restored = owner.SelectedTab!.Charts[left.Id];
            var displayed = Assert.Single(await Panes<BarChart>(host, 1));
            Assert.Same(restored.LatestChart, displayed);
            CheckIndicators(host, left.Id);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task GroupedPresenterRecreationKeepsRightFocusUntilTheUserChangesIt()
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            var (left, right) = await GroupAndSplit(host);
            var tab = owner.SelectedTab!;
            var header = host.GetVisualDescendants().OfType<ContentTabHeader>().Single();
            InvokeItem(host.GetVisualDescendants().OfType<ContentTabBar>().Single(), "NewTab");
            await Panes<WidgetChooser>(host, 2);
            header.FindControl<Button>("SelectTab")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task CheckRight(MainWindow window)
            {
                var views = await Panes<BarChart>(window, 2);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                Assert.Same(left.LatestChart, views[0]);
                Assert.Same(right.LatestChart, views[1]);
                Assert.Same(right, owner.ActiveChart);
                Assert.Equal(right.Id, tab.ActiveChartId);
                Assert.Same(tab.Views[right.Id], tab.Root.FocusedDockable);
                Assert.Equal(right.Id, owner.Capture().ActiveChart);
                CheckIndicators(window, right.Id);
            }
            await CheckRight(host);
            InvokeItem(header, "DetachTab");
            await CheckRight(owner.Owner(tab).Host!);
            owner.MoveTab(tab, host.Model, 0);
            await CheckRight(host);
            owner.MoveTab(tab, host.Model, 2);
            await CheckRight(host);
            Assert.True(left.LatestChart.Focus());
            CheckIndicators(host, left.Id);
            Assert.True(right.LatestChart.Focus());
            var strip = Assert.Single(await Panes<DocumentTabStrip>(host, 1));
            var first = (Control)strip.ContainerFromIndex(0)!;
            var point = first.TranslatePoint(new(12, first.Bounds.Height / 2), host)!.Value;
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Assert.Same(owner.InitialChart, owner.ActiveChart);
            CheckIndicators(host, owner.InitialChart.Id);
            Assert.True(right.LatestChart.Focus());
            Assert.True(first.Focus());
            Assert.Same(owner.InitialChart, owner.ActiveChart);
            host.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Assert.Same(left, owner.ActiveChart);
            CheckIndicators(host, left.Id);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewWidgetDividesOnlyTheResizedTargetAndRestoresItsGeometry(bool vertical)
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var tabs = host.GetVisualDescendants().OfType<ContentTabBar>().Single();
            if (vertical)
            {
                InvokeItem(host.GetVisualDescendants().OfType<WindowHeader>().Single(), "AddChart");
                await Panes<DocumentTabStrip>(host, 1);
                ChartCommand(Assert.Single(await Panes<BarChart>(host, 1)), "SplitBelow");
            }
            else InvokeItem(tabs, "NewChart");
            var charts = await Panes<BarChart>(host, 2);
            var divider = Assert.Single(await Panes<ProportionalStackPanelSplitter>(host, 1));
            var point = divider.TranslatePoint(new(divider.Bounds.Width / 2, divider.Bounds.Height / 2), host)!.Value;
            var end = point + (vertical ? new Point(0, 100) : new Point(200, 0));
            host.MouseDown(point, MouseButton.Left);
            host.MouseMove(end);
            host.MouseUp(end, MouseButton.Left);
            host.UpdateLayout();
            var panes = WorkspaceDockFactory.Walk(owner.SelectedTab!.Root).OfType<IDocumentDock>().ToArray();
            var share = panes[0].Proportion;
            Assert.InRange(share, .60, .70);
            var original = charts[0].Bounds.Size;
            Assert.True(charts[1].Focus());
            InvokeItem(tabs, "NewChart");
            async Task CheckSplit()
            {
                var actual = await Panes<BarChart>(host, 3);
                var groups = WorkspaceDockFactory.Walk(owner.SelectedTab!.Root).OfType<IDocumentDock>().ToArray();
                Assert.Equal(share, groups[0].Proportion, 3);
                Assert.Equal(vertical ? .5 : (1 - share) / 2, groups[1].Proportion, 3);
                Assert.Equal(groups[1].Proportion, groups[2].Proportion, 3);
                Assert.InRange(actual[0].Bounds.Width, original.Width - 6, original.Width + 6);
                Assert.InRange(actual[0].Bounds.Height, original.Height - 6, original.Height + 6);
                Assert.InRange(Math.Abs(actual[1].Bounds.Width - actual[2].Bounds.Width), 0, 2);
            }
            await CheckSplit();
            await owner.RestoreAsync(owner.Capture());
            await CheckSplit();
        }
        finally { owner.Close(); }
    }

    private static async Task<T[]> Panes<T>(MainWindow host, int count) where T : Control
    {
        T[] items = [];
        for (var i = 0; i < 100; i++)
        {
            host.UpdateLayout();
            items = host.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0)
                .OrderBy(c => c.TranslatePoint(default, host)!.Value.X).ToArray();
            if (items.Length == count) return items;
            await Task.Delay(10);
        }
        Assert.Fail($"Expected {count} visible {typeof(T).Name}, found {items.Length}.");
        return items;
    }

    [AvaloniaTheory]
    [InlineData(1200, 800)]
    [InlineData(560, 632)]
    [InlineData(560, 380)]
    public async Task OneToolbarPerPaneKeepsChartTopAcrossASplitAndDividerMove(int width, int height)
    {
        var host = new MainWindow(picker: new TextPicker(Csv)) { Width = width, Height = height };
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            await owner.InitialChart.Session.OpenAsync();
            var tabs = host.GetVisualDescendants().OfType<ContentTabBar>().Single();
            var top = tabs.TranslatePoint(default, host)!.Value.Y;
            async Task Check(int count)
            {
                foreach (var chart in await Panes<BarChart>(host, count))
                {
                    var bar = WorkspaceTestUi.Toolbar(chart.FindAncestorOfType<ChartView>()!);
                    Assert.Equal(32, bar.Bounds.Height);
                    Assert.InRange(chart.TranslatePoint(default, host)!.Value.Y - top, 70, 72);
                    Assert.Equal(chart.Bounds.Width, bar.Bounds.Width);
                    Assert.True(chart.Bounds.Height > 300);
                }
            }
            await Check(1);
            var menu = WorkspaceTestUi.Toolbar(host);
            Assert.False(menu.FindControl<ComboBox>("Timeframe")!.IsEnabled);
            Assert.Equal("M5", menu.FindControl<Button>("Interval")!.Content);
            Assert.True(menu.FindControl<Button>("Feedback")!.IsVisible);
            Assert.False(menu.FindControl<Button>("SelectRange")!.IsVisible);
            Assert.DoesNotContain(host.GetVisualDescendants().OfType<DockControl>().Single().DataTemplates,
                t => t.Match(null));
            InvokeItem(tabs, "NewChart");
            await Check(2);
            var divider = Assert.Single(await Panes<ProportionalStackPanelSplitter>(host, 1));
            var point = divider.TranslatePoint(new(divider.Bounds.Width / 2, divider.Bounds.Height / 2), host)!.Value;
            var before = owner.InitialChart.LatestChart.Bounds.Width;
            host.MouseDown(point, MouseButton.Left);
            host.MouseMove(point + new Point(50, 0));
            host.MouseUp(point + new Point(50, 0), MouseButton.Left);
            await Check(2);
            Assert.True(owner.InitialChart.LatestChart.Bounds.Width > before);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task LegacySingletonUsesTheContentStripAndGroupedChartsKeepTheirSelector()
    {
        var host = new MainWindow(picker: new TextPicker(Csv));
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            await owner.InitialChart.Session.OpenAsync();
            var tab = owner.SelectedTab!;
            var header = host.GetVisualDescendants().OfType<ContentTabHeader>().Single();
            Assert.Contains("ESZ5", ((ContentTabItem)header.DataContext!).Title);
            var plus = host.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AddContentTab");
            Assert.InRange(plus.TranslatePoint(default, host)!.Value.X - header.TranslatePoint(new Point(header.Bounds.Width, 0), host)!.Value.X, 0, 6);
            var state = owner.Capture();
            state.Windows[0].Tabs[0] = state.Windows[0].Tabs[0] with { Name = "Workspace 1", AutomaticTitle = null };
            await owner.RestoreAsync(state);
            await WorkspaceTestUi.Ready(host);
            Assert.Equal(tab.Id, owner.SelectedTab!.Id);
            Assert.Equal("Chart 1", ((ContentTabItem)header.DataContext!).Title);
            Assert.DoesNotContain(host.GetVisualDescendants().OfType<DocumentTabStrip>(), s => s.IsEffectivelyVisible);
            owner.Rename(owner.SelectedTab, "Workspace 1");
            var another = owner.AddChart();
            var grouped = owner.Capture();
            var group = grouped.Windows[0].Tabs[0];
            grouped.Windows[0].Tabs[0] = group with { Layout = group.Layout with { FocusedView = null } };
            await owner.RestoreAsync(grouped);
            await WorkspaceTestUi.Ready(host);
            Assert.Equal("Workspace 1", owner.SelectedTab!.Title);
            var strip = Assert.Single(await Panes<DocumentTabStrip>(host, 1));
            Assert.Equal(2, strip.ItemCount);
            Assert.Equal(another.Id, owner.ActiveChart!.Id);
            Assert.Equal(another.Id, owner.SelectedTab.ActiveChartId);
            owner.CloseChart(owner.SelectedTab, another.Id);
            host.UpdateLayout();
            Assert.False(strip.IsEffectivelyVisible);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task NewTabChoosersAreEqualIndependentAndSurviveTransfersAndRestore()
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var first = owner.SelectedTab!;
            var tabs = host.GetVisualDescendants().OfType<ContentTabBar>().Single();
            InvokeItem(tabs, "NewTab");
            var added = owner.SelectedTab!;
            Assert.NotSame(first, added);
            Assert.Null(owner.ActiveChart);
            var panes = await Panes<WidgetChooser>(host, 2);
            var left = panes[0].TranslatePoint(default, host)!.Value.X;
            var right = panes[1].TranslatePoint(default, host)!.Value.X;
            Assert.InRange(right - left, host.Bounds.Width / 2 - 5, host.Bounds.Width / 2 + 5);
            InvokeItem(panes[0], "ChooseChart");
            var chart = Assert.Single(added.Charts.Values);
            Assert.Equal("Tab 2", added.Title);
            Assert.Same(chart, owner.ActiveChart);
            Assert.True((await Panes<WidgetChooser>(host, 1)).Single().TranslatePoint(default, host)!.Value.X >= host.Bounds.Width / 2 - 5);
            Assert.True((await Panes<BarChart>(host, 1)).Single().TranslatePoint(default, host)!.Value.X < 10);
            owner.SelectTab(host.Model, first);
            await WorkspaceTestUi.Ready(host);
            Assert.Same(owner.InitialChart, owner.ActiveChart);
            Assert.Single(first.Charts);
            var detached = owner.DetachTab(added);
            await Panes<WidgetChooser>(detached.Host!, 1);
            owner.MoveTab(added, host.Model, 0);
            await Panes<WidgetChooser>(host, 1);
            await owner.RestoreAsync(owner.Capture());
            var empty = (await Panes<WidgetChooser>(host, 1)).Single();
            InvokeItem(empty, "ChooseChart");
            await Panes<BarChart>(host, 2);
            Assert.Equal(2, owner.SelectedTab!.Charts.Count);
            Assert.NotEqual(chart.Id, owner.ActiveChart!.Id);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task NewWidgetTargetsTheRightChartAndFocusRoutesFitIndependently()
    {
        var host = new MainWindow(picker: new TextPicker(Csv));
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var first = owner.InitialChart;
            await first.Session.OpenAsync();
            var range = new ChartTimeRange(first.Dataset!.Bars[0].StartUtc.Ticks, first.Dataset.Bars[0].EndUtc.Ticks);
            first.SetVisibleTimeRange(range);
            var tabs = host.GetVisualDescendants().OfType<ContentTabBar>().Single();
            InvokeItem(tabs, "NewWidget");
            Assert.Single(owner.Charts);
            InvokeItem(tabs, "NewChart");
            var charts = await Panes<BarChart>(host, 2);
            Assert.Single(owner.Tabs);
            Assert.Same(first.LatestChart, charts[0]);
            Assert.Equal(range, charts[0].VisibleTimeRange);
            var second = (ChartDocument)owner.ActiveChart!;
            Assert.Same(second.LatestChart, charts[1]);
            Assert.Null(second.Dataset);
            host.Width = 930;
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.ContextIdle);
            host.UpdateLayout();
            Assert.InRange(charts[1].TranslatePoint(default, host)!.Value.X, 460, 474);
            Assert.True(charts[1].Focus());
            host.KeyPress(Key.D0, RawInputModifiers.Control, PhysicalKey.Digit0, null);
            Assert.Equal(range, first.VisibleTimeRange);
            Assert.True(charts[0].Focus());
            Assert.Same(first, owner.ActiveChart);
            host.KeyPress(Key.D0, RawInputModifiers.Control, PhysicalKey.Digit0, null);
            Assert.Equal(first.Extent, first.VisibleTimeRange);
            Assert.Equal(2, WorkspaceDockFactory.Walk(owner.SelectedTab!.Root).OfType<IDocumentDock>().Count());
        }
        finally { owner.Close(); }
    }
}
