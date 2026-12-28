using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace TauTick.UI;

/// <summary>Optional presentation layer loaded after the base TauTick theme.</summary>
public sealed class FluentDesign : Styles
{
    public FluentDesign() => AvaloniaXamlLoader.Load(this);
}
