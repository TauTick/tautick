using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace TauTick.UI;

public enum DayMark { None, Available, Partial, Unchecked }
public sealed record DayLabel(DayMark Mark, string Detail);
public sealed record SourceChoice(string Key, string Label)
{
    public override string ToString() => Label;
}
public sealed record SourcePrompt(DateOnly Day, IReadOnlyList<SourceChoice> Choices);
public sealed record PickerPreview(string Message, bool CanOpen, IReadOnlyList<SourcePrompt> Prompts,
    string? Expiry = null, bool ConfirmYear = false);
public sealed record PickerDates(DateOnly First, DateOnly Last, string Year, string Timeframe,
    IReadOnlyDictionary<DateOnly, string> Choices);
public sealed record PickerContract(string Symbol, string? Name, string Label, DateOnly Initial,
    Func<DateOnly, DayLabel?> Describe, Func<PickerDates, PickerPreview> Preview, PickerDates? Saved = null,
    string? SourceLabel = null)
{
    public override string ToString() => Label;
}

/// <summary>Presentation only. Both hosts supply labels, available choices and validation.</summary>
public partial class HistoryPicker : UserControl
{
    private IReadOnlyList<PickerContract> contracts = [];
    private IReadOnlyList<string> widths = [];
    private string? initialWidth;
    private string? sourceWarning;
    private readonly Dictionary<DateOnly, string> choices = [];
    private DateOnly cursor, first, last, anchor, visible;
    private IPointer? dragging;
    private Point? lastPointer;
    private Button? detailDay;
    private IDisposable? hoverDelay;
    private bool writing, invalid;
    private PickerContract? Selected => Contract.SelectedItem as PickerContract;
    private PickerDates Dates => new(first, last, Year.Text ?? "", (string)WidthChoice.SelectedItem!, choices);
    private IEnumerable<Button> Buttons => LeftMonth.Buttons.Concat(RightMonth.Buttons);
    public event Action? FoldersRequested, Canceled;
    public event Action<PickerContract, PickerDates>? OpenRequested;

    public HistoryPicker()
    {
        InitializeComponent();
        InitializeComponentState();
        SizeChanged += (_, _) => ArrangePicker();
    }

    private void InitializeComponentState()
    {
        Folders.Click += (_, _) => FoldersRequested?.Invoke();
        Cancel.Click += (_, _) => Canceled?.Invoke();
        Dismiss.Click += (_, _) => Canceled?.Invoke();
        Open.Click += (_, _) =>
        {
            if (Open.IsEnabled && Selected is { } contract) OpenRequested?.Invoke(contract, Dates);
        };
        Filter.TextChanging += (_, _) => { if (!writing) FilterContracts(); };
        Filter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && Contract.ItemCount > 0)
            {
                Contract.Focus(NavigationMethod.Directional);
                Contract.IsDropDownOpen = true;
                e.Handled = true;
            }
            if (e.Key == Key.Enter && Selected != null) { FinishSearch(); FocusDay(); e.Handled = true; }
        };
        Contract.DropDownClosed += (_, _) => FinishSearch();
        Contract.SelectionChanged += (_, _) => { if (!writing) ChangeContract(); };
        Year.TextChanging += (_, _) => { if (!writing) UpdatePreview(); };
        WidthChoice.ItemTemplate = new FuncDataTemplate<string>((width, _) => new TextBlock
        {
            Text = width?.Length > 1 ? width[1..] + (width[0] == 'M' ? " min" : " h") : width,
            FontWeight = FontWeight.SemiBold
        });
        WidthChoice.SelectionChanged += (_, _) => { if (!writing) UpdatePreview(); };
        From.TextChanging += (_, _) => EditDate(true);
        Until.TextChanging += (_, _) => EditDate(false);
        LeftMonth.Navigate += day => Page(day);
        RightMonth.Navigate += day => Page(day.AddMonths(-1));
        foreach (var panel in new[] { LeftMonth, RightMonth })
            panel.Select += day => SelectDay(day, false);
        Months.GotFocus += (_, e) =>
        {
            if (DayButton(e.Source as Visual) is not { Tag: DateOnly day } button) return;
            cursor = day;
            ShowDetail(e.NavigationMethod == NavigationMethod.Pointer ? null : button);
        };
        Months.LostFocus += (_, _) => ShowDetail(null);
        Months.PointerExited += (_, _) =>
        {
            lastPointer = null;
            ShowDetail(null);
        };
        Months.DetachedFromVisualTree += (_, _) => ShowDetail(null);
        Months.AddHandler(KeyDownEvent, Navigate, RoutingStrategies.Tunnel);
        Months.AddHandler(PointerPressedEvent, StartDrag, RoutingStrategies.Tunnel);
        Months.PointerMoved += (_, e) =>
        {
            var position = e.GetPosition(Months);
            // Opening a tooltip on Windows can send another move without any pointer input.
            if (dragging == null && position != lastPointer)
                ShowDetail(DayButton(e.Source as Visual), hover: true);
            else if (e.Pointer == dragging && Months.InputHitTest(position) is Visual hit &&
                DayButton(hit)?.Tag is DateOnly day && day != cursor) SelectDay(day, true);
            lastPointer = position;
        };
        Months.PointerReleased += (_, e) =>
        {
            if (dragging != e.Pointer) return;
            e.Pointer.Capture(null);
            Buttons.FirstOrDefault(b => b.Tag is DateOnly day && day == cursor)?.Focus(NavigationMethod.Pointer);
            e.Handled = true;
        };
        Months.PointerCaptureLost += (_, _) => dragging = null;
        ArrangePicker();
        if (initialWidth != null) ShowContracts(contracts, widths, initialWidth, warning: sourceWarning);
    }

    private void ArrangePicker()
    {
        bool narrow = Bounds.Width < 640;
        Divider.IsVisible = !narrow;
        Grid.SetColumnSpan(LeftMonth, narrow ? 3 : 1);
        Grid.SetColumn(RightMonth, narrow ? 0 : 2);
        Grid.SetColumnSpan(RightMonth, narrow ? 3 : 1);
        Grid.SetRow(RightMonth, narrow ? 2 : 0);
        RightMonth.Margin = narrow ? new Thickness(0, 12, 0, 0) : default;
        bool wrap = Bounds.Width < 560;
        Grid.SetColumnSpan(DatesRow, wrap ? 2 : 1);
        Grid.SetRow(Actions, wrap ? 1 : 0);
    }

    public void BeginRefresh()
    {
        sourceWarning = null;
        Folders.IsEnabled = Contract.IsEnabled = WidthChoice.IsEnabled = false;
        Contract.ItemsSource = null;
        ShowError("Reading the saved catalog…");
    }

    public void ShowContracts(IReadOnlyList<PickerContract> items, IReadOnlyList<string> timeframes, string timeframe,
        PickerContract? preferred = null, string? warning = null)
    {
        contracts = items;
        sourceWarning = warning;
        widths = timeframes;
        initialWidth = timeframe;
        Folders.IsEnabled = Contract.IsEnabled = WidthChoice.IsEnabled = true;
        WidthChoice.ItemsSource = timeframes;
        WidthChoice.SelectedItem = timeframe;
        if (preferred != null)
        {
            writing = true;
            Filter.Text = "";
            writing = false;
        }
        FilterContracts(preferred ?? items.FirstOrDefault(c => c.Saved != null));
    }

    public void ShowError(string message)
    {
        ShowDetail(null);
        // A later preview (for example a timeframe change) must have no hidden choice to reopen.
        writing = true;
        Contract.SelectedItem = null;
        writing = false;
        Empty.Text = message;
        Empty.IsVisible = true;
        DatesRow.IsVisible = Calendar.IsVisible = Open.IsEnabled = false;
        Expiry.Text = "";
        ShowSummary(null);
        SelectionLabel.IsVisible = false;
        Filter.PlaceholderText = "Symbol or name";
    }

    public void FocusFilter() => Filter.Focus();

    private void ShowSummary(string? message)
    {
        Summary.Text = sourceWarning == null ? message : string.IsNullOrEmpty(message) ? sourceWarning
            : $"{message}\n{sourceWarning}";
        Summary.IsVisible = !string.IsNullOrEmpty(Summary.Text);
    }

    private void FinishSearch()
    {
        if (Selected == null || string.IsNullOrEmpty(Filter.Text)) return;
        writing = true;
        Filter.Text = "";
        writing = false;
        FilterContracts(Selected);
    }

    private void FilterContracts(PickerContract? preferred = null)
    {
        if (!Contract.IsEnabled) return;
        string search = Filter.Text?.Trim() ?? "";
        var filtered = contracts.Where(c => c.Symbol.Contains(search, StringComparison.OrdinalIgnoreCase) ||
            c.Name?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)
            .OrderByDescending(c => c.Symbol.Equals(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        var previous = Selected;
        writing = true;
        Contract.ItemsSource = filtered;
        var firstMatch = filtered.FirstOrDefault();
        Contract.SelectedItem = search.Length == 0 && preferred != null && filtered.Contains(preferred) ? preferred
            : firstMatch?.SourceLabel == null ? firstMatch : null;
        writing = false;
        // Rebuilding the list when search finishes need not change the instrument.
        if (Calendar.IsVisible && previous != null && ReferenceEquals(previous, Selected))
        {
            SelectionLabel.IsVisible = string.IsNullOrEmpty(Filter.Text);
            UpdatePreview();
        }
        else ChangeContract();
    }

    private void ChangeContract()
    {
        choices.Clear();
        if (Selected is not { } item)
        {
            ShowError(contracts.Count == 0 && sourceWarning == null
                ? "No data yet. Use Data Library to add a folder, import a file or generate synthetic data."
                : Contract.Items.FirstOrDefault() is PickerContract match
                    ? $"Multiple sources match {match.Symbol}. Choose a source from the instrument list."
                    : "No matching instruments.");
            return;
        }
        Filter.PlaceholderText = "";
        Code.Text = item.Symbol;
        Friendly.Text = item.Name;
        SelectionLabel.IsVisible = string.IsNullOrEmpty(Filter.Text);
        Empty.IsVisible = false;
        DatesRow.IsVisible = Calendar.IsVisible = true;
        first = cursor = anchor = item.Saved?.First ?? item.Initial;
        last = item.Saved?.Last ?? first;
        if (item.Saved != null)
        {
            writing = true;
            WidthChoice.SelectedItem = item.Saved.Timeframe;
            writing = false;
            foreach (var pair in item.Saved.Choices) choices.Add(pair.Key, pair.Value);
        }
        Page(first);
        RefreshDates();
    }

    private static Button? DayButton(Visual? hit) =>
        hit?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault(b => b.Tag is DateOnly);

    private void ShowDetail(Button? day, bool hover = false)
    {
        if (hover && detailDay == day) return;
        hoverDelay?.Dispose();
        hoverDelay = null;
        if (detailDay != null && detailDay != day) ToolTip.SetIsOpen(detailDay, false);
        detailDay = day;
        if (day == null) return;
        if (hover)
            hoverDelay = DispatcherTimer.RunOnce(() => ToolTip.SetIsOpen(day, true),
                TimeSpan.FromMilliseconds(ToolTip.GetShowDelay(day)));
        else ToolTip.SetIsOpen(day, true);
    }

    private void StartDrag(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Months).Properties.IsLeftButtonPressed ||
            DayButton(e.Source as Visual) is not { Tag: DateOnly day } button) return;
        e.Handled = true;
        ShowDetail(null);
        button.Focus(NavigationMethod.Pointer);
        e.Pointer.Capture(Months);
        dragging = e.Pointer;
        SelectDay(day, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    private void Navigate(object? sender, KeyEventArgs e)
    {
        if (DayButton(e.Source as Visual)?.Tag is not DateOnly current) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            SelectDay(current, shift);
            return;
        }
        DateOnly? day = e.Key switch
        {
            Key.Left => current.AddDays(-1), Key.Right => current.AddDays(1),
            Key.Up => current.AddDays(-7), Key.Down => current.AddDays(7),
            Key.PageUp => current.AddMonths(-1), Key.PageDown => current.AddMonths(1),
            _ => null
        };
        if (day == null || day.Value.Year is < 1970 or > 2554) return;
        e.Handled = true;
        cursor = day.Value;
        EnsureVisible(cursor);
        if (shift) SelectDay(cursor, true);
        else Highlight();
        FocusDay();
    }

    private void FocusDay()
    {
        var target = Buttons.Single(b => b.Tag is DateOnly d && d == cursor);
        if (target.IsFocused) ShowDetail(target);
        else target.Focus(NavigationMethod.Directional);
        target.BringIntoView();
    }

    private void EnsureVisible(DateOnly day)
    {
        if (day < visible) Page(day);
        else if (day >= visible.AddMonths(2)) Page(day.AddMonths(-1));
    }

    private void Page(DateOnly day)
    {
        if (Selected == null) return;
        ShowDetail(null);
        visible = new(day.Year, day.Month, 1);
        if (visible.Year < 1970) visible = new(1970, 1, 1);
        if (visible > new DateOnly(2554, 11, 1)) visible = new(2554, 11, 1);
        if (cursor < visible || cursor >= visible.AddMonths(2)) cursor = visible;
        LeftMonth.Render(visible, false, Selected);
        RightMonth.Render(visible.AddMonths(1), true, Selected);
        Highlight();
    }

    private void SelectDay(DateOnly day, bool extend)
    {
        if (!extend) anchor = day;
        cursor = day;
        (first, last) = day < anchor ? (day, anchor) : (anchor, day);
        RefreshDates();
    }

    private void EditDate(bool start)
    {
        if (writing || Selected == null) return;
        static bool Parse(string? text, out DateOnly day) =>
            DateOnly.TryParseExact(text, ["d MMM yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out day) && day.Year is >= 1970 and <= 2554;
        if (!Parse(From.Text, out var a) || !Parse(Until.Text, out var b) || a > b)
        {
            invalid = true;
            UpdatePreview();
            return;
        }
        first = anchor = a;
        last = b;
        cursor = start ? first : last;
        EnsureVisible(cursor);
        RefreshDates(writeFields: false);
    }

    private void RefreshDates(bool writeFields = true)
    {
        invalid = false;
        writing = true;
        Year.Text = null;
        if (writeFields)
        {
            From.Text = first.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
            Until.Text = last.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
        }
        writing = false;
        Highlight();
        UpdatePreview(rebuild: true);
    }

    private void Highlight()
    {
        foreach (var button in Buttons)
        {
            if (button.Tag is not DateOnly day) continue;
            bool selected = day >= first && day <= last;
            button.Classes.Set("selected", selected);
            button.Classes.Set("endpoint", day == first || day == last);
            button.IsTabStop = day == cursor;
            AutomationProperties.SetName(button, (selected ? "Selected " : "") + "UTC day · " +
                ((TextBlock)ToolTip.GetTip(button)!).Text);
        }
    }

    private void UpdatePreview(bool rebuild = false)
    {
        if (Selected == null || WidthChoice.SelectedItem == null) return;
        var preview = Selected.Preview(Dates);
        Expiry.Text = (SelectionLabel.IsVisible ? "" : Selected.Symbol + " · ") + preview.Expiry;
        ShowSummary(invalid ? "Enter ordered UTC dates as DD MMM YYYY or YYYY-MM-DD."
            : string.IsNullOrEmpty(preview.Message) ? Selected.SourceLabel : preview.Message);
        Open.IsEnabled = !invalid && preview.CanOpen;
        YearRow.IsVisible = preview.ConfirmYear;
        if (!rebuild) return;
        Sources.Children.Clear();
        foreach (var prompt in preview.Prompts)
        {
            var heading = $"Source for {prompt.Day:yyyy-MM-dd} UTC";
            Sources.Children.Add(new TextBlock { Text = heading, Classes = { "tauLabel" } });
            var box = new ComboBox { ItemsSource = prompt.Choices, PlaceholderText = "Choose a recording or omit this day",
                ItemTemplate = new FuncDataTemplate<SourceChoice>((choice, _) =>
                    new TextBlock { Text = choice?.Label ?? "", TextWrapping = TextWrapping.Wrap, MaxWidth = 310 }),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            AutomationProperties.SetName(box, heading);
            AutomationProperties.SetAutomationId(box, $"Source-{prompt.Day:yyyy-MM-dd}");
            if (choices.TryGetValue(prompt.Day, out var key))
                box.SelectedItem = prompt.Choices.SingleOrDefault(c => c.Key == key);
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is not SourceChoice choice) return;
                choices[prompt.Day] = choice.Key;
                Year.Text = null;
                UpdatePreview();
            };
            Sources.Children.Add(box);
        }
    }
}
