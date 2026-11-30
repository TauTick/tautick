using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TauTick.Adapters.Databento;
using TauTick.Charting;

[assembly: AvaloniaTestApplication(typeof(TauTick.ReplayInspector.Tests.InspectorWindowTests))]

namespace TauTick.ReplayInspector.Tests;

public sealed class InspectorWindowTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<InspectorApp>()
        .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    [AvaloniaFact]
    public async Task DayChartUsesTheRecordedOutrightTickAndClearsItWhenSwitchingToSynthetic()
    {
        var stop = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        string path = Path.Combine(directory.FullName, "invented.mbo.dbn.zst");
        using var fixture = new Adapters.Databento.Tests.SyntheticMboFile(singleContract: true, symbol: "NQZ3");
        fixture.Row('T', price: 99, size: 2);
        await File.WriteAllBytesAsync(path, fixture.Compress(), stop);
        var window = new InspectorWindow(new RecordedDayCache(directory.FullName));
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.SetResult();
        window.Show();
        try
        {
            var chart = window.FindControl<BarChart>("Chart")!;
            await window.OpenDayAsync(new("Invented local NQ", path, "NQZ3"));
            Assert.Equal(0.25m, chart.Dataset!.Instrument.TickSize);
            await window.OpenDayAsync(InspectorSource.Fixture);
            Assert.Null(chart.Dataset!.Instrument.TickSize);
            Assert.Equal("Synthetic", chart.Dataset.Instrument.Venue);
            await window.OpenDayAsync(new("Invented local NQ", path, "NQZ3"));
            Assert.Equal(0.25m, chart.Dataset!.Instrument.TickSize);
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), stop);
            directory.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task ReadoutCopiesAllLinesAndSelectionsAcrossLines()
    {
        var directory = Directory.CreateTempSubdirectory();
        var window = new InspectorWindow(new RecordedDayCache(directory.FullName));
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.SetResult();
        window.Show();
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!window.FindControl<Button>("Step")!.IsEnabled && DateTime.UtcNow < deadline)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.True(window.FindControl<Button>("Step")!.IsEnabled);
            window.UpdateLayout();
            var readout = window.GetVisualDescendants().OfType<SelectableTextBlock>().First();
            readout.Focus();
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            string all = readout.SelectedText;
            Assert.Contains(Environment.NewLine, all);
            Assert.Contains("Synthetic replay", all);
            Assert.Contains("Paused", all);
            Assert.Contains("Record 4", all);
            Assert.Contains("Exchange ", all);
            Assert.Contains("Best bid  100", all);
            Assert.Contains("At 99", all);
            Assert.Contains("Latest trade", all);
            Assert.Contains("15 s candle", all);
            await Task.Delay(120, TestContext.Current.CancellationToken);
            Assert.Equal(all, readout.SelectedText);
            await AssertCopied(all);

            int start = all.IndexOf("Record 4", StringComparison.Ordinal);
            int end = all.IndexOf("Best bid  100", StringComparison.Ordinal) + "Best bid  100".Length;
            var startRect = readout.TextLayout.HitTestTextPosition(start);
            var endRect = readout.TextLayout.HitTestTextPosition(end);
            var from = readout.TranslatePoint(new(startRect.X, startRect.Center.Y), window)!.Value;
            var to = readout.TranslatePoint(new(endRect.X, endRect.Center.Y), window)!.Value;
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left);
            Assert.Equal(all[start..end], readout.SelectedText);
            await AssertCopied(all[start..end]);
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            directory.Delete(true);
        }

        async Task AssertCopied(string expected)
        {
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            Assert.Equal(expected, await window.Clipboard!.TryGetTextAsync());
        }
    }

    [AvaloniaFact]
    public async Task FitDuringIntervalReplayPreservesCursorAndBackSupersedesReplacementImport()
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
            var readout = window.FindControl<SelectableTextBlock>("Readout")!;
            var tapTime = window.GetPlatformSettings()!.GetDoubleTapTime(PointerType.Mouse);
            await Task.Delay(tapTime + TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            string historical = readout.Inlines!.Text!.Split(Environment.NewLine)
                .Single(line => line.StartsWith("Historical ", StringComparison.Ordinal));
            Assert.Contains("12:00:15", historical);
            Click("ReplayInterval");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (readout.Inlines.Text?.Contains("Record 6 ", StringComparison.Ordinal) != true && DateTime.UtcNow < deadline)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Contains("Record 6 ", readout.Inlines.Text);

            // A full double-click on the other historical candle must only fit the chart.
            window.UpdateLayout();
            var other = chart.TranslatePoint(new Point(chart.Bounds.Width * 0.25, chart.Bounds.Height / 2), window)!.Value;
            var beforeFit = chart.VisibleTimeRange!;
            for (int i = 0; i < 2; i++)
            {
                window.MouseDown(other, MouseButton.Left);
                window.MouseUp(other, MouseButton.Left);
            }
            await Task.Delay(tapTime + TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            Assert.NotEqual(beforeFit, chart.VisibleTimeRange);
            Assert.Equal(TimeSpan.TicksPerDay, chart.VisibleTimeRange!.EndUtcTicks - chart.VisibleTimeRange.StartUtcTicks);
            Assert.Contains("Record 6 ", readout.Inlines.Text);
            Assert.Contains(historical, readout.Inlines.Text);
            Assert.Contains("Paused", readout.Inlines.Text);

            // Both commands run on the same UI turn. Even a fast import cannot publish
            // its completion on the dispatcher before the user returns to the prior day.
            var replacement = window.OpenDayAsync(InspectorSource.Trades);
            Click("Back");
            await replacement;
            Assert.Contains(historical, readout.Inlines.Text);
            Assert.True(window.FindControl<Button>("ReplayInterval")!.IsEnabled);
            Assert.Contains("Browsing day", readout.Inlines.Text);
            Assert.DoesNotContain("Record ", readout.Inlines.Text);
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
