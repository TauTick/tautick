using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace TauTick.UI;

/// <summary>A decorative stroked glyph on a fixed grid. Name the action on its owning control.</summary>
public sealed class VectorIcon : TemplatedControl
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<VectorIcon, Geometry?>(nameof(Data));

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    public VectorIcon() { }

    public VectorIcon(string resource) => Bind(DataProperty, this.GetResourceObservable(resource));
}
