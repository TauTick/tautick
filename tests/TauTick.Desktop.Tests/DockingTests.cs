using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using TauTick.Charting;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.SyntheticData;
using TauTick.UI;

namespace TauTick.Desktop.Tests;

public sealed partial class WorkspaceTests
{
    private static Point Center(MainWindow source, Control control) =>
        source.PointToClient(control.PointToScreen(new(control.Bounds.Width / 2, control.Bounds.Height / 2)));

    private static Button TabButton(MainWindow host, ContentTab tab) => host.GetVisualDescendants().OfType<Button>()
        .Single(b => AutomationProperties.GetAutomationId(b) == tab.Id.ToString());

    private static DockOverlay Overlay(MainWindow host) => host.GetVisualDescendants().OfType<DockOverlay>().Single();

    private static void Hold(MainWindow host, Point start, Point end)
    {
        host.MouseMove(start);
        host.MouseDown(start, MouseButton.Left);
        host.MouseMove(end, RawInputModifiers.LeftMouseButton);
        host.UpdateLayout();
    }

    private static Rect ScreenAreaOf(Control control, MainWindow host) =>
        new(control.TranslatePoint(default, host)!.Value, control.Bounds.Size);

    [AvaloniaTheory]
    [InlineData(true, "Field")]
    [InlineData(false, "Header")]
    [InlineData(true, "Header")]
    [InlineData(false, "Edge")]
    [InlineData(true, "Edge")]
    [InlineData(true, "Modeless")]
    [InlineData(false, "CoveredChoice")]
    [InlineData(false, "Outside")]
    [InlineData(true, "Outside")]
    public async Task DockOwnedWindowBlocksCoveredAndModalDrops(bool grip, string destination)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            var (receiver, a, b) = await SelectorTabs(host, true);
            var dialog = new WorkspaceDialog(true, "Layout", []) { WindowStartupLocation = WindowStartupLocation.Manual };
            if (destination is "Modeless" or "Outside" or "CoveredChoice") dialog.Show(receiver);
            else _ = dialog.ShowDialog(receiver);
            dialog.Position = new(destination == "Outside" ? 2000 : 920, 160);
            dialog.UpdateLayout();
            host.Activate();
            var before = JsonSerializer.Serialize(owner.Capture());
            var start = grip ? WorkspaceTestUi.Toolbar(owner.InitialChart.LatestChart.FindAncestorOfType<ChartView>()!)
                .FindControl<Button>("ChartGrip")! : TabButton(host, a);
            var button = TabButton(receiver, b);
            var point = destination switch
            {
                "Header" or "CoveredChoice" => Center(host, button),
                "Edge" => host.PointToClient(receiver.PointToScreen(new(6, 250))),
                _ => Center(host, dialog.FindControl<TextBox>("WorkspaceName")!)
            };
            Hold(host, Center(host, start), point);
            Assert.False(button.FindAncestorOfType<ContentTabHeader>()!.FindControl<Border>("DropHighlight")!.IsVisible);
            Assert.False(Overlay(receiver).FindControl<Border>("Preview")!.IsVisible);
            host.MouseUp(point, MouseButton.Left);
            Assert.False(Overlay(receiver).Choosing);
            Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
            Assert.True(dialog.IsVisible);
            dialog.Close();
            host.Activate();
            CheckIndicators(host, owner.ActiveChart!.Id);

            // Dismissing the dialog makes the same destination usable again.
            point = Center(host, button);
            Hold(host, Center(host, TabButton(host, a)), point);
            host.MouseUp(point, MouseButton.Left);
            Assert.True(Overlay(receiver).Choosing);
            WorkspaceTestUi.Press(receiver, Key.Escape, PhysicalKey.Escape);
            Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DockOwnedModelessWindowLeavesExposedEdgeUsable(bool coverBeforeRelease)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            var (receiver, a, b) = await SelectorTabs(host, true);
            var panel = new Window { Width = 300, Height = 300 };
            panel.Show(receiver);
            panel.Position = new(1000, 160);
            host.Activate();
            var before = JsonSerializer.Serialize(owner.Capture());
            Hold(host, Center(host, TabButton(host, a)), Center(host, TabButton(receiver, b)));
            var edge = host.PointToClient(receiver.PointToScreen(new(6, 250)));
            host.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            var preview = Overlay(receiver).FindControl<Border>("Preview")!;
            Assert.True(preview.IsVisible);
            if (coverBeforeRelease) panel.Position = new(750, 160);
            host.MouseUp(edge, MouseButton.Left);
            Assert.False(preview.IsVisible);
            if (coverBeforeRelease) Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
            else
            {
                Assert.Same(b, owner.SelectedTab);
                Assert.Equal(3, b.Charts.Count);
                Assert.DoesNotContain(a, owner.Tabs);
            }
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DockOwnedIndicatorsEscapeCancelsCapturedMove(bool grip)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            var (_, a, b) = await SelectorTabs(host, false);
            var focus = owner.ActiveChart!.Id;
            WorkspaceTestUi.Press(host, Key.I, PhysicalKey.I, RawInputModifiers.Control);
            var manager = Assert.Single(host.OwnedWindows);
            manager.Position = new(800, 0);
            manager.UpdateLayout();
            host.Activate();
            var before = JsonSerializer.Serialize(owner.Capture());
            var start = grip ? WorkspaceTestUi.Toolbar(owner.InitialChart.LatestChart.FindAncestorOfType<ChartView>()!)
                .FindControl<Button>("ChartGrip")! : TabButton(host, a);
            Hold(host, Center(host, start), Center(host, TabButton(host, b)));
            await Panes<BarChart>(host, 1);
            var edge = new Point(host.Bounds.Width - 6, 250);
            host.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            var preview = Overlay(host).FindControl<Border>("Preview")!;
            Assert.True(preview.IsVisible);
            manager.Activate();
            Assert.True(manager.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "IndicatorSearch").Focus());
            WorkspaceTestUi.Press(manager, Key.Escape, PhysicalKey.Escape);
            Assert.False(preview.IsVisible);
            host.MouseUp(edge, MouseButton.Left);
            await Panes<BarChart>(host, 2);
            Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
            manager.Close();
            host.Activate();
            CheckIndicators(host, focus);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, "Selector")]
    [InlineData(false, "Insert")]
    [InlineData(true, "Insert")]
    [InlineData(true, "Continue")]
    [InlineData(false, "Escape")]
    [InlineData(true, "CaptureLost")]
    public async Task DockStationaryPointerTracksScrollingHeaders(bool grip, string action)
    {
        var host = new MainWindow { Width = 625 };
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            owner.Rename(a, "A");
            owner.AddWidget(a);
            for (var c = 'B'; c <= 'J'; c++)
            {
                owner.AddChart(owner.AddTab(host.Model, c.ToString()));
                // Materialize the indicator defaults before comparing the saved workspace.
                if (c is 'B' or 'E') await Panes<BarChart>(host, 1);
            }
            owner.SelectTab(host.Model, a);
            await Panes<BarChart>(host, 2);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.ContextIdle);
            var strip = host.GetVisualDescendants().OfType<ContentTabBar>().Single();
            var scroll = strip.FindControl<ScrollViewer>("TabScroll")!;
            var marker = strip.FindControl<Border>("InsertionMarker")!;
            var e = host.Model.Tabs[4];
            var header = TabButton(host, e).FindAncestorOfType<ContentTabHeader>()!;
            var highlight = header.FindControl<Border>("DropHighlight")!;
            var snapshot = JsonSerializer.Serialize(owner.Capture());
            var chart = owner.InitialChart;
            var start = grip ? WorkspaceTestUi.Toolbar(chart.LatestChart.FindAncestorOfType<ChartView>()!)
                .FindControl<Button>("ChartGrip")! : TabButton(host, a);
            var endsOverHeader = action is "Selector" or "Continue" or "Escape";
            var point = Center(host, TabButton(host, host.Model.Tabs[1])) + new Vector(endsOverHeader ? 37 : 0, 0);
            IPointer? pointer = null;
            host.AddHandler(InputElement.PointerMovedEvent, (_, args) => pointer = args.Pointer, handledEventsToo: true);
            Hold(host, Center(host, start), point);
            Assert.Equal(endsOverHeader, marker.IsVisible);
            scroll.Offset = new(213, 0);
            host.UpdateLayout();
            host.UpdateLayout();
            Assert.Equal(endsOverHeader, highlight.IsVisible);
            Assert.Equal(!endsOverHeader, marker.IsVisible);
            if (endsOverHeader)
                Assert.Same(e.Charts.Values.Single(), Assert.Single(await Panes<ChartView>(host, 1)).Document);
            else
                Assert.InRange(Math.Abs(ScreenAreaOf(header, host).X - ScreenAreaOf(marker, host).X), 0, 1);
            Assert.Equal(snapshot, JsonSerializer.Serialize(owner.Capture()));
            if (action == "Continue")
            {
                point = new(6, 250);
                host.MouseMove(point, RawInputModifiers.LeftMouseButton);
                Assert.True(Overlay(host).FindControl<Border>("Preview")!.IsVisible);
            }
            if (action == "Escape") WorkspaceTestUi.Press(host, Key.Escape, PhysicalKey.Escape);
            if (action == "CaptureLost") pointer!.Capture(null);
            host.MouseUp(point, MouseButton.Left);
            Assert.Equal(action == "Selector", Overlay(host).Choosing);
            if (action == "Selector") WorkspaceTestUi.Press(host, Key.Escape, PhysicalKey.Escape);
            if (action == "Insert")
            {
                var inserted = host.Model.Tabs[host.Model.Tabs.IndexOf(e) - 1];
                Assert.Same(chart, inserted.Charts[chart.Id]);
                Assert.Equal(grip, inserted != a);
            }
            else if (action == "Continue") Assert.Same(chart, e.Charts[chart.Id]);
            else Assert.Equal(snapshot, JsonSerializer.Serialize(owner.Capture()));
            scroll.Offset = default;
            host.UpdateLayout();
            Assert.False(marker.IsVisible || highlight.IsVisible);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DockStationaryPointerTracksReceiverLayout(bool grip, bool across)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            var (receiver, a, b) = await SelectorTabs(host, across);
            owner.AddWidget(b);
            owner.SelectTab(host.Model, a);
            await Panes<BarChart>(host, 2);
            var status = receiver.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "WorkspaceStatus");
            status.Text = "Workspace saved.";
            status.IsVisible = true;
            receiver.UpdateLayout();
            var chart = owner.InitialChart;
            var start = grip ? WorkspaceTestUi.Toolbar(chart.LatestChart.FindAncestorOfType<ChartView>()!)
                .FindControl<Button>("ChartGrip")! : TabButton(host, a);
            Hold(host, Center(host, start), Center(host, TabButton(receiver, b)));
            var panes = await Panes<DocumentDockControl>(receiver, 2);
            var bounds = ScreenAreaOf(panes[0], receiver);
            var point = host.PointToClient(receiver.PointToScreen(new(bounds.Center.X, bounds.Y + 6)));
            host.MouseMove(point, RawInputModifiers.LeftMouseButton);
            receiver.UpdateLayout();
            var preview = Overlay(receiver).FindControl<Border>("Preview")!;
            Assert.Equal(receiver.ClientSize.Width, preview.Bounds.Width);
            status.IsVisible = false;
            receiver.UpdateLayout();
            receiver.UpdateLayout();
            var expected = ScreenAreaOf(preview, receiver);
            Assert.True(preview.IsVisible);
            Assert.InRange(Math.Abs(bounds.Width - expected.Width), 0, 1);
            Assert.True(expected.Y < bounds.Y);
            var moved = grip ? new[] { chart.Id } : a.Charts.Keys.ToArray();
            host.MouseUp(point, MouseButton.Left);
            panes = await Panes<DocumentDockControl>(receiver, 2 + moved.Length);
            var actual = moved.Select(id => ScreenAreaOf(panes.Single(p => p.DataContext == b.Views[id].Owner), receiver))
                .Aggregate((left, right) => left.Union(right));
            Assert.InRange(Math.Abs(expected.X - actual.X) + Math.Abs(expected.Y - actual.Y), 0, 2);
            Assert.InRange(Math.Abs(expected.Width - actual.Width) + Math.Abs(expected.Height - actual.Height), 0, 2);
            Assert.False(preview.IsVisible);
            WorkspaceStore.Validate(owner.Capture());
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task DockReleaseCannotCommitADifferentTargetWithoutAPreview()
    {
        var host = new MainWindow();
        host.Show();
        try
        {
            var (_, a, b) = await SelectorTabs(host, false);
            var before = JsonSerializer.Serialize(host.Controller.Capture());
            Hold(host, Center(host, TabButton(host, a)), Center(host, TabButton(host, b)));
            await Panes<BarChart>(host, 1);
            host.MouseUp(new(5, 200), MouseButton.Left);
            Assert.Equal(before, JsonSerializer.Serialize(host.Controller.Capture()));
            Assert.False(Overlay(host).Choosing);
        }
        finally { host.Controller.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DockInactiveTabIntoSelectedLayoutRegardlessOfFirstMove(bool startOverSource)
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var b = owner.SelectedTab!;
            var a = owner.AddTab(host.Model, "A");
            owner.AddChart(a);
            owner.AddWidget(a);
            owner.SelectTab(host.Model, b);
            var pane = Assert.Single(await Panes<DocumentDockControl>(host, 1));
            var start = Center(host, TabButton(host, a));
            var top = pane.TranslatePoint(new(start.X, 5), host)!.Value;
            var threshold = start + new Point(0, 10);
            Hold(host, start, threshold);
            host.MouseUp(threshold, MouseButton.Left);
            Assert.False(Overlay(host).Choosing);
            Assert.Same(b, owner.SelectedTab);
            Assert.Equal(2, host.Model.Tabs.Count);

            Hold(host, start, startOverSource ? threshold : top);
            host.MouseMove(top, RawInputModifiers.LeftMouseButton);
            host.UpdateLayout();
            var preview = Overlay(host).FindControl<Border>("Preview")!;
            Assert.True(preview.IsVisible);
            var expected = ScreenAreaOf(preview, host);
            host.MouseUp(top, MouseButton.Left);
            Assert.Same(b, Assert.Single(owner.Tabs));
            var panes = await Panes<DocumentDockControl>(host, 3);
            var moved = panes.Where(p => p.DataContext != b.Views[owner.InitialChart.Id].Owner)
                .Select(p => ScreenAreaOf(p, host)).ToArray();
            Assert.Equal(2, moved.Length);
            Assert.Equal(expected.Y, moved[0].Y);
            Assert.InRange(Math.Abs(expected.Height - moved[0].Union(moved[1]).Height), 0, 2);
            Assert.True(moved[0].X < moved[1].X);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("Top", false)]
    [InlineData("Bottom", false)]
    [InlineData("Left", false)]
    [InlineData("Right", false)]
    [InlineData("Top", true)]
    [InlineData("Right", true)]
    public async Task DockNestedPaneAndLayoutEdgesRemainDistinct(string direction, bool groupInCenter)
    {
        var host = new MainWindow { Width = 896, Height = 490 };
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var side = Enum.Parse<DockSide>(direction);
            var vertical = side is DockSide.Top or DockSide.Bottom;
            var depth = (vertical ? 3 : 4) + (groupInCenter ? 1 : 0);
            var target = owner.SelectedTab!;
            for (var i = 0; i < depth; i++)
            {
                var tab = owner.AddTab(host.Model, $"Split {i}");
                owner.AddChart(tab);
                Assert.True(owner.Dock(tab, null, target, target.ActivePane, side));
            }
            var source = owner.AddTab(host.Model, "A");
            var chart = owner.AddChart(source);
            await Panes<BarChart>(host, 1);
            var start = groupInCenter ? WorkspaceTestUi.Toolbar(host).FindControl<Button>("ChartGrip")! : TabButton(host, source);
            Hold(host, Center(host, start), Center(host, TabButton(host, target)));
            var panes = await Panes<DocumentDockControl>(host, depth + 1);
            var pane = ScreenAreaOf(panes.Single(p => p.DataContext == target.ActivePane), host);
            if (groupInCenter)
            {
                Assert.InRange(vertical ? pane.Height : pane.Width, 25, 29);
                var previous = target.ActiveChartId!.Value;
                host.MouseMove(pane.Center, RawInputModifiers.LeftMouseButton);
                host.MouseUp(pane.Center, MouseButton.Left);
                Assert.Same(target.Views[previous].Owner, target.Views[chart.Id].Owner);
                Assert.Same(chart, owner.ActiveChart);
                Assert.Empty(source.Charts);
                WorkspaceStore.Validate(owner.Capture());
                return;
            }
            Assert.InRange(vertical ? pane.Height : pane.Width, 52, 58);
            Point At(double distance) => side switch
            {
                DockSide.Left => new(pane.Left + distance, pane.Center.Y),
                DockSide.Right => new(pane.Right - distance, pane.Center.Y),
                DockSide.Top => new(pane.Center.X, pane.Top + distance),
                _ => new(pane.Center.X, pane.Bottom - distance)
            };
            Rect Preview(double distance)
            {
                host.MouseMove(At(distance), RawInputModifiers.LeftMouseButton);
                host.UpdateLayout();
                var preview = Overlay(host).FindControl<Border>("Preview")!;
                Assert.True(preview.IsVisible);
                return ScreenAreaOf(preview, host);
            }
            var outer = Preview(16);
            Assert.True((vertical ? outer.Height : outer.Width) > 200);
            var inner = Preview(17);
            Assert.InRange(vertical ? inner.Height : inner.Width, 25, 29);
            host.MouseUp(At(17), MouseButton.Left);
            var result = await Panes<DocumentDockControl>(host, depth + 2);
            var actual = ScreenAreaOf(result.Single(p => p.DataContext == target.Views[chart.Id].Owner), host);
            Assert.InRange(Math.Abs(inner.X - actual.X) + Math.Abs(inner.Y - actual.Y), 0, 2);
            Assert.InRange(Math.Abs(inner.Width - actual.Width) + Math.Abs(inner.Height - actual.Height), 0, 2);
            Assert.Same(target, Assert.Single(owner.Tabs));
            WorkspaceStore.Validate(owner.Capture());
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true, "Escape")]
    [InlineData(false, "Escape")]
    [InlineData(true, "EscapeRepeat")]
    [InlineData(false, "EscapeRepeat")]
    [InlineData(true, "Invalid")]
    [InlineData(false, "Invalid")]
    [InlineData(true, "CaptureLost")]
    [InlineData(false, "CaptureLost")]
    public async Task DockHeaderActivationDuringCapturePreservesSelection(bool wholeTab, string ending)
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            owner.AddWidget(a);
            var focus = a.ActiveChartId!.Value;
            var b = owner.AddTab(host.Model, "B");
            owner.AddChart(b);
            await Panes<BarChart>(host, 1);
            owner.SelectTab(host.Model, a);
            await Panes<BarChart>(host, 2);
            var before = JsonSerializer.Serialize(owner.Capture());
            IPointer? pointer = null;
            host.AddHandler(InputElement.PointerMovedEvent, (_, e) => pointer = e.Pointer, handledEventsToo: true);
            var start = wholeTab ? TabButton(host, a) : WorkspaceTestUi.Toolbar(owner.InitialChart.LatestChart
                .FindAncestorOfType<ChartView>()!).FindControl<Button>("ChartGrip")!;
            Hold(host, Center(host, start), Center(host, TabButton(host, b)));
            await Panes<BarChart>(host, 1);
            var edge = new Point(host.Bounds.Width - 6, 250);
            host.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            WorkspaceTestUi.Press(host, Key.Tab, PhysicalKey.Tab);
            WorkspaceTestUi.Press(host, Key.Tab, PhysicalKey.Tab);
            Assert.True(TabButton(host, b).IsFocused);
            WorkspaceTestUi.Press(host, Key.Enter, PhysicalKey.Enter);
            Assert.Same(a, owner.SelectedTab);
            WorkspaceTestUi.Press(host, Key.Space, PhysicalKey.Space);
            Assert.Same(a, owner.SelectedTab);
            Assert.True(TabButton(host, b).IsFocused);
            host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            if (ending == "CaptureLost") pointer!.Capture(null);
            else if (ending == "Invalid") host.MouseUp(new(24, 16), MouseButton.Left);
            else WorkspaceTestUi.Press(host, Key.Escape, PhysicalKey.Escape);
            Assert.False(Overlay(host).FindControl<Border>("Preview")!.IsVisible);
            if (ending == "EscapeRepeat") host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            if (ending != "Invalid") host.MouseUp(edge, MouseButton.Left);
            Assert.Same(a, owner.SelectedTab);
            await Panes<BarChart>(host, 2);
            Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
            CheckIndicators(host, focus);
            Assert.True(TabButton(host, b).Focus());
            WorkspaceTestUi.Press(host, Key.Enter, PhysicalKey.Enter);
            Assert.Same(b, owner.SelectedTab);
            Assert.True(TabButton(host, a).Focus());
            WorkspaceTestUi.Press(host, Key.Space, PhysicalKey.Space);
            Assert.Same(a, owner.SelectedTab);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true, Key.Enter)]
    [InlineData(false, Key.Enter)]
    [InlineData(true, Key.F10)]
    [InlineData(false, Key.F10)]
    [InlineData(true, Key.Apps)]
    [InlineData(false, Key.Apps)]
    public async Task DockPopupCannotInterceptEscape(bool wholeTab, Key key)
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            var b = owner.AddTab(host.Model, "B");
            owner.AddChart(b);
            await Panes<BarChart>(host, 1);
            owner.SelectTab(host.Model, a);
            await Panes<BarChart>(host, 1);
            var before = JsonSerializer.Serialize(owner.Capture());
            var start = wholeTab ? TabButton(host, a) : WorkspaceTestUi.Toolbar(host).FindControl<Button>("ChartGrip")!;
            Hold(host, Center(host, start), Center(host, TabButton(host, b)));
            var edge = new Point(host.Bounds.Width - 6, 250);
            host.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            var button = key == Key.Enter
                ? host.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "AddContentTab")
                : TabButton(host, b);
            bool IsOpen() => key == Key.Enter ? button.Flyout!.IsOpen : button.ContextMenu!.IsOpen;
            var (physical, modifiers) = key switch
            {
                Key.Enter => (PhysicalKey.Enter, RawInputModifiers.None),
                Key.Apps => (PhysicalKey.ContextMenu, RawInputModifiers.None),
                _ => (PhysicalKey.F10, RawInputModifiers.Shift)
            };
            for (var i = 0; i < (key == Key.Enter ? 3 : 2); i++) WorkspaceTestUi.Press(host, Key.Tab, PhysicalKey.Tab);
            Assert.True(button.IsFocused);
            WorkspaceTestUi.Press(host, key, physical, modifiers);
            Assert.False(IsOpen());
            var preview = Overlay(host).FindControl<Border>("Preview")!;
            Assert.True(preview.IsVisible);
            host.KeyPress(key, modifiers, physical, null);
            WorkspaceTestUi.Press(host, Key.Escape, PhysicalKey.Escape);
            Assert.False(preview.IsVisible);
            host.KeyRelease(key, modifiers, physical, null);
            Assert.False(IsOpen());
            host.MouseUp(edge, MouseButton.Left);
            Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
            CheckIndicators(host, owner.InitialChart.Id);
            Assert.True(button.Focus());
            WorkspaceTestUi.Press(host, key, physical, modifiers);
            Assert.True(IsOpen());
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task DockRestoredOverlapTargetsLastShownWindowBeforeDestinationActivation()
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        var seed = new WorkspaceController();
        try
        {
            await WorkspaceTestUi.Ready(host);
            var source = seed.ActiveWindow;
            source.Geometry = new(0, 0, 640, 600, false);
            var bounds = new WindowGeometry(710, 0, 640, 600, false);
            seed.AddTab(seed.NewWindow(bounds), "Covered");
            seed.AddChart(seed.AddTab(seed.NewWindow(bounds), "Visible"));
            seed.SelectTab(source, source.SelectedTab!);
            await owner.RestoreAsync(seed.Capture());
            var covered = owner.Windows[1].Host!;
            var visible = owner.Windows[2].Host!;
            await Panes<WidgetChooser>(covered, 1);
            var chart = Assert.Single(await Panes<BarChart>(visible, 1));
            Assert.Equal(covered.Position, visible.Position);
            Assert.Same(host.Model, owner.ActiveWindow);
            var point = Center(host, chart);
            var grip = WorkspaceTestUi.Toolbar(host).FindControl<Button>("ChartGrip")!;
            Hold(host, Center(host, grip), point);
            Assert.True(Overlay(visible).FindControl<Border>("Preview")!.IsVisible);
            Assert.False(Overlay(covered).FindControl<Border>("Preview")!.IsVisible);
            host.MouseUp(point, MouseButton.Left);
            Assert.Empty(host.Model.SelectedTab!.Charts);
            Assert.Empty(covered.Model.SelectedTab!.Charts);
            Assert.Equal(2, visible.Model.SelectedTab!.Charts.Count);
            Assert.Equal(seed.InitialChart.Id, owner.ActiveChart?.Id);
            Assert.Same(visible.Model, owner.ActiveWindow);
            WorkspaceStore.Validate(owner.Capture());
        }
        finally { owner.Close(); seed.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, "MenuEscape")]
    [InlineData(true, "MenuEscape")]
    [InlineData(false, "GripEscape")]
    [InlineData(true, "GripEscape")]
    [InlineData(false, "CaptureLost")]
    [InlineData(true, "CaptureLost")]
    [InlineData(false, "Invalid")]
    [InlineData(true, "Invalid")]
    public async Task DockPreviewCannotStealSelectionAndEscapeFollowsCapture(bool across, string mode)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            owner.AddWidget(a);
            var focus = a.ActiveChartId!.Value;
            var b = owner.AddTab(host.Model, "B");
            var destination = owner.AddChart(b);
            var receiver = across ? owner.DetachTab(b).Host! : host;
            await Panes<BarChart>(receiver, 1);
            if (across)
            {
                owner.AddTab(receiver.Model, "Other");
                await Panes<WidgetChooser>(receiver, 1);
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.ContextIdle);
                receiver.Position = new(800, 0);
            }
            host.Activate();
            owner.SelectTab(host.Model, a);
            await Panes<BarChart>(host, 2);
            var before = JsonSerializer.Serialize(owner.Capture());
            IPointer? pointer = null;
            host.AddHandler(InputElement.PointerMovedEvent, (_, e) => pointer = e.Pointer, handledEventsToo: true);
            var start = mode == "MenuEscape" ? TabButton(host, a) : WorkspaceTestUi.Toolbar(owner.InitialChart.LatestChart
                .FindAncestorOfType<ChartView>()!).FindControl<Button>("ChartGrip")!;
            Hold(host, Center(host, start), Center(host, TabButton(receiver, b)));
            await Panes<BarChart>(receiver, 1);
            var edge = host.PointToClient(receiver.PointToScreen(new(receiver.Bounds.Width - 6, 250)));
            host.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            receiver.UpdateLayout();
            var preview = Overlay(receiver).FindControl<Border>("Preview")!;
            Assert.True(preview.IsVisible);
            if (mode == "MenuEscape")
            {
                WorkspaceTestUi.Press(host, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
                Assert.False(host.GetVisualDescendants().OfType<ContentTabBar>().Single().IsKeyboardFocusWithin);
            }
            else
            {
                for (var i = 0; i < 8; i++) WorkspaceTestUi.Press(host, Key.Tab, PhysicalKey.Tab);
                destination.LatestChart.Focus(NavigationMethod.Tab);
                Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
            }
            if (mode == "Invalid") edge = host.PointToClient(receiver.PointToScreen(new(24, 16)));
            else if (mode == "CaptureLost") pointer!.Capture(null);
            else WorkspaceTestUi.Press(host, Key.Escape, PhysicalKey.Escape);
            if (mode != "Invalid") Assert.False(preview.IsVisible);
            host.MouseUp(edge, MouseButton.Left);
            await Panes<BarChart>(host, 2);
            if (across) await Panes<WidgetChooser>(receiver, 1);
            Assert.False(preview.IsVisible);
            Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
            CheckIndicators(host, focus);
        }
        finally { owner.Close(); }
    }

    private static async Task<(MainWindow Receiver, ContentTab A, ContentTab B)> SelectorTabs(MainWindow host, bool across)
    {
        await WorkspaceTestUi.Ready(host);
        var owner = host.Controller;
        var a = owner.SelectedTab!;
        owner.AddWidget(a);
        var b = owner.AddTab(host.Model, "B");
        owner.AddChart(b);
        await Panes<BarChart>(host, 1);
        var receiver = across ? owner.DetachTab(b).Host! : host;
        if (across)
        {
            owner.AddChart(owner.AddTab(receiver.Model, "C"));
            await Panes<BarChart>(receiver, 1);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.ContextIdle);
            receiver.Position = new(800, 0);
        }
        host.Activate();
        owner.SelectTab(host.Model, a);
        await Panes<BarChart>(host, 2);
        receiver.UpdateLayout();
        return (receiver, a, b);
    }

    [AvaloniaTheory]
    [InlineData("Click")]
    [InlineData("Escape")]
    [InlineData("CaptureLost")]
    [InlineData("Invalid")]
    public async Task DockTabPressEndsWithoutLeavingSuppressedKeys(string ending)
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            var (_, a, b) = await SelectorTabs(host, false);
            var before = JsonSerializer.Serialize(owner.Capture());
            IPointer? pointer = null;
            host.AddHandler(InputElement.PointerMovedEvent, (_, e) => pointer = e.Pointer, handledEventsToo: true);
            var start = Center(host, TabButton(host, b));
            var end = start + new Point(0, 3);
            Hold(host, start, end);
            if (ending != "Click")
            {
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
                if (ending == "Escape") WorkspaceTestUi.Press(host, Key.Escape, PhysicalKey.Escape);
                else if (ending == "CaptureLost") pointer!.Capture(null);
                else
                {
                    end = new(24, 16);
                    host.MouseMove(end, RawInputModifiers.LeftMouseButton);
                }
            }
            host.MouseUp(end, MouseButton.Left);
            if (ending != "Click")
            {
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
                Assert.True(TabButton(host, b).Focus());
                WorkspaceTestUi.Press(host, Key.Enter, PhysicalKey.Enter);
            }
            Assert.Same(b, owner.SelectedTab);
            Assert.True(TabButton(host, a).Focus());
            WorkspaceTestUi.Press(host, Key.Space, PhysicalKey.Space);
            Assert.Same(a, owner.SelectedTab);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(Key.Enter)]
    [InlineData(Key.Space)]
    public async Task DockTabPressReleasedInReceiverDoesNotSuppressNextSourceCommand(Key key)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            var (receiver, a, b) = await SelectorTabs(host, true);
            var next = owner.AddTab(host.Model, "Next");
            owner.SelectTab(host.Model, a);
            await Panes<BarChart>(host, 2);
            var physical = key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Space;
            Hold(host, Center(host, TabButton(host, a)), Center(host, TabButton(receiver, b)));
            receiver.Activate();
            Assert.True(TabButton(receiver, b).Focus());
            receiver.KeyPress(key, RawInputModifiers.None, physical, null);
            var edge = host.PointToClient(receiver.PointToScreen(new(5, 200)));
            host.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            host.MouseUp(edge, MouseButton.Left);
            receiver.KeyRelease(key, RawInputModifiers.None, physical, null);
            Assert.Equal(3, b.Charts.Count);
            host.Activate();
            var other = owner.AddTab(host.Model, "Other");
            Assert.Same(other, host.Model.SelectedTab);
            Assert.True(TabButton(host, next).Focus());
            WorkspaceTestUi.Press(host, key, physical);
            Assert.Same(next, host.Model.SelectedTab);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, Key.Enter, true)]
    [InlineData(false, Key.Space, true)]
    [InlineData(true, Key.Enter, true)]
    [InlineData(true, Key.Space, true)]
    [InlineData(false, Key.Enter, false)]
    [InlineData(false, Key.Space, false)]
    [InlineData(true, Key.Enter, false)]
    [InlineData(true, Key.Space, false)]
    public async Task DockConfirmationTracksBothEndsOfFlyoutInput(bool across, Key key, bool held)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            var (receiver, a, b) = await SelectorTabs(host, across);
            var physical = key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Space;
            // Let the detached window finish restoring chart focus before
            // sending the first key through the menu.
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.ContextIdle);
            var strip = host.GetVisualDescendants().OfType<ContentTabBar>().Single();
            var add = strip.FindControl<Button>("AddContentTab")!;
            var menu = add.Flyout!;
            Assert.True(add.Focus());
            if (!held) host.KeyPress(key, RawInputModifiers.None, physical, null);
            // Enter opens the menu on press. Space normally opens it on
            // release, so show the menu while the button still has the key.
            if (held || key == Key.Space) menu.ShowAt(add);
            var item = strip.FindControl<MenuItem>("NewTab")!;
            Assert.True(item.Focus());
            Assert.True(menu.IsOpen);
            if (held) host.KeyPress(key, RawInputModifiers.None, physical, null);
            else host.KeyRelease(key, RawInputModifiers.None, physical, null);
            if (held && key == Key.Enter) Assert.Empty(host.Model.SelectedTab!.Charts);
            if (menu.IsOpen) WorkspaceTestUi.Press(host, Key.Escape, PhysicalKey.Escape);
            Assert.False(menu.IsOpen);
            CheckFreshChoice(host, receiver, a, b, key, physical, held);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, Key.Enter, true)]
    [InlineData(false, Key.Space, true)]
    [InlineData(true, Key.Enter, true)]
    [InlineData(true, Key.Space, true)]
    [InlineData(false, Key.Enter, false)]
    [InlineData(false, Key.Space, false)]
    [InlineData(true, Key.Enter, false)]
    [InlineData(true, Key.Space, false)]
    public async Task DockConfirmationTracksBothEndsOfDialogInput(bool across, Key key, bool held)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            var (receiver, a, b) = await SelectorTabs(host, across);
            var physical = key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Space;
            var dialog = new WorkspaceDialog(true, "Layout", []);
            var result = dialog.ShowDialog<WorkspaceChoice?>(host);
            dialog.UpdateLayout();
            Assert.True(dialog.FindControl<TextBox>("WorkspaceName")!.Focus());
            dialog.KeyPress(key, RawInputModifiers.None, physical, null);
            if (key == Key.Space)
            {
                if (!held) dialog.KeyRelease(key, RawInputModifiers.None, physical, null);
                var cancel = dialog.FindControl<Button>("CancelWorkspace")!;
                var point = cancel.TranslatePoint(new(5, 5), dialog)!.Value;
                dialog.MouseMove(point);
                dialog.MouseDown(point, MouseButton.Left);
                dialog.MouseUp(point, MouseButton.Left);
            }
            Assert.False(dialog.IsVisible);
            Assert.Equal(key == Key.Enter ? "Layout" : null, (await result)?.Name);
            host.Activate();
            if (!held && key == Key.Enter) host.KeyRelease(key, RawInputModifiers.None, physical, null);
            CheckFreshChoice(host, receiver, a, b, key, physical, held);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DockConfirmationFollowsNestedWindowOwners(bool held)
    {
        var host = new MainWindow();
        host.Show();
        try
        {
            var (_, a, b) = await SelectorTabs(host, false);
            Assert.True(TabButton(host, a).Focus());
            if (!held) host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            var parent = new Window();
            parent.Show(host);
            var field = new TextBox();
            var child = new Window { Content = field };
            child.Show(parent);
            Assert.True(field.Focus());
            if (held) child.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            else child.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            child.Close();
            parent.Close();
            host.Activate();
            CheckFreshChoice(host, host, a, b, Key.Space, PhysicalKey.Space, held);
        }
        finally { host.Controller.Close(); }
    }

    [AvaloniaFact]
    public async Task DockConfirmationSurvivesDialogClosedByAncestorDuringKeyDown()
    {
        var host = new MainWindow();
        host.Show();
        try
        {
            var (_, a, b) = await SelectorTabs(host, false);
            var dialog = new WorkspaceDialog(true, "Layout", ["Existing"]);
            var result = dialog.ShowDialog<WorkspaceChoice?>(host);
            dialog.UpdateLayout();
            var list = dialog.FindControl<ListBox>("SavedWorkspaces")!;
            list.SelectedIndex = 0;
            Assert.True(list.ContainerFromIndex(0)!.Focus());
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.False(dialog.IsVisible);
            Assert.Equal("Existing", (await result)?.Name);
            host.Activate();
            CheckFreshChoice(host, host, a, b, Key.Enter, PhysicalKey.Enter, held: true);
        }
        finally { host.Controller.Close(); }
    }

    private static void CheckFreshChoice(MainWindow host, MainWindow receiver, ContentTab a, ContentTab b,
        Key key, PhysicalKey physical, bool held)
    {
        var owner = host.Controller;
        host.UpdateLayout();
        var before = JsonSerializer.Serialize(owner.Capture());
        var end = Center(host, TabButton(receiver, b));
        Hold(host, Center(host, TabButton(host, a)), end);
        host.MouseUp(end, MouseButton.Left);
        receiver.UpdateLayout();
        var overlay = Overlay(receiver);
        Assert.True(overlay.Choosing);
        Assert.True(overlay.FindControl<Button>("TileTop")!.IsFocused);
        if (held)
        {
            receiver.KeyPress(key, RawInputModifiers.None, physical, null);
            receiver.KeyRelease(key, RawInputModifiers.None, physical, null);
        }
        Assert.True(overlay.Choosing);
        Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
        WorkspaceTestUi.Press(receiver, Key.Tab, PhysicalKey.Tab);
        Assert.True(overlay.FindControl<Button>("TileLeft")!.IsFocused);
        WorkspaceTestUi.Press(receiver, key, physical);
        Assert.False(overlay.Choosing);
        Assert.DoesNotContain(a, owner.Tabs);
        Assert.Equal(3, b.Charts.Count);
    }

    [AvaloniaTheory]
    [InlineData(Key.Enter, false)]
    [InlineData(Key.Space, false)]
    [InlineData(Key.Enter, true)]
    [InlineData(Key.Space, true)]
    public async Task DockConfirmationReleasedBeforeDropAllowsFirstFreshChoice(Key key, bool duringDrag)
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            var (_, a, b) = await SelectorTabs(host, false);
            var physical = key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Space;
            if (!duringDrag) owner.SelectTab(host.Model, b);
            Assert.True(TabButton(host, a).Focus());
            host.KeyPress(key, RawInputModifiers.None, physical, null);
            if (!duringDrag)
            {
                host.KeyRelease(key, RawInputModifiers.None, physical, null);
                Assert.Same(a, owner.SelectedTab);
                await Panes<BarChart>(host, 2);
            }
            var end = Center(host, TabButton(host, b));
            Hold(host, Center(host, TabButton(host, a)), end);
            if (duringDrag) host.KeyRelease(key, RawInputModifiers.None, physical, null);
            host.MouseUp(end, MouseButton.Left);
            host.UpdateLayout();
            Assert.True(Overlay(host).Choosing);
            WorkspaceTestUi.Press(host, key, physical);
            Assert.Same(b, Assert.Single(owner.Tabs));
            Assert.Equal(3, b.Charts.Count);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, Key.Enter, "Dragging")]
    [InlineData(false, Key.Space, "Dragging")]
    [InlineData(true, Key.Enter, "Dragging")]
    [InlineData(true, Key.Space, "Dragging")]
    [InlineData(false, Key.Enter, "BeforeThreshold")]
    [InlineData(false, Key.Space, "BeforeThreshold")]
    [InlineData(true, Key.Enter, "BeforeThreshold")]
    [InlineData(true, Key.Space, "BeforeThreshold")]
    [InlineData(false, Key.Enter, "BeforePress")]
    [InlineData(false, Key.Space, "BeforePress")]
    [InlineData(true, Key.Enter, "BeforePress")]
    [InlineData(true, Key.Space, "BeforePress")]
    [InlineData(true, Key.Enter, "BeforeActivation")]
    [InlineData(true, Key.Space, "BeforeActivation")]
    [InlineData(true, Key.Enter, "ReceiverActive")]
    [InlineData(true, Key.Space, "ReceiverActive")]
    public async Task DockSelectorRequiresFreshPressAfterDrag(bool across, Key key, string timing)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            var (receiver, a, b) = await SelectorTabs(host, across);
            var focus = a.ActiveChartId!.Value;
            var before = JsonSerializer.Serialize(owner.Capture());
            var physical = key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Space;
            var overlay = Overlay(receiver);
            foreach (var cancel in new[] { true, false })
            {
                var start = Center(host, TabButton(host, a));
                var end = Center(host, TabButton(receiver, b));
                if (timing == "BeforeActivation")
                {
                    receiver.Activate();
                    Assert.True(TabButton(receiver, receiver.Model.SelectedTab!).Focus());
                    receiver.KeyPress(key, RawInputModifiers.None, physical, null);
                    host.Activate();
                }
                else if (timing == "BeforePress")
                {
                    Assert.True(TabButton(host, a).Focus());
                    host.KeyPress(key, RawInputModifiers.None, physical, null);
                }
                Hold(host, start, timing == "BeforeThreshold" ? start + new Point(0, 3) : end);
                if (timing == "ReceiverActive")
                {
                    receiver.Activate();
                    Assert.True(TabButton(receiver, b).Focus());
                }
                var keyboard = timing == "ReceiverActive" ? receiver : host;
                if (timing is not ("BeforePress" or "BeforeActivation"))
                    keyboard.KeyPress(key, RawInputModifiers.None, physical, null);
                if (timing == "BeforeThreshold") host.MouseMove(end, RawInputModifiers.LeftMouseButton);
                host.MouseUp(end, MouseButton.Left);
                receiver.UpdateLayout();
                Assert.True(overlay.Choosing);
                receiver.KeyPress(key, RawInputModifiers.None, physical, null);
                receiver.KeyRelease(key, RawInputModifiers.None, physical, null);
                Assert.True(overlay.Choosing);
                Assert.True(overlay.FindControl<Button>("TileTop")!.IsFocused);
                Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
                if (cancel)
                {
                    WorkspaceTestUi.Press(receiver, Key.Escape, PhysicalKey.Escape);
                    await Panes<BarChart>(host, 2);
                    Assert.False(overlay.Choosing);
                    Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
                    CheckIndicators(host, focus);
                }
                else
                {
                    WorkspaceTestUi.Press(receiver, Key.Tab, PhysicalKey.Tab);
                    Assert.True(overlay.FindControl<Button>("TileLeft")!.IsFocused);
                    WorkspaceTestUi.Press(receiver, key, physical);
                    Assert.False(overlay.Choosing);
                    Assert.DoesNotContain(a, owner.Tabs);
                    Assert.Equal(3, b.Charts.Count);
                    CheckIndicators(receiver, focus);
                }
            }
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DockSelectorKeepsFocusAndCommandsInsideChoice(bool across)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            var (receiver, a, b) = await SelectorTabs(host, across);
            var focus = a.ActiveChartId!.Value;
            var before = JsonSerializer.Serialize(owner.Capture());
            var end = Center(host, TabButton(receiver, b));
            Hold(host, Center(host, TabButton(host, a)), end);
            host.MouseUp(end, MouseButton.Left);
            receiver.UpdateLayout();
            var overlay = Overlay(receiver);
            Assert.True(overlay.Choosing);
            var menu = receiver.GetVisualDescendants().OfType<WorkspaceMenu>().Single();
            void MenuShortcut()
            {
                receiver.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
                receiver.KeyPress(Key.M, RawInputModifiers.Alt, PhysicalKey.M, "m");
                receiver.KeyRelease(Key.M, RawInputModifiers.Alt, PhysicalKey.M, "m");
                receiver.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
                receiver.UpdateLayout();
            }
            MenuShortcut();
            Assert.False(menu.IsOpen);
            WorkspaceTestUi.Press(receiver, Key.A, PhysicalKey.A);
            WorkspaceTestUi.Press(receiver, Key.I, PhysicalKey.I, RawInputModifiers.Control);
            Assert.Empty(receiver.OwnedWindows);
            Assert.False(TabButton(receiver, b).Focus());
            WorkspaceTestUi.Press(receiver, Key.LeftAlt, PhysicalKey.AltLeft);
            for (var i = 0; i < 3; i++) WorkspaceTestUi.Press(receiver, Key.Tab, PhysicalKey.Tab);
            Assert.True(overlay.FindControl<Button>("TileRight")!.IsFocused);
            Assert.True(Canvas.GetLeft(overlay.FindControl<Border>("Preview")!) > 0);
            Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
            WorkspaceTestUi.Press(receiver, Key.Escape, PhysicalKey.Escape);
            Assert.False(overlay.Choosing);
            Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
            CheckIndicators(host, focus);
            receiver.Activate();
            Assert.True(TabButton(receiver, b).Focus());
            WorkspaceTestUi.Press(receiver, Key.Enter, PhysicalKey.Enter);
            Assert.Same(b, owner.SelectedTab);
            MenuShortcut();
            Assert.True(menu.IsOpen);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DockSelectorEnterMatchesPreviewAfterPointerLeavesChoice(bool cancel)
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            owner.AddWidget(a);
            var b = owner.AddTab(host.Model, "B");
            owner.AddChart(b);
            owner.SelectTab(host.Model, a);
            await Panes<BarChart>(host, 2);
            var over = Center(host, TabButton(host, b));
            Hold(host, Center(host, TabButton(host, a)), over);
            host.MouseUp(over, MouseButton.Left);
            await Panes<BarChart>(host, 1);
            var overlay = Overlay(host);
            var preview = overlay.FindControl<Border>("Preview")!;
            WorkspaceTestUi.Press(host, Key.Tab, PhysicalKey.Tab);
            Assert.True(overlay.FindControl<Button>("TileLeft")!.IsFocused);
            Assert.Equal(0, Canvas.GetLeft(preview));
            host.MouseMove(Center(host, overlay.FindControl<Button>("TileRight")!));
            host.MouseMove(new(70, 180));
            host.UpdateLayout();
            Assert.True(preview.IsVisible);
            Assert.True(Canvas.GetLeft(preview) > 0);
            Assert.True(overlay.FindControl<Button>("TileRight")!.IsFocused);
            if (cancel)
            {
                WorkspaceTestUi.Press(host, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
                Assert.True(overlay.FindControl<Button>("CancelTile")!.IsFocused);
                Assert.False(preview.IsVisible);
            }
            WorkspaceTestUi.Press(host, Key.Enter, PhysicalKey.Enter);
            Assert.False(overlay.Choosing);
            Assert.False(preview.IsVisible);
            if (cancel)
            {
                Assert.Same(a, owner.SelectedTab);
                Assert.Equal(2, a.Charts.Count);
                Assert.Single(b.Charts);
            }
            else
            {
                var tree = b.Factory.Capture(b.Root).Root.Children.Single();
                Assert.False(tree.Vertical);
                Assert.Equal("split", tree.Children[2].Kind);
                Assert.Same(b, Assert.Single(owner.Tabs));
            }
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("Left", false)]
    [InlineData("Right", false)]
    [InlineData("Top", false)]
    [InlineData("Bottom", false)]
    [InlineData("Left", true)]
    [InlineData("Right", true)]
    [InlineData("Top", true)]
    [InlineData("Bottom", true)]
    public async Task DockHeaderReleaseDefersOwnershipUntilChoiceAndPreviewMatchesFinalSplit(string side, bool across)
    {
        var host = new MainWindow { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            owner.Rename(a, "A");
            owner.AddWidget(a);
            var focus = a.ActiveChartId;
            var b = owner.AddTab(host.Model, "B");
            var other = owner.AddChart(b);
            var receiver = across ? owner.DetachTab(b).Host! : host;
            if (across)
            {
                owner.AddTab(receiver.Model, "Unrelated");
                await Panes<WidgetChooser>(receiver, 1);
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.ContextIdle);
                receiver.Position = new(800, 0);
            }
            owner.SelectTab(host.Model, a);
            host.Activate();
            await Panes<BarChart>(host, 2);
            receiver.UpdateLayout();
            var before = owner.Windows.Select(w => w.SelectedTabId).ToArray();
            var end = Center(host, TabButton(receiver, b));
            var start = Center(host, TabButton(host, a));
            ContentTabDrag? sample = null;
            host.GetVisualDescendants().OfType<ContentTabBar>().Single().DragMoved += e => sample = e;
            Hold(host, start, end);
            Assert.True(sample != null, $"Missing drag {start} -> {end}, {host.Position} -> {receiver.Position}");
            Assert.Equal(b.Id.ToString(), receiver.GetVisualDescendants().OfType<ContentTabBar>().Single().HeaderAt(sample.Position));
            Assert.True(TabButton(receiver, b).FindAncestorOfType<ContentTabHeader>()!.FindControl<Border>("DropHighlight")!.IsVisible,
                $"No highlight {start} -> {end}, {host.Position} -> {receiver.Position} {host.Bounds} {receiver.Bounds}");
            await Panes<BarChart>(receiver, 1);
            Assert.True(other.LatestChart.IsAttachedToVisualTree());
            host.MouseUp(end, MouseButton.Left);
            receiver.UpdateLayout();
            var overlay = Overlay(receiver);
            Assert.True(overlay.Choosing);
            Assert.Equal(before, owner.Windows.Select(w => w.SelectedTabId));
            Assert.Equal(2, a.Charts.Count);
            Assert.Single(b.Charts);
            var button = overlay.FindControl<Button>("Tile" + side)!;
            var choice = Center(receiver, button);
            receiver.MouseMove(choice);
            receiver.UpdateLayout();
            var preview = overlay.FindControl<Border>("Preview")!;
            Assert.True(preview.IsVisible);
            var expected = ScreenAreaOf(preview, receiver);
            receiver.MouseDown(choice, MouseButton.Left);
            receiver.MouseUp(choice, MouseButton.Left);
            await Panes<BarChart>(receiver, 3);
            Assert.False(overlay.Choosing);
            Assert.DoesNotContain(a, owner.Tabs);
            Assert.Equal("B", b.Title);
            Assert.Equal(3, owner.Charts.Distinct().Count());
            Assert.Equal(focus, owner.ActiveChart?.Id);
            Assert.Same(receiver, owner.InitialChart.WindowOwner!());
            var panes = await Panes<DocumentDockControl>(receiver, 3);
            var areas = panes.Where(p => p.DataContext != b.Views[other.Id].Owner).Select(p => ScreenAreaOf(p, receiver)).ToArray();
            var actual = areas[0].Union(areas[1]);
            Assert.InRange(Math.Abs(actual.X - expected.X) + Math.Abs(actual.Y - expected.Y), 0, 3);
            Assert.InRange(Math.Abs(actual.Width - expected.Width) + Math.Abs(actual.Height - expected.Height), 0, 4);
            var tree = b.Factory.Capture(b.Root).Root.Children.Single();
            Assert.Equal(side is "Top" or "Bottom", tree.Vertical);
            Assert.Equal("split", tree.Children[side is "Left" or "Top" ? 0 : 2].Kind);
            if (across) Assert.Empty(Assert.Single(host.Model.Tabs).Charts);
            CheckIndicators(receiver, focus!.Value);
            WorkspaceStore.Validate(owner.Capture());
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task DockGripDetachesSingleChartReturnsToInactivePaneAndTransfersPendingLoadOnlyOnce()
    {
        var reader = new PendingReader();
        var host = new MainWindow(reader, new TextPicker(Csv)) { Width = 700, Position = new(0, 0) };
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            owner.AddWidget(a);
            var b = owner.AddTab(host.Model, "B");
            owner.AddChart(b);
            owner.SelectTab(host.Model, a);
            var chart = owner.InitialChart;
            var loading = chart.Session.OpenAsync();
            var token = await reader.Entered.Task;
            var closed = 0;
            chart.Closed += () => closed++;
            await Panes<BarChart>(host, 2);
            var outside = new Point(950, 100);
            var grip = WorkspaceTestUi.Toolbar(chart.LatestChart.FindAncestorOfType<ChartView>()!).FindControl<Button>("ChartGrip")!;
            Hold(host, Center(host, grip), outside);
            host.MouseUp(outside, MouseButton.Left);
            Assert.Equal(2, owner.Windows.Count);
            var detached = owner.Windows[1].Host!;
            detached.Position = new(800, 0);
            var separate = detached.Model.SelectedTab!;
            await Panes<BarChart>(detached, 1);
            Assert.Same(chart, separate.Charts.Values.Single());
            Assert.Single(a.Charts);
            owner.SelectTab(host.Model, b);
            host.UpdateLayout();
            var returnGrip = WorkspaceTestUi.Toolbar(detached).FindControl<Button>("ChartGrip")!;
            Hold(detached, Center(detached, returnGrip), Center(detached, TabButton(host, a)));
            await Panes<BarChart>(host, 1);
            var edge = detached.PointToClient(host.PointToScreen(new(6, 250)));
            detached.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            host.UpdateLayout();
            Assert.True(Overlay(host).FindControl<Border>("Preview")!.IsVisible);
            detached.MouseUp(edge, MouseButton.Left);
            await Panes<BarChart>(host, 2);
            await Panes<WidgetChooser>(detached, 1);
            Assert.Equal(a, host.Model.SelectedTab);
            Assert.Same(chart, owner.ActiveChart);
            for (var i = 0; i < 3; i++)
            {
                Assert.True(owner.Dock(a, chart.Id, separate, null, DockSide.Center));
                Assert.True(owner.Dock(separate, chart.Id, a, null, DockSide.Left));
            }
            Assert.False(token.IsCancellationRequested);
            Assert.Equal(0, closed);
            var bars = SyntheticBars.Create();
            reader.Result.SetResult(new BarReadResult.Success(bars));
            await loading;
            await Panes<BarChart>(host, 2);
            Assert.Same(bars, chart.LatestChart.Dataset);
            Assert.Contains(bars.Instrument.Symbol, a.Views[chart.Id].Title);
            Assert.Same(host, chart.WindowOwner!());
            ChartCommand(chart.LatestChart, "CloseChart");
            Assert.Equal(1, closed);
            Assert.Single(a.Charts);
            Assert.Empty(separate.Charts);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("Escape")]
    [InlineData("Cancel")]
    [InlineData("Outside")]
    [InlineData("Invalid")]
    [InlineData("CaptureLost")]
    [InlineData("GripEscape")]
    [InlineData("GripCaptureLost")]
    public async Task DockCancellationRestoresSelectionAndBothTrees(string mode)
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            owner.AddWidget(a);
            var b = owner.AddTab(host.Model, "B");
            owner.AddChart(b);
            await Panes<BarChart>(host, 1);
            owner.SelectTab(host.Model, a);
            await Panes<BarChart>(host, 2);
            var snapshot = JsonSerializer.Serialize(owner.Capture());
            var start = mode is "GripEscape" or "GripCaptureLost" ? WorkspaceTestUi.Toolbar(owner.InitialChart.LatestChart
                .FindAncestorOfType<ChartView>()!).FindControl<Button>("ChartGrip")! : TabButton(host, a);
            var end = Center(host, TabButton(host, b));
            IPointer? pointer = null;
            host.AddHandler(InputElement.PointerMovedEvent, (_, e) => pointer = e.Pointer, handledEventsToo: true);
            Hold(host, Center(host, start), end);
            await Panes<BarChart>(host, 1);
            if (mode is "CaptureLost" or "GripCaptureLost" or "GripEscape" or "Invalid")
            {
                if (mode is "CaptureLost" or "GripCaptureLost") pointer!.Capture(null);
                if (mode == "GripEscape") WorkspaceTestUi.Press(host, Key.Escape, PhysicalKey.Escape);
                host.MouseUp(new(380, 350), MouseButton.Left);
            }
            else
            {
                host.MouseUp(end, MouseButton.Left);
                host.UpdateLayout();
                Assert.True(Overlay(host).Choosing);
                if (mode == "Escape") WorkspaceTestUi.Press(host, Key.Escape, PhysicalKey.Escape);
                else
                {
                    var dismiss = mode == "Outside" ? new Point(90, 90) : Center(host, Overlay(host).FindControl<Button>("CancelTile")!);
                    host.MouseDown(dismiss, MouseButton.Left);
                    host.MouseUp(dismiss, MouseButton.Left);
                }
            }
            await Panes<BarChart>(host, 2);
            Assert.False(Overlay(host).Choosing);
            Assert.False(Overlay(host).FindControl<Border>("Preview")!.IsVisible);
            Assert.Equal(snapshot, JsonSerializer.Serialize(owner.Capture()));
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public void DockRejectedExtractionDoesNotLeaveAnEmptyWindowOrAnExtraTab()
    {
        var owner = new WorkspaceController();
        try
        {
            var tab = owner.SelectedTab!;
            owner.AddWidget(tab);
            // Version 3 permits a split without an intervening divider.
            var layout = tab.Factory.Capture(tab.Root);
            var split = layout.Root.Children.Single();
            split.Children.RemoveAt(1);
            layout.Root.Children[0] = split with { ActiveIndex = 0 };
            tab.Root = tab.Factory.Restore(layout, tab.Views);
            var before = JsonSerializer.Serialize(owner.Capture());
            owner.DetachChart(tab, owner.InitialChart.Id, new(200, 200));
            Assert.Single(owner.Windows);
            Assert.False(owner.InsertChart(tab, owner.InitialChart.Id, owner.ActiveWindow, 0));
            Assert.Equal(before, JsonSerializer.Serialize(owner.Capture()));
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task DockGripGroupsFillsAndInsertsWithoutChangingDeliberateSiblings()
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            var first = owner.InitialChart;
            owner.AddWidget(a);
            var second = (ChartDocument)owner.ActiveChart!;
            var b = owner.AddTab(host.Model, "B", split: true);
            owner.SelectTab(host.Model, a);
            await Panes<BarChart>(host, 2);
            Point Grip() => Center(host, WorkspaceTestUi.Toolbar(first.LatestChart.FindAncestorOfType<ChartView>()!)
                .FindControl<Button>("ChartGrip")!);
            var center = Center(host, second.LatestChart);
            Hold(host, Grip(), center);
            Assert.True(Overlay(host).FindControl<Border>("Preview")!.IsVisible);
            host.MouseUp(center, MouseButton.Left);
            await Panes<DocumentTabStrip>(host, 1);
            Assert.Same(first, owner.ActiveChart);
            Assert.Same(a.Views[first.Id].Owner, a.Views[second.Id].Owner);
            Hold(host, Grip(), Center(host, TabButton(host, b)));
            var panes = await Panes<WidgetChooser>(host, 2);
            var fill = Center(host, panes[1]);
            host.MouseMove(fill, RawInputModifiers.LeftMouseButton);
            host.MouseUp(fill, MouseButton.Left);
            await Panes<BarChart>(host, 1);
            await Panes<WidgetChooser>(host, 1);
            Assert.Same(first, b.Charts.Values.Single());
            Assert.Same(second, a.Charts.Values.Single());
            var gap = TabButton(host, b).TranslatePoint(new(1, 10), host)!.Value;
            Hold(host, Grip(), gap);
            host.MouseUp(gap, MouseButton.Left);
            await Panes<BarChart>(host, 1);
            Assert.Equal(3, host.Model.Tabs.Count);
            var inserted = host.Model.Tabs[1];
            Assert.Same(first, inserted.Charts.Values.Single());
            Assert.Equal([a, inserted, b], host.Model.Tabs);
            Assert.Empty(b.Charts);
            owner.SelectTab(host.Model, b);
            Assert.Equal(host.ClientSize.Width, Assert.Single(await Panes<WidgetChooser>(host, 1)).Bounds.Width);
            WorkspaceStore.Validate(owner.Capture());
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task DockTabDirectlyIntoHoveredPaneKeepsGroupEmptyPaneAndOuterShares()
    {
        var host = new MainWindow();
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var a = owner.SelectedTab!;
            var grouped = owner.AddChart(a);
            a.Factory.SplitRight(a.ActivePane);
            var b = owner.AddTab(host.Model, "B");
            var left = owner.AddChart(b);
            owner.AddWidget(b);
            owner.SelectTab(host.Model, a);
            await Panes<WidgetChooser>(host, 1);
            Hold(host, Center(host, TabButton(host, a)), Center(host, TabButton(host, b)));
            var panes = await Panes<BarChart>(host, 2);
            var edge = panes[1].TranslatePoint(new(panes[1].Bounds.Width / 2, 28), host)!.Value;
            host.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            host.UpdateLayout();
            var preview = ScreenAreaOf(Overlay(host).FindControl<Border>("Preview")!, host);
            Assert.InRange(preview.Width, host.ClientSize.Width / 2 - 2, host.ClientSize.Width / 2 + 2);
            host.MouseUp(edge, MouseButton.Left);
            Assert.False(Overlay(host).Choosing);
            Assert.Single(owner.Tabs);
            await Panes<BarChart>(host, 3);
            await Panes<WidgetChooser>(host, 1);
            Assert.Same(grouped, owner.ActiveChart);
            Assert.Same(b.Views[grouped.Id].Owner, b.Views[owner.InitialChart.Id].Owner);
            Assert.Equal(.5, b.Views[left.Id].Owner!.Proportion, 2);
            var saved = owner.Capture();
            WorkspaceStore.Validate(saved);
            await owner.RestoreAsync(saved);
            await Panes<BarChart>(host, 3);
            await Panes<WidgetChooser>(host, 1);
            Assert.Equal(grouped.Id, owner.ActiveChart?.Id);
            Assert.Equal(4, owner.Charts.Count);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task DockBetweenDetachedWindowsIgnoresCoveredStripAndRestoresSelectionOnDismissal()
    {
        var main = new MainWindow { Width = 600 };
        main.Show();
        var owner = main.Controller;
        try
        {
            await WorkspaceTestUi.Ready(main);
            var source = owner.DetachTab(owner.SelectedTab!).Host!;
            var a = source.Model.SelectedTab!;
            var b = owner.AddTab(main.Model, "B");
            owner.AddChart(b);
            var receiver = owner.DetachTab(b).Host!;
            var other = owner.AddTab(receiver.Model, "Other");
            await Panes<WidgetChooser>(receiver, 1);
            await Panes<BarChart>(source, 1);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.ContextIdle);
            source.Position = new(0, 0);
            receiver.Position = new(700, 0);
            main.Position = new(700, 200);
            receiver.Activate();
            source.Activate();
            var start = Center(source, TabButton(source, a));
            var end = Center(source, TabButton(receiver, b));
            Hold(source, start, end);
            source.MouseUp(end, MouseButton.Left);
            receiver.UpdateLayout();
            Assert.True(Overlay(receiver).Choosing);
            WorkspaceTestUi.Press(receiver, Key.Escape, PhysicalKey.Escape);
            Assert.Same(a, source.Model.SelectedTab);
            Assert.Same(other, receiver.Model.SelectedTab);
            Assert.Same(owner.InitialChart, owner.ActiveChart);

            // The main strip is behind the receiver's layout. A release there
            // fills the foreground chooser instead of appending to the strip.
            var grip = WorkspaceTestUi.Toolbar(source).FindControl<Button>("ChartGrip")!;
            var covered = source.PointToClient(main.PointToScreen(new(300, 18)));
            Hold(source, Center(source, grip), covered);
            receiver.UpdateLayout();
            Assert.True(Overlay(receiver).FindControl<Border>("Preview")!.IsVisible);
            source.MouseUp(covered, MouseButton.Left);
            await Panes<BarChart>(receiver, 1);
            Assert.Same(owner.InitialChart, Assert.Single(other.Charts.Values));
            Assert.Empty(a.Charts);
            Assert.Single(main.Model.Tabs);
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(6, 300, "Left")]
    [InlineData(794, 300, "Right")]
    [InlineData(400, 44, "Top")]
    [InlineData(400, 594, "Bottom")]
    public async Task DockSameTabGripOnLayoutEdgeReclaimsOnlyVacatedSpace(int x, int y, string side)
    {
        var host = new MainWindow { Width = 800, Height = 600 };
        host.Show();
        var owner = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            var tab = owner.SelectedTab!;
            var moved = owner.InitialChart;
            owner.AddWidget(tab);
            owner.AddWidget(tab);
            var bars = await Panes<BarChart>(host, 3);
            var grip = WorkspaceTestUi.Toolbar(bars[0].FindAncestorOfType<ChartView>()!).FindControl<Button>("ChartGrip")!;
            var end = new Point(x, y);
            Hold(host, Center(host, grip), end);
            var preview = Overlay(host).FindControl<Border>("Preview")!;
            Assert.True(preview.IsVisible);
            var expected = ScreenAreaOf(preview, host);
            host.MouseUp(end, MouseButton.Left);
            var panes = await Panes<DocumentDockControl>(host, 3);
            var actual = ScreenAreaOf(panes.Single(p => p.DataContext == tab.Views[moved.Id].Owner), host);
            Assert.InRange(Math.Abs(expected.X - actual.X) + Math.Abs(expected.Y - actual.Y), 0, 2);
            Assert.InRange(Math.Abs(expected.Width - actual.Width) + Math.Abs(expected.Height - actual.Height), 0, 2);
            var tree = tab.Factory.Capture(tab.Root).Root.Children.Single();
            Assert.Equal(side is "Top" or "Bottom", tree.Vertical);
            Assert.Equal(moved.Id, tree.Children[side is "Left" or "Top" ? 0 : 2].Children.Single().ViewId);
            Assert.Same(moved, owner.ActiveChart);
        }
        finally { owner.Close(); }
    }
}

public sealed partial class WorkspaceReplayTests
{
    [AvaloniaFact]
    public async Task DockReplayGroupAndStudySurviveChartAndTabMovesAndDiskRestore()
    {
        var workspace = new WorkspaceController();
        var restored = new WorkspaceController();
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var a = workspace.SelectedTab!;
            var chart = workspace.InitialChart;
            await OpenPriceFixture(chart, PriceFixture);
            chart.SetTimeframe(ChartTimeframe.M1);
            await chart.BeginPick(RangePick.First);
            chart.Pick(chart.Dataset!.Bars.First(b => b.StartUtc == Start));
            chart.CreateReplayGroup();
            var group = chart.Replay!;
            var peer = workspace.AddChart(a);
            await OpenPriceFixture(peer, PriceFixture);
            peer.JoinReplayGroup(group);
            var study = chart.Studies.Add(TauTick.Studies.VwapDefinition.Id);
            Assert.True(await group.Prepare(false, Start.AddSeconds(2), 9));
            var extent = chart.Extent!;
            var margin = TimeSpan.TicksPerDay;
            var time = new ChartTimeRange(extent.StartUtcTicks - margin, extent.EndUtcTicks + margin);
            chart.SetViewport(time, new(96, 103));
            chart.SetWheelMode(ChartWheelMode.Scroll);
            peer.SetWheelMode(ChartWheelMode.Zoom);
            var cursor = chart.Frame!.Cursor;
            var dataset = chart.Dataset;
            workspace.DetachChart(a, chart.Id, new(100, 100));
            var detached = workspace.SelectedTab!;
            Assert.True(workspace.Dock(detached, chart.Id, a, null, DockSide.Right));
            var target = workspace.AddTab(workspace.Windows[1], "B");
            workspace.AddChart(target);
            Assert.True(workspace.Dock(a, null, target, null, DockSide.Top));
            Assert.Same(dataset, chart.Dataset);
            Assert.Same(study, chart.Studies.Instances.Single());
            Assert.Same(group, chart.Replay);
            Assert.Equal(cursor, chart.Frame.Cursor);
            Assert.Equal(time, chart.VisibleTimeRange);
            Assert.Equal(ChartWheelMode.Scroll, chart.WheelMode);
            Assert.Equal(ChartWheelMode.Zoom, peer.WheelMode);
            var store = new WorkspaceStore(Path.Combine(directory.FullName, "dock.json"));
            await store.SaveAsync(workspace.Capture());
            await restored.RestoreAsync((await store.LoadAsync()).State!);
            var moved = restored.SelectedTab!.Charts[chart.Id];
            Assert.Equal(ChartTimeframe.M1, moved.TimeframePreference);
            Assert.Equal(time, moved.VisibleTimeRange);
            Assert.Equal(ChartWheelMode.Scroll, moved.WheelMode);
            Assert.Equal(ChartWheelMode.Zoom, restored.SelectedTab.Charts[peer.Id].WheelMode);
            Assert.Equal(new ChartPriceRange(96, 103), moved.ManualPriceRange);
            Assert.Single(moved.Studies.Instances);
            Assert.Same(restored.SelectedTab.Charts[peer.Id].Replay, moved.Replay);
            Assert.Equal(cursor, moved.Frame!.Cursor);
            Assert.Equal(PlaybackState.Paused, moved.Frame.State);
            Assert.Equal(3, restored.Charts.Count);
        }
        finally { workspace.Close(); restored.Close(); directory.Delete(true); }
    }
}
