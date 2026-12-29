using Avalonia.Controls;
using TauTick.SyntheticData;

namespace TauTick.UI.Gallery.Scenes;

public partial class NavigationScene : UserControl
{
    public NavigationScene()
    {
        InitializeComponent();
        InitializeComponentState();
    }

    private void InitializeComponentState() =>
        Chooser.ChartRequested += () =>
        {
            Chart.SetDataset(SyntheticBars.Create("gallery-synthetic-fixture"));
            Chooser.IsVisible = false;
            Chart.IsVisible = true;
            Chart.Focus();
        };
}
