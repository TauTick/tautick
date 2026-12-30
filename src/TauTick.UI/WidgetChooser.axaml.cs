using Avalonia;
using Avalonia.Controls;

namespace TauTick.UI;

public partial class WidgetChooser : UserControl
{
    public static readonly StyledProperty<bool> CanCloseProperty = AvaloniaProperty.Register<WidgetChooser, bool>(nameof(CanClose));
    public bool CanClose { get => GetValue(CanCloseProperty); set => SetValue(CanCloseProperty, value); }
    public event Action? ChartRequested;
    public event Action? CloseRequested;

    public WidgetChooser() { InitializeComponent(); InitializeComponentState(); }

    private void InitializeComponentState()
    {
        this.FindControl<MenuItem>("ChooseChart")!.Click += (_, _) => ChartRequested?.Invoke();
        this.FindControl<Button>("ClosePane")!.Click += (_, _) => CloseRequested?.Invoke();
    }
}
