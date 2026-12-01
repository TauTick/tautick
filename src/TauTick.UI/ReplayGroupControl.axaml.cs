using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace TauTick.UI;

public sealed record ReplayGroupChoice(Guid? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Presentation only; the host owns membership, validation and replay.</summary>
public partial class ReplayGroupControl : UserControl
{
    private bool updating;
    public event Action? CreateRequested, LeaveRequested, StepRequested;
    public event Action<Guid>? JoinRequested;
    public event Action<string>? SeekRequested;
    public ReplayGroupControl() { InitializeComponent(); InitializeComponentState(); }
    private void InitializeComponentState()
    {
        this.FindControl<Button>("Create")!.Click += (_, _) => CreateRequested?.Invoke();
        this.FindControl<Button>("Leave")!.Click += (_, _) => LeaveRequested?.Invoke();
        this.FindControl<Button>("Step")!.Click += (_, _) => StepRequested?.Invoke();
        this.FindControl<Button>("Seek")!.Click += (_, _) => SeekRequested?.Invoke(this.FindControl<TextBox>("Position")!.Text ?? "");
        this.FindControl<ComboBox>("Membership")!.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            if (this.FindControl<ComboBox>("Membership")!.SelectedItem is ReplayGroupChoice { Id: { } id }) JoinRequested?.Invoke(id);
            else LeaveRequested?.Invoke();
        };
    }
    public void ShowGroups(IReadOnlyList<ReplayGroupChoice> groups, Guid? selected, bool canReplay, bool preparing,
        bool canStep = true, bool canChangeMembership = true)
    {
        updating = true;
        try
        {
            var combo = this.FindControl<ComboBox>("Membership")!;
            var choices = new[] { new ReplayGroupChoice(null, "Independent") }.Concat(groups).ToArray();
            if (combo.ItemsSource is not ReplayGroupChoice[] old || !old.SequenceEqual(choices)) combo.ItemsSource = choices;
            combo.SelectedItem = ((IEnumerable<ReplayGroupChoice>)combo.ItemsSource!).FirstOrDefault(c => c.Id == selected);
            combo.IsEnabled = !preparing && canChangeMembership;
            this.FindControl<Button>("Create")!.IsEnabled = selected is null && combo.IsEnabled;
            this.FindControl<Button>("Leave")!.IsEnabled = selected is not null && combo.IsEnabled;
            this.FindControl<Button>("Step")!.IsEnabled = canReplay && canStep && !preparing;
            this.FindControl<Button>("Seek")!.IsEnabled = canReplay;
        }
        finally { updating = false; }
    }
}
