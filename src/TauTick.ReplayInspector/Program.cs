using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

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
        Styles.Add(new FluentTheme());
        Styles.Add(new Dock.Avalonia.Themes.Fluent.DockFluentTheme());
        Styles.Add(new UI.Theme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new InspectorWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
