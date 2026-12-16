using Avalonia.Controls;

namespace TauTick.UI;

public partial class WidgetChooser : UserControl
{
    public event Action? ChartRequested;

    public WidgetChooser() { InitializeComponent(); InitializeComponentState(); }

    private void InitializeComponentState() =>
        this.FindControl<MenuItem>("ChooseChart")!.Click += (_, _) => ChartRequested?.Invoke();
}
