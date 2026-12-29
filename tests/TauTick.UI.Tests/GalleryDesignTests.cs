using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Logging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TauTick.UI.Gallery;

namespace TauTick.UI.Tests;

public sealed class GalleryDesignTests
{
    [AvaloniaFact]
    public void GalleryAutomationNamesIdentifyTheSceneAndToggle()
    {
        var window = new GalleryWindow();
        window.Show();
        try
        {
            string Name(string id) => ControlAutomationPeer.CreatePeerForElement(Target<Button>(window, id)).GetName();

            Assert.Equal("Gallery / controls", Name("gallery"));
            Assert.Equal("Selected toggle", Name("StateToggle"));
            Target<Button>(window, "Scene-settings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.Equal("Gallery / settings", Name("gallery"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ReloadReplacesTheActiveCompactDictionaryAndHonorsEditsMadeInNormalDensity()
    {
        var window = new GalleryWindow();
        window.Show();
        try
        {
            var selector = Target<ComboBox>(window, "DensitySelector");
            var merged = window.Resources.MergedDictionaries;
            void ExpectHeight(double height)
            {
                window.UpdateLayout();
                Assert.Equal(height, Target<Button>(window, "StateAction").Bounds.Height);
            }

            // Simulate AXAML replacing the keyed resource while the window instance survives.
            void Reload(IResourceProvider dictionary)
            {
                window.Resources["CompactDensity"] = dictionary;
                Logger.Sink!.Log(LogEventLevel.Information, "HotAvalonia", window, "Recompiling CompactDensity.axaml");
                Logger.Sink!.Log(LogEventLevel.Information, "HotAvalonia", window, "Reloading GalleryWindow.axaml");
                Dispatcher.UIThread.RunJobs();
            }

            selector.SelectedIndex = 1;
            ExpectHeight(28);
            var original = Assert.Single(merged);
            Reload(new ResourceDictionary { ["TauControlHeight"] = 42d });
            ExpectHeight(42);
            Assert.Same(window.Resources["CompactDensity"], Assert.Single(merged));
            window.ResetScene();
            ExpectHeight(42);
            selector.SelectedIndex = 0;
            Reload(original);
            ExpectHeight(32);
            Assert.Empty(merged);
            selector.SelectedIndex = 1;
            ExpectHeight(28);
            Assert.Same(window.Resources["CompactDensity"], Assert.Single(merged));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void PaletteDensityAndWidthAreIndependentAndResetOnlyReplacesTheSample()
    {
        var window = new GalleryWindow();
        window.Show();
        try
        {
            var action = Target<Button>(window, "StateAction");
            Assert.Equal(32, action.Bounds.Height);
            var field = Target<TextBox>(window, "StateInvalid");
            Assert.Contains("tauInvalid", field.Classes);
            field.Text = "SYN";
            Assert.False(window.SceneState.MissingName);
            Assert.DoesNotContain("tauInvalid", field.Classes);

            Target<ComboBox>(window, "PaletteSelector").SelectedIndex = 1;
            Target<ComboBox>(window, "DensitySelector").SelectedIndex = 1;
            window.UpdateLayout();
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.Equal(28, action.Bounds.Height);
            Assert.Equal(1040, window.Width);
            Target<Button>(window, "CompactPreview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.Equal(560, window.Width);
            Assert.Equal(28, action.Bounds.Height);
            Assert.Equal("SYN", field.Text);

            window.ResetScene();
            window.UpdateLayout();
            Assert.True(window.SceneState.MissingName);
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.Equal(28, Target<Button>(window, "StateAction").Bounds.Height);
            Target<ComboBox>(window, "DensitySelector").SelectedIndex = 0;
            window.UpdateLayout();
            Assert.Equal(32, Target<Button>(window, "StateAction").Bounds.Height);
            Assert.Equal(560, window.Width);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CalendarFollowsTheInterfacePaletteWithoutChangingDatesOrDensity()
    {
        var window = new GalleryWindow(new("calendar"));
        window.Show();
        try
        {
            var day = Target<Button>(window, "Date-2026-10-30");
            var next = Target<Button>(window, "NextMonth");
            var light = day.Background;
            var size = next.Bounds.Size;
            Assert.Contains("endpoint", day.Classes);
            Assert.NotNull(Assert.Single(next.GetVisualDescendants().OfType<VectorIcon>()).Data);
            Assert.Equal(ThemeVariant.Light, day.ActualThemeVariant);
            Target<ComboBox>(window, "PaletteSelector").SelectedIndex = 1;
            window.UpdateLayout();
            Assert.Equal(ThemeVariant.Dark, day.ActualThemeVariant);
            Assert.NotEqual(light, day.Background);
            Assert.Contains("endpoint", day.Classes);
            Assert.Equal(size, next.Bounds.Size);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void WindowMarksStayInsideNamedNativeButtons()
    {
        var window = new GalleryWindow(new("icons", true));
        window.Show();
        try
        {
            void Check(string id, string label, WindowDecorationsElementRole role)
            {
                var button = Target<Button>(window, id);
                Assert.Equal(label, AutomationProperties.GetName(button));
                Assert.Equal(role, WindowDecorationProperties.GetElementRole(button));
                var icon = Assert.Single(button.GetVisualDescendants().OfType<VectorIcon>());
                Assert.NotNull(icon.Data);
                Assert.False(icon.IsHitTestVisible);
                Assert.Equal(16, icon.Bounds.Width);
                Assert.Equal(16, icon.Bounds.Height);
            }
            Check("MinimizeWindow", "Minimize", WindowDecorationsElementRole.MinimizeButton);
            Check("MaximizeWindow", "Maximize", WindowDecorationsElementRole.MaximizeButton);
            Check("CloseWindow", "Close window", WindowDecorationsElementRole.CloseButton);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void DockedChartsAndContentTabsHaveIndependentResetPaths()
    {
        var window = new GalleryWindow(new("layouts"));
        window.Show();
        try
        {
            // Dock attaches the document presenters on the dispatcher after the first layout.
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.NotNull(Target<Charting.BarChart>(window, "DockChart-SYN").Dataset);
            Assert.Equal(100.25m, Target<Charting.BarChart>(window, "DockChart-Reference").WatchedPrice);
            Target<Button>(window, "Scene-toolbar").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.Equal("toolbar", window.Scene);
            var play = Target<Button>(window, "Play");
            Assert.NotNull(Assert.Single(play.GetVisualDescendants().OfType<VectorIcon>()).Data);
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(Target<Button>(window, "Pause").IsVisible);
            window.ResetScene();
            window.UpdateLayout();
            Assert.True(Target<Button>(window, "Play").IsVisible);
        }
        finally { window.Close(); }
    }

    private static T Target<T>(Window window, string id) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control =>
            control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == id);
}
