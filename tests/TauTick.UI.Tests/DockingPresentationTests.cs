using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TauTick.UI.Gallery;

namespace TauTick.UI.Tests;

public sealed class DockingPresentationTests
{
    [AvaloniaFact]
    public void TabPressEndsOnClickOrCaptureLossBeforeDragging()
    {
        var tabs = new ContentTabBar();
        tabs.SetTabs([new("a", "A"), new("b", "B")], "a");
        var window = new Window { Width = 480, Height = 50, Content = tabs };
        window.Show();
        try
        {
            string? selected = null;
            tabs.SelectionRequested += id => selected = id;
            IPointer? pointer = null;
            window.AddHandler(InputElement.PointerMovedEvent, (_, e) => pointer = e.Pointer, handledEventsToo: true);
            var tab = tabs.GetVisualDescendants().OfType<ContentTabHeader>().Last();
            var start = tab.TranslatePoint(new(25, 16), window)!.Value;
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(start + new Point(0, 3), RawInputModifiers.LeftMouseButton);
            Assert.True(tabs.IsTabPressed);
            Assert.False(tabs.IsDragging);
            pointer!.Capture(window);
            Assert.False(tabs.IsTabPressed);
            Assert.Same(window, pointer.Captured);
            window.MouseUp(start, MouseButton.Left);
            Assert.Null(selected);
            window.MouseDown(start, MouseButton.Left);
            window.MouseUp(start, MouseButton.Left);
            Assert.Equal("b", selected);
            Assert.False(tabs.IsTabPressed);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void GalleryCancelsCapturedTabAfterKeyboardFocusLeavesStrip()
    {
        var window = new GalleryWindow(new("toolbar"));
        window.Show();
        try
        {
            var tabs = window.GetVisualDescendants().OfType<ContentTabBar>().Single();
            var header = tabs.GetVisualDescendants().OfType<ContentTabHeader>().First();
            var start = header.TranslatePoint(new(25, 16), window)!.Value;
            var append = tabs.FindControl<Button>("AddContentTab")!.TranslatePoint(new(12, 12), window)!.Value;
            window.MouseDown(start, MouseButton.Left);
            Assert.True(tabs.IsTabPressed);
            Assert.False(tabs.IsDragging);
            window.MouseMove(append, RawInputModifiers.LeftMouseButton);
            window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
            window.KeyRelease(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
            Assert.True(tabs.IsDragging);
            Assert.True(tabs.IsTabPressed);
            Assert.False(tabs.IsKeyboardFocusWithin);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(tabs.IsDragging);
            Assert.False(tabs.IsTabPressed);
            Assert.False(tabs.FindControl<Border>("InsertionMarker")!.IsVisible);
            window.MouseUp(append, MouseButton.Left);
            Assert.Same(header, tabs.GetVisualDescendants().OfType<ContentTabHeader>().First());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task HeaderMiddleAndInsertionAreExclusiveAndPinnedAppendMarkerStaysVisibleOnOverflow()
    {
        var tabs = new ContentTabBar();
        var window = new Window { Content = tabs, Width = 370, Height = 38 };
        var items = Enumerable.Range(1, 8).Select(i => new ContentTabItem($"tab-{i}", $"Long tab name {i}")).ToArray();
        tabs.SetTabs(items, items[0].Id);
        window.Show();
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            window.UpdateLayout();
            var header = tabs.GetVisualDescendants().OfType<ContentTabHeader>().First();
            var center = header.PointToScreen(new(header.Bounds.Width / 2, 16));
            Assert.Equal(items[0].Id, tabs.HeaderAt(center));
            Assert.Null(tabs.InsertionAt(center));
            tabs.ShowDrop(null, tabs.HeaderAt(center));
            Assert.True(header.FindControl<Border>("DropHighlight")!.IsVisible);
            var gap = header.PointToScreen(new(header.Bounds.Width - 2, 16));
            Assert.Null(tabs.HeaderAt(gap));
            Assert.Equal(1, tabs.InsertionAt(gap));
            var plus = tabs.FindControl<Button>("AddContentTab")!;
            var append = plus.PointToScreen(new(12, 12));
            Assert.Null(tabs.HeaderAt(append));
            Assert.Equal(items.Length, tabs.InsertionAt(append));
            tabs.ShowDrop(items.Length, null);
            window.UpdateLayout();
            var marker = tabs.FindControl<Border>("InsertionMarker")!;
            Assert.True(marker.IsEffectivelyVisible);
            Assert.InRange(marker.TranslatePoint(default, tabs)!.Value.X, 0, tabs.Bounds.Width - marker.Bounds.Width);
            Assert.False(header.FindControl<Border>("DropHighlight")!.IsVisible);
            tabs.CancelDrag();
            Assert.False(marker.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(182)]
    [InlineData(700)]
    public void GripAndCloseStayFullSizeOnTheSameRow(int width)
    {
        var toolbar = new ChartToolbar();
        var window = new Window { Width = width, Height = 24, Content = toolbar };
        window.Show();
        try
        {
            window.UpdateLayout();
            var grip = toolbar.FindControl<Button>("ChartGrip")!;
            var close = toolbar.FindControl<Button>("CloseChart")!;
            Assert.Equal(new Size(20, 24), grip.Bounds.Size);
            Assert.Equal(new Size(24, 24), close.Bounds.Size);
            Assert.Equal(0, grip.TranslatePoint(default, toolbar)!.Value.X);
            Assert.Equal(width - 24, close.TranslatePoint(default, toolbar)!.Value.X);
        }
        finally { window.Close(); }
    }
}
