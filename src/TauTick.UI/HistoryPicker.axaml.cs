using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;

namespace TauTick.UI;

public sealed record DayLabel(string Badge, string Detail);
public sealed record SourceChoice(string Key, string Label)
{
    public override string ToString() => Label;
}
public sealed record SourcePrompt(DateOnly Day, IReadOnlyList<SourceChoice> Choices);
public sealed record PickerPreview(string Message, bool CanOpen, IReadOnlyList<SourcePrompt> Prompts);
public sealed record PickerDates(DateOnly First, DateOnly Last, string Year, string Timeframe,
    IReadOnlyDictionary<DateOnly, string> Choices);
public sealed record PickerContract(string Symbol, string Label, bool NeedsYear, DateOnly Initial,
    Func<DateOnly, DayLabel?> Describe, Func<PickerDates, PickerPreview> Preview)
{
    public override string ToString() => Label;
}

/// <summary>Presentation only. Both hosts supply labels, available choices and validation.</summary>
public partial class HistoryPicker : UserControl
{
    private IReadOnlyList<PickerContract> contracts = [];
    private IReadOnlyList<string> widths = [];
    private string? initialWidth;
    private readonly Dictionary<DateOnly, string> choices = [];
    private DateOnly cursor, first, last;
    private DateOnly? anchor;
    private PickerContract? Selected => Contract.SelectedItem as PickerContract;
    private PickerDates Dates => new(first, last, Year.Text ?? "", (string)WidthChoice.SelectedItem!, choices);
    public event Action? FoldersRequested, Canceled;
    public event Action<PickerContract, PickerDates>? OpenRequested;

    public HistoryPicker() { InitializeComponent(); InitializeComponentState(); }

    private void InitializeComponentState()
    {
        Folders.Click += (_, _) => FoldersRequested?.Invoke();
        Cancel.Click += (_, _) => Canceled?.Invoke();
        Open.Click += (_, _) =>
        {
            if (Open.IsEnabled && Selected is { } contract) OpenRequested?.Invoke(contract, Dates);
        };
        Filter.TextChanged += (_, _) => FilterContracts();
        Contract.SelectionChanged += (_, _) => ChangeContract();
        Year.TextChanged += (_, _) => UpdatePreview();
        WidthChoice.SelectionChanged += (_, _) => UpdatePreview();
        Range.IsCheckedChanged += (_, _) =>
        {
            anchor = null;
            first = last = cursor;
            RefreshDates();
        };
        Previous.Click += (_, _) => Move(cursor.AddMonths(-1), false);
        Next.Click += (_, _) => Move(cursor.AddMonths(1), false);
        for (int i = 0; i < 42; i++)
        {
            var button = new Button { Classes = { "tau", "recordingDay" }, Height = 42,
                Content = new TextBlock { TextAlignment = TextAlignment.Center } };
            Grid.SetColumn(button, i % 7);
            Grid.SetRow(button, i / 7);
            button.Click += (_, _) => SelectDay((DateOnly)button.Tag!);
            button.KeyDown += Navigate;
            button.GotFocus += (_, _) =>
            {
                if (button.Tag is DateOnly day) { cursor = day; ShowDetail(); }
            };
            Days.Children.Add(button);
        }
        if (initialWidth != null) ShowContracts(contracts, widths, initialWidth);
    }

    // Keep filter input and Cancel live, but never offer the previous catalog during a refresh.
    public void BeginRefresh()
    {
        Folders.IsEnabled = Contract.IsEnabled = WidthChoice.IsEnabled = false;
        Contract.ItemsSource = null;
        Empty.Text = "Reading the saved catalog…";
        Empty.IsVisible = true;
        Calendar.IsVisible = Open.IsEnabled = false;
        Summary.Text = "";
    }

    public void ShowContracts(IReadOnlyList<PickerContract> items, IReadOnlyList<string> timeframes, string timeframe)
    {
        contracts = items;
        widths = timeframes;
        initialWidth = timeframe;
        Folders.IsEnabled = Contract.IsEnabled = WidthChoice.IsEnabled = true;
        WidthChoice.ItemsSource = timeframes;
        WidthChoice.SelectedItem = timeframe;
        FilterContracts();
    }

    public void ShowError(string message)
    {
        Empty.Text = message;
        Empty.IsVisible = true;
        Calendar.IsVisible = Open.IsEnabled = false;
    }

    public void FocusFilter() => Filter.Focus();

    private void FilterContracts()
    {
        if (!Contract.IsEnabled) return;
        var filtered = contracts.Where(c => c.Symbol.Contains(Filter.Text?.Trim() ?? "",
            StringComparison.OrdinalIgnoreCase)).ToArray();
        Contract.ItemsSource = filtered;
        Contract.SelectedItem = filtered.FirstOrDefault();
        if (filtered.Length == 0) ChangeContract();
    }

    private void ChangeContract()
    {
        choices.Clear();
        anchor = null;
        Year.Text = null;
        Summary.Text = "";
        Empty.IsVisible = Selected == null;
        Calendar.IsVisible = Selected != null;
        Open.IsEnabled = false;
        if (Selected is not { } item)
        {
            Empty.Text = contracts.Count == 0
                ? "No daily MBO contracts in the catalog. Add a folder or rescan to find recordings."
                : "No symbols match. Clear the filter, add a folder or rescan.";
            return;
        }
        YearRow.IsVisible = item.NeedsYear;
        first = last = cursor = item.Initial;
        RefreshDates();
    }

    private void Navigate(object? sender, KeyEventArgs e)
    {
        DateOnly? day = e.Key switch
        {
            Key.Left => cursor.AddDays(-1), Key.Right => cursor.AddDays(1),
            Key.Up => cursor.AddDays(-7), Key.Down => cursor.AddDays(7),
            Key.PageUp => cursor.AddMonths(-1), Key.PageDown => cursor.AddMonths(1),
            _ => null
        };
        if (day == null) return;
        e.Handled = true;
        Move(day.Value, true);
    }

    private void Move(DateOnly day, bool focus)
    {
        if (day.Year is < 1970 or > 2554) return;
        cursor = day;
        RenderMonth();
        if (focus)
        {
            var target = Days.Children.Single(c => c.Tag is DateOnly d && d == cursor);
            target.Focus(NavigationMethod.Directional);
            target.BringIntoView();
        }
    }

    private void SelectDay(DateOnly day)
    {
        cursor = day;
        if (Range.IsChecked == true && anchor is { } start)
        {
            (first, last) = day < start ? (day, start) : (start, day);
            anchor = null;
        }
        else
        {
            first = last = day;
            anchor = Range.IsChecked == true ? day : null;
        }
        RefreshDates();
    }

    private void RefreshDates()
    {
        if (Selected == null) return;
        RenderMonth();
        UpdatePreview(rebuild: true);
    }

    private void ShowDetail()
    {
        Detail.Text = $"{cursor:yyyy-MM-dd} UTC · {Selected?.Describe(cursor)?.Detail ?? "No recording"}";
    }

    private void RenderMonth()
    {
        var start = new DateOnly(cursor.Year, cursor.Month, 1);
        Month.Text = start.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        int offset = ((int)start.DayOfWeek + 6) % 7;
        for (int i = 0; i < Days.Children.Count; i++)
        {
            var day = start.AddDays(i - offset);
            var button = (Button)Days.Children[i];
            button.IsVisible = day.Month == cursor.Month;
            button.Tag = button.IsVisible ? day : null;
            if (!button.IsVisible)
            {
                AutomationProperties.SetAutomationId(button, "");
                continue;
            }
            bool selected = day >= first && day <= last;
            button.Classes.Set("selected", selected);
            button.IsTabStop = day == cursor;
            var label = Selected!.Describe(day);
            ((TextBlock)button.Content!).Text = $"{day.Day}\n{label?.Badge ?? "–"}";
            AutomationProperties.SetAutomationId(button, $"Date-{day:yyyy-MM-dd}");
            AutomationProperties.SetName(button, $"{day:yyyy-MM-dd} UTC recording day, " +
                (selected ? "selected, " : "") + (label?.Detail ?? "no recording"));
        }
        ShowDetail();
    }

    private void UpdatePreview(bool rebuild = false)
    {
        if (Selected == null || WidthChoice.SelectedItem == null) return;
        var preview = Selected.Preview(Dates);
        Summary.Text = preview.Message + (anchor != null ? "\nSelect the other endpoint, including across months." : "");
        Open.IsEnabled = preview.CanOpen && anchor == null;
        if (!rebuild) return;
        Sources.Children.Clear();
        foreach (var prompt in preview.Prompts)
        {
            var heading = $"Source for {prompt.Day:yyyy-MM-dd} UTC";
            Sources.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeight.SemiBold });
            var box = new ComboBox { ItemsSource = prompt.Choices,
                ItemTemplate = new FuncDataTemplate<SourceChoice>((choice, _) =>
                    new TextBlock { Text = choice?.Label ?? "Choose one recording or omit this day", TextWrapping = TextWrapping.Wrap, MaxWidth = 310 }),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            AutomationProperties.SetName(box, heading);
            AutomationProperties.SetAutomationId(box, $"Source-{prompt.Day:yyyy-MM-dd}");
            if (choices.TryGetValue(prompt.Day, out var key))
                box.SelectedItem = prompt.Choices.SingleOrDefault(c => c.Key == key);
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is not SourceChoice choice) return;
                choices[prompt.Day] = choice.Key;
                UpdatePreview();
            };
            Sources.Children.Add(box);
        }
    }
}
