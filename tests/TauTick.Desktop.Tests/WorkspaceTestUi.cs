using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace TauTick.Desktop.Tests;

internal static class WorkspaceTestUi
{
    internal static void ChooseMenu(MainWindow window, params string[] path)
    {
        var menu = window.GetVisualDescendants().OfType<MenuItem>()
            .Single(item => AutomationProperties.GetAutomationId(item) == "ApplicationMenu");
        Assert.True(menu.IsEffectivelyVisible && menu.Bounds.Width > 0);
        foreach (var id in path)
            menu = menu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == id);
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    // Flyout content shares the toolbar namescope but is outside the window visual tree.
    internal static UI.ChartToolbar Toolbar(Control pane) =>
        pane.GetVisualDescendants().OfType<UI.ChartToolbar>().Single();

    internal static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
        window.UpdateLayout();
    }

    internal static Button OpenFlyout(Window window, UI.ChartToolbar toolbar, string name, bool space = false)
    {
        var button = toolbar.FindControl<Button>(name)!;
        Assert.True(button.IsEffectivelyVisible && button.Bounds.Width > 0, name);
        Assert.True(button.Focus(NavigationMethod.Tab), name);
        if (space) Press(window, Key.Space, PhysicalKey.Space);
        else Press(window, Key.Enter, PhysicalKey.Enter);
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        Assert.True(flyout.IsOpen, name);
        var content = Assert.IsAssignableFrom<Control>(flyout.Content);
        Assert.True(content.IsKeyboardFocusWithin, name);
        return button;
    }

    // Dock materializes nested content on dispatcher turns, as it does in the native application.
    internal static async Task Ready(Window window, string control = "BarChart")
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == control))
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException($"Dock did not present {control}.");
            window.UpdateLayout();
            await Task.Delay(10);
        }
        window.UpdateLayout();
    }
}
