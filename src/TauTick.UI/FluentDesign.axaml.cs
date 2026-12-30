using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;

namespace TauTick.UI;

/// <summary>Shared palette, typography and interaction styles loaded after the base TauTick theme.</summary>
public sealed class FluentDesign : Styles
{
    public FluentDesign() => AvaloniaXamlLoader.Load(this);

    // Hosts supply their Dock thumb type and its layout thickness property.
    public static Style PaneSplitter<T>(StyledProperty<double> thickness) where T : Thumb =>
        new(s => s.OfType<T>())
        {
            Setters =
            {
                new Setter(thickness, 1d),
                new Setter(StyledElement.ThemeProperty, new DynamicResourceExtension("TauPaneSplitter"))
            }
        };

    public static ThemeVariant Palette(string? preference) => preference?.Trim().ToLowerInvariant() switch
    {
        "light" => ThemeVariant.Light,
        "dark" => ThemeVariant.Dark,
        _ => ThemeVariant.Default
    };
}
