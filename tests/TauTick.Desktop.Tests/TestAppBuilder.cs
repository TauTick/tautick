using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(TauTick.Desktop.Tests.TestAppBuilder))]

namespace TauTick.Desktop.Tests;

public static class TestAppBuilder
{
    static TestAppBuilder()
    {
        var profile = Directory.CreateTempSubdirectory("tautick-desktop-");
        DesktopStorage.Root = profile.FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { profile.Delete(true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* A worker can still own a file on exit. */ }
        };
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
