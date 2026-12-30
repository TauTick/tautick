using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TauTick.UI;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.MarketData;

namespace TauTick.ReplayInspector.Tests;

public sealed class DayNavigationTests
{
    [AvaloniaFact]
    public async Task CompactInspectorUsesSharedCaptionsAndKeepsReplayControlsReachable()
    {
        await WithWindow(async window =>
        {
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await window.OpenDayAsync(InspectorSource.Fixture);
            Jump(window, "12:00:00");
            Click(window, "ReplayInterval");
            await Until(() => window.FindControl<Button>("Step")!.IsEnabled);
            window.UpdateLayout();

            var header = Assert.Single(window.GetVisualDescendants().OfType<WindowHeader>());
            Assert.True(header.TitleOnly);
            Assert.Null(header.ApplicationMenu);
            Assert.Empty(header.GetVisualDescendants().OfType<Menu>());
            Assert.DoesNotContain(header.GetVisualDescendants().OfType<ContentTabBar>(), t => t.IsEffectivelyVisible);
            var maximize = header.FindControl<Button>("MaximizeWindow")!;
            Assert.Equal(WindowDecorationsElementRole.MaximizeButton, WindowDecorationProperties.GetElementRole(maximize));
            var icon = Assert.Single(maximize.GetVisualDescendants().OfType<VectorIcon>());
            var normal = icon.Data;
            Assert.NotNull(normal);
            foreach (var name in new[] { "Play", "Pause", "Step" })
            {
                var button = window.FindControl<Button>(name)!;
                Assert.NotNull(Assert.Single(button.GetVisualDescendants().OfType<VectorIcon>()).Data);
                var end = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), window)!.Value;
                Assert.InRange(end.X, 1, window.ClientSize.Width);
                Assert.InRange(end.Y, 1, window.ClientSize.Height);
            }
            window.WindowState = WindowState.Maximized;
            window.UpdateLayout();
            Assert.Equal("Restore", AutomationProperties.GetName(maximize));
            Assert.Equal("Restore", ToolTip.GetTip(maximize));
            Assert.NotNull(icon.Data);
            Assert.NotSame(normal, icon.Data);
        });
    }

    [AvaloniaFact]
    public async Task GeneratedDayJumpAlignsCentersAndClampsAtMidnight()
    {
        await WithWindow(async window =>
        {
            Assert.False(window.FindControl<WrapPanel>("DayNavigation")!.IsVisible);
            var date = new DateOnly(2028, 2, 29);
            await window.GenerateAsync(SyntheticRecipe.Create(date, date));
            Assert.True(window.FindControl<WrapPanel>("DayNavigation")!.IsVisible);
            var chart = window.FindControl<BarChart>("Chart")!;
            long midnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).Ticks;
            Assert.Equal(TimeSpan.TicksPerDay, Span(chart));

            foreach (var (time, seconds) in new[]
            {
                ("11:00:17", 39615), ("11:00:30", 39630),
                ("00:00:00", 0), ("00:00:14", 0), ("00:00:15", 15), ("23:59:59", 86385)
            })
            {
                Jump(window, time);
                var bar = chart.Dataset!.Bars.Single(b => b.StartUtc.Ticks == midnight + seconds * TimeSpan.TicksPerSecond);
                Assert.Contains(FormattableString.Invariant(
                    $"Historical  {bar.StartUtc:HH:mm:ss}–{bar.EndUtc:HH:mm:ss} UTC   ·   O {bar.Open}   H {bar.High}   L {bar.Low}   C {bar.Close}   V {bar.Volume}   ·   Coverage Complete"), Readout(window));
                var range = chart.VisibleTimeRange!;
                Assert.InRange(range.StartUtcTicks, midnight, bar.StartUtc.Ticks);
                Assert.InRange(range.EndUtcTicks, bar.EndUtc.Ticks, midnight + TimeSpan.TicksPerDay);
                Assert.InRange(Span(chart), RecordedDay.Width.Ticks, TimeSpan.FromMinutes(5).Ticks);
                if (seconds is > 300 and < 86000)
                    Assert.Equal(bar.StartUtc.Ticks + RecordedDay.Width.Ticks / 2,
                        range.StartUtcTicks + Span(chart) / 2);
            }

            // A closer, panned time view is retained in size; a displaced price view is reset.
            Assert.True(chart.TryRestoreTimeRange(new(midnight, midnight + TimeSpan.FromMinutes(1).Ticks)));
            Assert.True(chart.TryRestorePriceRange(new(1, 2)));
            Jump(window, "11:00:17", enter: true);
            Assert.Equal(TimeSpan.FromMinutes(1).Ticks, Span(chart));
            Assert.Null(chart.ManualPriceRange);
            Assert.Equal(midnight + TimeSpan.FromHours(11).Ticks + TimeSpan.FromSeconds(22.5).Ticks,
                chart.VisibleTimeRange!.StartUtcTicks + Span(chart) / 2);

            Click(window, "CloseSource");
            Assert.False(window.FindControl<WrapPanel>("DayNavigation")!.IsVisible);
        });
    }

    [AvaloniaFact]
    public async Task FixtureJumpMatchesChartSelectionAndKeepsReplayBoundariesAfterInvalidInput()
    {
        await WithWindow(async window =>
        {
            await window.OpenDayAsync(InspectorSource.Fixture);
            Click(window, "FitTrades");
            window.UpdateLayout();
            var chart = window.FindControl<BarChart>("Chart")!;
            var point = chart.TranslatePoint(new Point(chart.Bounds.Width * 0.7, chart.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            await Until(() => Readout(window).Contains("Historical  12:00:15", StringComparison.Ordinal));
            string clicked = Historical(window);

            Click(window, "FitDay");
            Jump(window, "12:00:17", enter: true);
            Assert.Equal(clicked, Historical(window));
            var range = chart.VisibleTimeRange;
            Assert.True(chart.TryRestorePriceRange(new(98, 102)));
            var prices = chart.ManualPriceRange;
            foreach (string invalid in new[] { "24:00:00", "12:60:00", "12:00:60", "12:00", "1:00:00", "-01:00:00", "12:00:17.1", "2023-11-14 12:00:17", "" })
            {
                Jump(window, invalid);
                Assert.Contains("HH:mm:ss", Readout(window));
                Assert.Equal(range, chart.VisibleTimeRange);
                Assert.Equal(prices, chart.ManualPriceRange);
                Assert.Equal(clicked, Historical(window));
                Assert.True(window.FindControl<Button>("ReplayInterval")!.IsEnabled);
            }
            Click(window, "ReplayInterval");
            await Until(() => Readout(window).Contains("Record 6 ", StringComparison.Ordinal));
            Assert.Contains("Paused", Readout(window));
            Assert.Equal(clicked, Historical(window));
            await Until(() => window.FindControl<Button>("Step")!.IsEnabled);
            Click(window, "Step");
            await Until(() => Readout(window).Contains("Record 9 ", StringComparison.Ordinal));
            Assert.Contains("Paused", Readout(window));
        });
    }

    [AvaloniaFact]
    public async Task UnpricedIntervalsReportActualCoverageWithoutChangingSelectionOrViewport()
    {
        await WithWindow(async window =>
        {
            // Invented DBN: partial empty coverage at 12:00:00, known quiet at :15,
            // one priced interval at :30, then partial empty coverage at 12:01:00.
            var midnight = new DateTimeOffset(2023, 11, 14, 0, 0, 0, TimeSpan.Zero);
            ulong ns = (ulong)(midnight.AddHours(12) - DateTimeOffset.UnixEpoch).Ticks * 100;
            using var fixture = new Adapters.Databento.Tests.SyntheticMboFile(start: ns + 5_000_000_000, singleContract: true);
            fixture.Row('R', eventTime: ns + 5_000_000_000, receiveTime: ns + 5_000_000_000);
            fixture.Row('T', price: 99, size: 2, eventTime: ns + 30_000_000_000, receiveTime: ns + 30_000_000_000);
            fixture.Row('R', eventTime: ns + 67_000_000_000, receiveTime: ns + 67_000_000_000);
            string path = Path.Combine(Path.GetTempPath(), $"tau35-invented-{Guid.NewGuid()}.dbn.zst");
            try
            {
                await File.WriteAllBytesAsync(path, fixture.Compress(), TestContext.Current.CancellationToken);
                await window.OpenDayAsync(new("Invented coverage", path));
                var chart = window.FindControl<BarChart>("Chart")!;
                Jump(window, "12:00:17");
                Assert.False(window.FindControl<Button>("ReplayInterval")!.IsEnabled);
                Assert.Equal(TimeSpan.TicksPerDay, Span(chart));
                Jump(window, "12:00:30");
                string historical = Historical(window);
                var range = chart.VisibleTimeRange;
                foreach (var (time, bounds, coverage, activity) in new[]
                {
                    ("12:00:17", "12:00:15–12:00:30", "Complete", "Known quiet (no trades; volume 0)"),
                    ("12:00:07", "12:00:00–12:00:15", "Partial", "volume unavailable"),
                    ("12:01:02", "12:01:00–12:01:15", "Partial", "volume unavailable"),
                    ("11:00:17", "11:00:15–11:00:30", "Missing", "volume unavailable")
                })
                {
                    Jump(window, time);
                    Assert.Contains($"No priced candle in {bounds} UTC", Readout(window));
                    Assert.Contains($"Coverage {coverage}.", Readout(window));
                    Assert.Contains(activity, Readout(window));
                    Assert.Equal(historical, Historical(window));
                    Assert.Equal(range, chart.VisibleTimeRange);
                    Assert.True(window.FindControl<Button>("ReplayInterval")!.IsEnabled);
                }
            }
            finally { File.Delete(path); }
        });
    }

    private static void Jump(InspectorWindow window, string time, bool enter = false)
    {
        var input = window.FindControl<TextBox>("JumpTime")!;
        input.Text = time;
        if (!enter) Click(window, "GoTime");
        else
        {
            input.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }
    }

    private static void Click(InspectorWindow window, string name) =>
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static string Readout(InspectorWindow window) => window.FindControl<SelectableTextBlock>("Readout")!.Inlines!.Text!;
    private static string Historical(InspectorWindow window) => Readout(window).Split(Environment.NewLine)
        .Single(line => line.StartsWith("Historical ", StringComparison.Ordinal));
    private static long Span(BarChart chart) => chart.VisibleTimeRange!.EndUtcTicks - chart.VisibleTimeRange.StartUtcTicks;

    private static async Task Until(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    private static async Task WithWindow(Func<InspectorWindow, Task> check)
    {
        var directory = Directory.CreateTempSubdirectory();
        var window = new InspectorWindow(new RecordedDayCache(Path.Combine(directory.FullName, "cache")),
            new SyntheticRecipeStore(Path.Combine(directory.FullName, "recipes")));
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.SetResult();
        window.Show();
        try { await check(window); }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            directory.Delete(true);
        }
    }
}
