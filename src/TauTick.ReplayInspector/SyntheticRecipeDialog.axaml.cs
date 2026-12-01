using System.Globalization;
using Avalonia.Controls;
using TauTick.MarketData;

namespace TauTick.ReplayInspector;

internal partial class SyntheticRecipeDialog : Window
{
    public SyntheticRecipeDialog()
    {
        InitializeComponent();
        var today = DateTime.UtcNow;
        StartDate.Text = EndDate.Text = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Month.Text = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        Seed.Text = SyntheticRecipe.DefaultSeed.ToString(CultureInfo.InvariantCulture);
        Period.SelectionChanged += (_, _) =>
        {
            bool custom = Period.SelectedIndex == 2;
            DayFields.IsVisible = Period.SelectedIndex != 1;
            MonthFields.IsVisible = !DayFields.IsVisible;
            EndFields.IsVisible = custom;
            DayLabel.Text = custom ? "First UTC day (YYYY-MM-DD)" : "UTC day (YYYY-MM-DD)";
            Feedback.IsVisible = false;
        };
        Dismiss.Click += (_, _) => Close();
        Generate.Click += (_, _) => Submit();
    }

    private void Submit()
    {
        try
        {
            DateOnly first, last;
            if (Period.SelectedIndex == 1)
            {
                if (!TryDate(Month.Text?.Trim() + "-01", out first))
                    throw new ArgumentException("Enter a UTC calendar month as YYYY-MM, for example 2028-02.");
                last = new DateOnly(first.Year, first.Month, DateTime.DaysInMonth(first.Year, first.Month));
            }
            else
            {
                if (!TryDate(StartDate.Text, out first))
                    throw new ArgumentException("Enter the first UTC day as YYYY-MM-DD.");
                last = first;
                if (Period.SelectedIndex == 2 && !TryDate(EndDate.Text, out last))
                    throw new ArgumentException("Enter the last UTC day as YYYY-MM-DD.");
            }
            if (!int.TryParse(Seed.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seed))
                throw new ArgumentException("Enter a whole-number seed from -2147483648 through 2147483647.");
            Close(SyntheticRecipe.Create(first, last, seed));
        }
        catch (ArgumentException error)
        {
            Feedback.Text = error.Message;
            Feedback.IsVisible = true;
        }

        static bool TryDate(string? text, out DateOnly date) =>
            DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}
