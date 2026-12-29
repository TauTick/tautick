using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace TauTick.UI;

/// <summary>Shared palette, typography and interaction styles loaded after the base TauTick theme.</summary>
public sealed class FluentDesign : Styles
{
    public FluentDesign() => AvaloniaXamlLoader.Load(this);

    public static ThemeVariant Palette(string? preference) => preference?.Trim().ToLowerInvariant() switch
    {
        "light" => ThemeVariant.Light,
        "dark" => ThemeVariant.Dark,
        _ => ThemeVariant.Default
    };
}
