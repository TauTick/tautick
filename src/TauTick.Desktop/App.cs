using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent2;

namespace TauTick.Desktop;

public sealed class App : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = TauTick.UI.FluentDesign.Palette(Environment.GetEnvironmentVariable("TAUTICK_THEME"));
        Styles.Add(new Fluent2Theme());
        Styles.Add(new Dock.Avalonia.Themes.Fluent.DockFluentTheme());
        Styles.Add(new TauTick.UI.Theme());
        Styles.Add(new TauTick.UI.FluentDesign());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnLastWindowClose;
            desktop.MainWindow = new MainWindow(store: Workspace.WorkspaceStore.Default());
        }
        base.OnFrameworkInitializationCompleted();
    }
}
