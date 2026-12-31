using Avalonia.Controls;
using Avalonia.Styling;

namespace TauTick.Desktop.Workspace;

internal sealed partial class WorkspaceMenu : Menu
{
    protected override Type StyleKeyOverride => typeof(Menu);

    public WorkspaceMenu()
    {
        InitializeComponent();
        ActualThemeVariantChanged += (_, _) => MarkAppearance();
        MarkAppearance();
    }

    private void MarkAppearance()
    {
        DarkMode.IsChecked = ActualThemeVariant == ThemeVariant.Dark;
        LightMode.IsChecked = !DarkMode.IsChecked;
    }
}
