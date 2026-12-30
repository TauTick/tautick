using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;

namespace TauTick.UI;

public partial class RecordingMonth : UserControl
{
    internal event Action<DateOnly>? Navigate;
    internal event Action<DateOnly>? Select;
    internal IEnumerable<Button> Buttons => Days.Children.Cast<Button>();
    private DateOnly start;

    public RecordingMonth()
    {
        InitializeComponent();
        InitializeComponentState();
    }

    private void InitializeComponentState()
    {
        Month.ItemsSource = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames.Take(12).ToArray();
        Year.ItemsSource = Enumerable.Range(1970, 2554 - 1970 + 1).ToArray();
        Previous.Click += (_, _) => Navigate?.Invoke(start.AddMonths(-1));
        Next.Click += (_, _) => Navigate?.Invoke(start.AddMonths(1));
        Go.Click += (_, _) =>
        {
            Heading.Flyout!.Hide();
            Navigate?.Invoke(new((int)Year.SelectedItem!, Month.SelectedIndex + 1, 1));
        };
        Heading.Flyout!.Opened += (_, _) =>
        {
            Month.SelectedIndex = start.Month - 1;
            Year.SelectedItem = start.Year;
        };
        for (int i = 0; i < 42; i++)
        {
            var button = new Button { Classes = { "recordingDay" } };
            Grid.SetColumn(button, i % 7);
            Grid.SetRow(button, i / 7);
            button.Click += (_, _) => Select?.Invoke((DateOnly)button.Tag!);
            // The picker coordinates pointer and keyboard detail across both grids.
            ToolTip.SetServiceEnabled(button, false);
            ToolTip.SetPlacement(button, PlacementMode.Bottom);
            Days.Children.Add(button);
        }
    }

    internal void Render(DateOnly month, bool right, PickerContract item)
    {
        start = month;
        Caption.Text = month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        AutomationProperties.SetAutomationId(Heading, right ? "SecondMonth" : "FirstMonth");
        AutomationProperties.SetName(Heading, Caption.Text);
        Previous.IsVisible = !right;
        Next.IsVisible = right;
        Previous.IsEnabled = month > new DateOnly(1970, 1, 1);
        Next.IsEnabled = month < new DateOnly(2554, 12, 1);
        AutomationProperties.SetAutomationId(right ? Next : Previous, right ? "NextMonth" : "PreviousMonth");
        int offset = ((int)month.DayOfWeek + 6) % 7;
        int i = 0;
        foreach (var button in Buttons)
        {
            var day = month.AddDays(i++ - offset);
            button.IsVisible = day.Month == month.Month;
            button.Tag = button.IsVisible ? day : null;
            if (!button.IsVisible)
            {
                AutomationProperties.SetAutomationId(button, "");
                continue;
            }
            var label = item.Describe(day);
            button.Content = day.Day.ToString(CultureInfo.InvariantCulture);
            button.Classes.Set("recorded", label != null && label.Mark != DayMark.None);
            button.Classes.Set("partial", label?.Mark == DayMark.Partial);
            button.Classes.Set("unchecked", label?.Mark == DayMark.Unchecked);
            AutomationProperties.SetAutomationId(button, $"Date-{day:yyyy-MM-dd}");
            ToolTip.SetTip(button, new TextBlock { Text = $"{day:yyyy-MM-dd} UTC · {label?.Detail ?? "Unavailable"}",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 390 });
        }
    }
}
