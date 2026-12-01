using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;

namespace TauTick.UI;

public sealed record ReplayPriceChoice(string Label, Action Inspect)
{
    public override string ToString() => Label;
}

public partial class ReplayPriceControl : UserControl
{
    private readonly ObservableCollection<ReplayPriceChoice> items = [];
    private IReadOnlyList<ReplayPriceChoice>? displayed;
    private string? shownPrice;
    private bool updating;
    public event Action<string>? PinRequested;
    public event Action? PickRequested, ClearRequested;

    public ReplayPriceControl() { InitializeComponent(); InitializeComponentState(); }

    private void InitializeComponentState()
    {
        var entry = this.FindControl<TextBox>("Entry")!;
        entry.TextChanged += (_, _) => ShowError(null);
        entry.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; PinRequested?.Invoke(entry.Text ?? ""); }
        };
        this.FindControl<Button>("Pin")!.Click += (_, _) => PinRequested?.Invoke(entry.Text ?? "");
        this.FindControl<Button>("Pick")!.Click += (_, _) => PickRequested?.Invoke();
        this.FindControl<Button>("Clear")!.Click += (_, _) => ClearRequested?.Invoke();
        var history = this.FindControl<ComboBox>("History")!;
        history.ItemsSource = items;
        history.SelectionChanged += (_, _) =>
        {
            if (updating || history.SelectedItem is not ReplayPriceChoice selected) return;
            history.SelectedIndex = -1;
            selected.Inspect();
        };
    }

    public void ShowError(string? error)
    {
        var label = this.FindControl<TextBlock>("Error")!;
        label.Text = error;
        label.IsVisible = error is not null;
    }

    public void Show(bool canPin, bool picking, string? price, string readout, string historyLabel,
        IReadOnlyList<ReplayPriceChoice> rows)
    {
        var history = this.FindControl<ComboBox>("History")!;
        if (shownPrice != price)
        {
            shownPrice = price;
            this.FindControl<TextBox>("Entry")!.Text = price;
            ShowError(null);
            history.IsDropDownOpen = false;
        }
        this.FindControl<StackPanel>("PriceActions")!.IsVisible = canPin || price is not null;
        this.FindControl<TextBox>("Entry")!.IsEnabled = canPin;
        this.FindControl<Button>("Pick")!.IsEnabled = this.FindControl<Button>("Pin")!.IsEnabled = canPin;
        this.FindControl<Button>("Clear")!.IsEnabled = price is not null;
        this.FindControl<Button>("Pick")!.Content = picking ? "Cancel pick" : "Pick on chart";
        this.FindControl<TextBlock>("Readout")!.Text = readout;
        if (rows.Count == 0) history.IsDropDownOpen = false;
        if (!ReferenceEquals(displayed, rows)) UpdateRows(rows);
        history.PlaceholderText = historyLabel;
        history.IsEnabled = rows.Count != 0;
        history.IsVisible = canPin && price is not null;
    }

    // Keep surviving item containers when the live window advances, including while
    // the selector is open. Collection maintenance must never issue a seek.
    private void UpdateRows(IReadOnlyList<ReplayPriceChoice> rows)
    {
        updating = true;
        try
        {
            int overlap = rows.Count == 0 ? -1 : items.IndexOf(rows[0]);
            if (overlap < 0) items.Clear();
            else for (int i = 0; i < overlap; ++i) items.RemoveAt(0);
            for (int i = 0; i < rows.Count; ++i)
            {
                if (i == items.Count) items.Add(rows[i]);
                else if (!ReferenceEquals(items[i], rows[i])) items[i] = rows[i];
            }
            while (items.Count > rows.Count) items.RemoveAt(items.Count - 1);
            displayed = rows;
        }
        finally { updating = false; }
    }
}
