using Avalonia.Controls;
using TauTick.Charting;

namespace TauTick.Desktop.Workspace;

internal sealed partial class TimeZoneDialog : Window
{
    internal TimeZoneDialog(DisplayTimePreference preference)
    {
        InitializeComponent();
        var choices = DisplayTimePreference.Choices;
        static string Caption(DisplayTimeZone zone) => zone == DisplayTimeZone.NewYork
            ? "New York (EST / EDT, automatic)" : zone.Label;
        DisplayZone.ItemsSource = choices.Select(Caption).ToArray();
        DisplayZone.SelectedItem = Caption(preference.Current);
        Opened += (_, _) => DisplayZone.Focus();
        CancelZone.Click += (_, _) => Close();
        ApplyZone.Click += (_, _) =>
        {
            if (DisplayZone.SelectedIndex < 0) return;
            try { preference.Apply(choices[DisplayZone.SelectedIndex]); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SaveError.IsVisible = true;
                return;
            }
            Close();
        };
    }
}
