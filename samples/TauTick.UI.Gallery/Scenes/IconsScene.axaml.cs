using Avalonia.Controls;
using Avalonia.Layout;

namespace TauTick.UI.Gallery.Scenes;

public partial class IconsScene : UserControl
{
    public IconsScene()
    {
        InitializeComponent();
        InitializeComponentState();
    }

    private void InitializeComponentState()
    {
        foreach (var (name, label) in new (string, string)[]
        {
            ("Plus", "Add"), ("FolderOpen", "Open"), ("RotateCcw", "Reset"), ("Calendar", "Calendar"),
            ("Play", "Play"), ("Pause", "Pause"), ("SkipForward", "Step"), ("Square", "Stop"),
            ("Clock", "Position"), ("Pin", "Inspect"), ("Undo2", "Overview"), ("Ellipsis", "More"),
            ("Columns2", "Split"), ("ChartCandlestick", "Chart"), ("SlidersHorizontal", "Settings"),
            ("Monitor", "Wide"), ("Smartphone", "Compact")
        })
            Actions.Children.Add(Sample(new VectorIcon("Lucide" + name), label));
        foreach (var (name, label) in new (string, string)[]
        {
            ("Range", "Range"), ("Notice", "Status"), ("MoveUp", "Move up"),
            ("MoveDown", "Move down"), ("Search", "Search"), ("Expand", "Expand")
        })
            Actions.Children.Add(Sample(new VectorIcon("Tau" + name), label));
        foreach (var label in new[] { "Minimize", "Maximize", "Restore", "Close" })
            Captions.Children.Add(Sample(new VectorIcon("Caption" + label) { Classes = { "caption" } }, label));
    }

    private static StackPanel Sample(VectorIcon icon, string label) => new()
    {
        Width = 80, Spacing = 8, Margin = new(0, 6),
        Children = { icon, new TextBlock { Classes = { "tauCaption" }, Text = label, HorizontalAlignment = HorizontalAlignment.Center } }
    };
}
