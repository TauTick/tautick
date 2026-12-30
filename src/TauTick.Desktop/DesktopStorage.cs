using TauTick.Adapters.Databento;

namespace TauTick.Desktop;

internal static class DesktopStorage
{
    internal static string Root { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TauTick");

    internal static AppearancePreference Appearance => new(Root);

    internal static LocalMarketData History(string root, Action<HistoryProgress>? progress = null) =>
        new(Path.Combine(root, "history"), progress, folderDatabase: Path.Combine(root, "folders.sqlite"));
}
