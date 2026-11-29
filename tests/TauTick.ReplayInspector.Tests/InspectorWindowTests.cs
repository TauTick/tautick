using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using TauTick.Adapters.Databento;
using TauTick.Charting;

[assembly: AvaloniaTestApplication(typeof(TauTick.ReplayInspector.Tests.InspectorWindowTests))]

namespace TauTick.ReplayInspector.Tests;

public sealed class InspectorWindowTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<InspectorApp>()
        .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    [AvaloniaFact]
    public async Task BackToBrowsingSupersedesReplacementImportAndPreservesSelectedCandle()
    {
        var directory = Directory.CreateTempSubdirectory();
        var window = new InspectorWindow(new RecordedDayCache(directory.FullName));
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.SetResult();
        window.Show();
        try
        {
            await window.OpenDayAsync(InspectorSource.Fixture);
            Click("FitTrades");
            window.UpdateLayout();
            var chart = window.FindControl<BarChart>("Chart")!;
            var point = chart.TranslatePoint(new Point(chart.Bounds.Width * 0.7, chart.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            var selected = window.FindControl<TextBlock>("SelectedInterval")!;
            string? historical = selected.Text;
            Assert.Contains("12:00:15", historical);
            Click("ReplayInterval");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            var cursor = window.FindControl<TextBlock>("EventPosition")!;
            while (cursor.Text?.StartsWith("Record 6 ") != true && DateTime.UtcNow < deadline)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.StartsWith("Record 6 ", cursor.Text);

            // Both commands run on the same UI turn. Even a fast import cannot publish
            // its completion on the dispatcher before the user returns to the prior day.
            var replacement = window.OpenDayAsync(InspectorSource.Trades);
            Click("Back");
            await replacement;
            Assert.Equal(historical, selected.Text);
            Assert.True(window.FindControl<Button>("ReplayInterval")!.IsEnabled);
            Assert.Equal("Browsing day", window.FindControl<TextBlock>("Transport")!.Text);
            Assert.Null(cursor.Text);
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            directory.Delete(true);
        }

        void Click(string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
