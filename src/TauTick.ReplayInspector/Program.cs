using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent2;

namespace TauTick.ReplayInspector;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => AppBuilder.Configure<InspectorApp>().UsePlatformDetect()
        .WithInterFont().LogToTrace().StartWithClassicDesktopLifetime(args);
}

public sealed class InspectorApp : Application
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
            desktop.MainWindow = new InspectorWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
