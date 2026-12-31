using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Themes.Fluent2;
using Avalonia.Threading;
using TauTick.UI.Gallery.Scenes;

namespace TauTick.UI.Gallery;

public sealed partial class GalleryWindow : Window
{
    private static readonly string[] Shortcuts = ["controls", "toolbar", "settings", "library", "empty", "calendar", "conflict"];
    private IResourceProvider? _appliedDensity;
    private string? _lastReload;
    private bool _compactDensity;
    public string Scene { get; private set; }
    public GalleryState SceneState { get; private set; } = new();

    public GalleryWindow() : this(new GalleryOptions()) { }

    public GalleryWindow(GalleryOptions options)
    {
        Scene = options.Scene;
        Width = options.Compact ? 560 : 1040;
        RequestedThemeVariant = ThemeVariant.Light;
        WindowHeader.ConfigureWindow(this);
        InitializeComponent();
        InitializeComponentState();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || ChromeHost.Content is not WindowHeader { Tabs.IsDragging: true } chrome) return;
            chrome.Tabs.CancelDrag();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Control) return;
            if (e.Key is >= Key.D1 and <= Key.D7) Select(Shortcuts[e.Key - Key.D1]);
            else if (e.Key == Key.R) ResetScene();
            else return;
            e.Handled = true;
        };
        ScalingChanged += (_, _) => UpdateSessionInfo();
        SizeChanged += (_, e) => ArrangeNavigation(e.NewSize.Width);
        Opened += (_, _) =>
        {
            UpdateSessionInfo();
            Console.WriteLine($"GALLERY_READY pid={Environment.ProcessId} scene={Scene} scale={RenderScaling} display={Environment.GetEnvironmentVariable("DISPLAY") ?? "desktop"}");
        };
        ReloadLog.Activity += OnReloadActivity;
        Closed += (_, _) => ReloadLog.Activity -= OnReloadActivity;
    }

    private void UpdateSessionInfo() =>
        SessionInfo.Text = $"PID {Environment.ProcessId} · {Environment.GetEnvironmentVariable("DISPLAY") ?? "desktop"} · {RenderScaling:0.##}×";

    private void InitializeComponentState()
    {
        UpdateSessionInfo();
        foreach (var group in GalleryOptions.Pages.GroupBy(page => page.Section))
        {
            Navigation.Children.Add(new TextBlock
            {
                Classes = { "tauCaption" }, Text = group.Key, Margin = new(10, 16, 0, 4)
            });
            foreach (var page in group)
            {
                var button = new Button
                {
                    Tag = page.Key, Classes = { "tau", "quiet", "navigation" },
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10,
                        Children = { new VectorIcon(page.Icon), new TextBlock { Text = page.Title } }
                    }
                };
                AutomationProperties.SetAutomationId(button, "Scene-" + page.Key);
                AutomationProperties.SetName(button, page.Title);
                button.Click += (_, _) => Select(page.Key);
                Navigation.Children.Add(button);
            }
        }
        ArrangeNavigation(Width);
        Palette.SelectedIndex = RequestedThemeVariant == ThemeVariant.Dark ? 1 : 0;
        Palette.SelectionChanged += (_, _) => RequestedThemeVariant = Palette.SelectedIndex == 1 ? ThemeVariant.Dark : ThemeVariant.Light;
        Density.SelectedIndex = _compactDensity ? 1 : 0;
        Density.SelectionChanged += (_, _) =>
        {
            _compactDensity = Density.SelectedIndex == 1;
            ApplyDensity();
        };
        ApplyDensity();
        CompactPreview.Click += (_, _) => SetWidth(560);
        WidePreview.Click += (_, _) => SetWidth(1040);
        Reset.Click += (_, _) => ResetScene();
        SceneSelector.ItemsSource = GalleryOptions.Pages;
        SceneSelector.SelectionChanged += (_, _) =>
        {
            if (SceneSelector.SelectedItem is not GalleryPage page) return;
            Scene = page.Key;
            ResetScene();
        };
        Select(Scene);
    }

    private void ApplyDensity()
    {
        // HotAvalonia rebuilds the AXAML resources without re-running the window constructor.
        var density = _compactDensity ? (IResourceProvider)Resources["CompactDensity"]! : null;
        var resources = Resources.MergedDictionaries;
        if (_appliedDensity != null && _appliedDensity != density) resources.Remove(_appliedDensity);
        if (density != null && !resources.Contains(density)) resources.Add(density);
        _appliedDensity = density;
        foreach (var theme in Application.Current!.Styles.OfType<Fluent2Theme>())
            theme.DensityStyle = _compactDensity ? DensityStyle.Compact : DensityStyle.Normal;
    }

    private void ArrangeNavigation(double width)
    {
        Sidebar.IsVisible = width >= 840;
        PaletteLabel.IsVisible = DensityLabel.IsVisible = ResetLabel.IsVisible = width >= 720;
    }

    private void SetWidth(double width)
    {
        if (WindowState == WindowState.Normal)
        {
            Width = width;
            return;
        }
        // X11 may deliver the restored bounds after the next dispatcher turn.
        // Wait for that native resize before applying the preview width.
        Resized += OnRestored;
        WindowState = WindowState.Normal;
        void OnRestored(object? sender, WindowResizedEventArgs args)
        {
            Resized -= OnRestored;
            Dispatcher.UIThread.Post(() =>
            {
                if (WindowState == WindowState.Normal) Width = width;
            });
        }
    }

    private void Select(string key) => SceneSelector.SelectedItem = GalleryOptions.Pages.Single(p => p.Key == key);

    public void ResetScene()
    {
        foreach (var button in Navigation.Children.OfType<Button>())
            button.Classes.Set("selected", Equals(button.Tag, Scene));
        SceneState = new GalleryState();
        var reset = new MenuItem { Header = "_Reset scene" };
        AutomationProperties.SetAutomationId(reset, "ResetSceneMenu");
        reset.Click += (_, _) => ResetScene();
        var gallery = new MenuItem { Header = "_Gallery", Items = { reset } };
        AutomationProperties.SetAutomationId(gallery, "GalleryMenu");
        AutomationProperties.SetName(gallery, "Gallery");
        var chrome = new WindowHeader { ApplicationMenu = new Menu { Items = { gallery } } };
        ChromeHost.Content = chrome;
        Control scene = Scene switch
        {
            "toolbar" => new ToolbarScene(chrome.Tabs),
            "settings" => new SettingsScene(),
            "library" => LibraryScene.Create(),
            "empty" or "calendar" or "conflict" => CalendarScene.Create(Scene, () => Select("library")),
            "typography" => new TypographyScene(),
            "spacing" => new SpacingScene(),
            "icons" => new IconsScene(),
            "navigation" => new NavigationScene(),
            "layouts" => new LayoutsScene(),
            _ => new ControlsScene()
        };
        if (Scene != "toolbar")
        {
            chrome.Tabs.SetTabs([new("gallery", "Gallery / " + Scene)], "gallery");
            chrome.Tabs.AddRequested += () => Select("navigation");
            chrome.Tabs.NewChartRequested += () => Select("toolbar");
        }
        scene.DataContext = SceneState;
        AutomationProperties.SetAutomationId(scene, "CurrentScene");
        SceneHost.Content = scene;
        Scroller.ScrollToHome();
        ShowStatus($"Scene ready · {Scene}" + (_lastReload is null ? "" : $" · {_lastReload}"));
        Console.WriteLine($"SCENE_READY pid={Environment.ProcessId} scene={Scene}");
    }

    private void ShowStatus(string message)
    {
        Status.Text = message;
        ToolTip.SetTip(Status, message);
    }

    private void OnReloadActivity(string message) => Dispatcher.UIThread.Post(() =>
    {
        _lastReload = message;
        ApplyDensity();
        ShowStatus($"Scene {Scene} · {message}");
    });
}
