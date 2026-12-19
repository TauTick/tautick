using Avalonia.Controls;

namespace TauTick.UI;

public sealed record ReplayGroupChoice(Guid? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Presentation only; the host owns membership, validation and replay.</summary>
public partial class ReplayGroupControl : UserControl
{
    private bool updating;
    public event Action? CreateRequested, LeaveRequested;
    public event Action<Guid>? JoinRequested;
    public ReplayGroupControl() { InitializeComponent(); InitializeComponentState(); }
    private void InitializeComponentState()
    {
        this.FindControl<Button>("Create")!.Click += (_, _) => CreateRequested?.Invoke();
        this.FindControl<Button>("Leave")!.Click += (_, _) => LeaveRequested?.Invoke();
        this.FindControl<ComboBox>("Membership")!.SelectionChanged += (_, _) =>
        {
            if (updating || this.FindControl<ComboBox>("Membership")!.SelectedItem is not ReplayGroupChoice choice) return;
            if (choice.Id is { } id) JoinRequested?.Invoke(id);
            else LeaveRequested?.Invoke();
        };
    }
    public void ShowGroups(IReadOnlyList<ReplayGroupChoice> groups, Guid? selected, bool canChangeMembership, string? hint = null)
    {
        updating = true;
        try
        {
            var explanation = this.FindControl<TextBlock>("Hint")!;
            explanation.Text = hint;
            explanation.IsVisible = hint != null;
            var combo = this.FindControl<ComboBox>("Membership")!;
            var choices = new[] { new ReplayGroupChoice(null, "Independent") }.Concat(groups).ToArray();
            if (combo.ItemsSource is not ReplayGroupChoice[] old || !old.SequenceEqual(choices)) combo.ItemsSource = choices;
            combo.SelectedItem = ((IEnumerable<ReplayGroupChoice>)combo.ItemsSource!).FirstOrDefault(c => c.Id == selected);
            combo.IsEnabled = canChangeMembership;
            this.FindControl<Button>("Create")!.IsEnabled = selected is null && combo.IsEnabled;
            this.FindControl<Button>("Leave")!.IsEnabled = selected is not null && combo.IsEnabled;
        }
        finally { updating = false; }
    }
}
