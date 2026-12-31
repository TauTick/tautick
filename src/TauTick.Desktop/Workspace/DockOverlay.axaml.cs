using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace TauTick.Desktop.Workspace;

internal sealed partial class DockOverlay : UserControl
{
    internal event Action<DockSide?>? Choice;
    internal event Action<DockSide>? Highlight;
    internal bool Choosing => Backdrop.IsVisible;

    public DockOverlay()
    {
        InitializeComponent();
        Wire(TileTop, DockSide.Top);
        Wire(TileBottom, DockSide.Bottom);
        Wire(TileLeft, DockSide.Left);
        Wire(TileRight, DockSide.Right);
        Wire(CancelTile, null);
        Backdrop.PointerPressed += (_, e) =>
        {
            if (e.Source != Backdrop) return;
            e.Handled = true;
            Choice?.Invoke(null);
        };
        SizeChanged += (_, _) =>
        {
            if (Choosing && _side is { } side) Highlight?.Invoke(side);
        };
    }

    private DockSide? _side;
    private void Wire(Button button, DockSide? side)
    {
        // Hover and keyboard navigation select the same button. Moving off
        // the buttons leaves Enter bound to the last previewed choice.
        button.PointerEntered += (_, _) => button.Focus(NavigationMethod.Pointer);
        button.GotFocus += (_, _) =>
        {
            _side = side;
            if (side is { } value) Highlight?.Invoke(value);
            else ShowPreview(null);
        };
        button.Click += (_, _) => Choice?.Invoke(side);
    }

    internal void ShowPreview(Rect? area)
    {
        Preview.IsVisible = area is not null;
        if (area is not { } rect) return;
        Canvas.SetLeft(Preview, rect.X);
        Canvas.SetTop(Preview, rect.Y);
        Preview.Width = rect.Width;
        Preview.Height = rect.Height;
    }

    internal PixelRect SelectorArea()
    {
        // Check for obstructions before showing the centered selector.
        // Measure the actual buttons at the current scale.
        Selector.Measure(Bounds.Size);
        var area = new Rect(Bounds.Size).CenterRect(new Rect(Selector.DesiredSize));
        return new(this.PointToScreen(area.TopLeft), this.PointToScreen(area.BottomRight));
    }

    internal void Choose()
    {
        _side = null;
        Backdrop.IsVisible = IsHitTestVisible = true;
        TileTop.Focus();
    }

    internal void Clear()
    {
        Backdrop.IsVisible = IsHitTestVisible = false;
        ShowPreview(null);
    }
}
