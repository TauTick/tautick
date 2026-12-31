using Avalonia.Styling;
using TauTick.UI;

namespace TauTick.Desktop;

internal sealed class AppearancePreference(string root)
{
    private readonly string _path = Path.Combine(root, "appearance.txt");

    internal ThemeVariant Load(string? launchOverride)
    {
        var variant = FluentDesign.Palette(launchOverride);
        if (variant != ThemeVariant.Default) return variant;

        try
        {
            var file = new FileInfo(_path);
            return file.Exists && file.Length <= 64
                ? FluentDesign.Palette(File.ReadAllText(_path))
                : ThemeVariant.Default;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ThemeVariant.Default;
        }
    }

    internal void Save(ThemeVariant variant)
    {
        Directory.CreateDirectory(root);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, variant == ThemeVariant.Dark ? "dark" : "light");
            File.Move(temporary, _path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
