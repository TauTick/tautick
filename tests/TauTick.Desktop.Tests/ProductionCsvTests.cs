using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace TauTick.Desktop.Tests;

/// <summary>Invented CSV values through production composition, parser, session and chart.</summary>
public sealed class ProductionCsvTests
{
    private const string Csv = """
        ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol
        2025-09-22T09:30:00Z,33,1,42,100,105,98,103,123,ESZ5
        2025-09-22T09:31:00Z,33,1,42,103,104,97,99,456,ESZ5
        2025-09-22T09:45:00Z,33,1,42,100,102,98,100,0,ESZ5
        """;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadOnlyCsvFlyoutsKeepKeyboardFocusAndEscapeReturnsToTheButton(bool space)
    {
        var window = new MainWindow(picker: new Picker(Csv));
        window.Show();
        try
        {
            await WorkspaceTestUi.Ready(window);
            await window.Session.OpenAsync();
            window.UpdateLayout();
            var toolbar = WorkspaceTestUi.Toolbar(window);
            foreach (var name in new[] { "Interval", "Target", "Feedback" })
            {
                var button = WorkspaceTestUi.OpenFlyout(window, toolbar, name, space);
                WorkspaceTestUi.Press(window, Key.Escape, PhysicalKey.Escape);
                Assert.False(button.Flyout!.IsOpen, name);
                Assert.True(button.IsFocused, name);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadingFlyoutStaysOpenOnlyWhenCompleteCsvCandlesLeaveAGap(bool gap)
    {
        // Fit enough M5 candles to stay below the zoom that adds a CSV footprint notice.
        var start = new DateTime(2025, 9, 22, 9, 30, 0, DateTimeKind.Utc);
        var minutes = Enumerable.Range(0, 120).Where(m => !gap || m / 5 != 1);
        var csv = Csv.Split('\n')[0].TrimEnd() + "\n" + string.Join("\n", minutes.Select(m =>
            $"{start.AddMinutes(m):O},33,1,42,100,105,98,103,123,ESZ5"));
        var input = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(picker: new Picker(csv) { Open = () => input.Task });
        window.Show();
        try
        {
            await WorkspaceTestUi.Ready(window);
            var load = window.Session.OpenAsync();
            window.UpdateLayout();
            var status = WorkspaceTestUi.OpenFlyout(window, WorkspaceTestUi.Toolbar(window), "Feedback");
            Assert.Contains("Loading", Find<TextBlock>(window, "LoadStatus").Text);
            input.SetResult(new MemoryStream(Encoding.UTF8.GetBytes(csv)));
            await load.WaitAsync(Timeout);
            window.UpdateLayout();
            Assert.Equal(gap ? 23 : 24, window.Chart.Dataset!.Bars.Count);
            Assert.Equal(gap, window.Chart.Dataset.Coverage.HasGaps);
            Assert.Contains("0 partial", Find<TextBlock>(window, "DatasetSummary").Text);
            Assert.Equal(gap, Find<TextBlock>(window, "Coverage").IsVisible);
            Assert.Equal(gap, status.IsVisible);
            Assert.Equal(gap, status.Flyout!.IsOpen);
            if (gap) Assert.Equal("Incomplete coverage", Find<TextBlock>(window, "Coverage").Text);
            else Assert.True(Find<Button>(window, "Pane").IsFocused);
        }
        finally
        {
            input.TrySetCanceled();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProductionLoadPreservesValuesGapsAndRenderedPositionsThenFitsAndResizes()
    {
        var window = new MainWindow(picker: new Picker(Csv));
        window.Show();
        await WorkspaceTestUi.Ready(window);
        try
        {
            Assert.Null(WorkspaceTestUi.Toolbar(window).FindControl<TextBox>("ContractYear"));
            Assert.True(Find<Button>(window, "OpenCsv").IsEnabled);
            await window.Session.OpenAsync();
            window.UpdateLayout();
            var data = Assert.IsType<TauTick.MarketData.BarDataset>(window.Chart.Dataset);
            Assert.Same(data, window.Session.Dataset);
            Assert.Equal("Databento", data.Source.Provider);
            Assert.Equal("ESZ5", data.Instrument.Symbol);
            Assert.Null(data.Instrument.ContractMonth);
            Assert.Equal(0.25m, data.Instrument.TickSize);
            Assert.Equal(TimeSpan.FromMinutes(5), data.Interval);
            Assert.Equal(2, data.Bars.Count);
            Assert.Equal(579, data.Bars[0].Volume);
            Assert.Equal((100m, 105m, 97m, 99m), (data.Bars[0].Open, data.Bars[0].High, data.Bars[0].Low, data.Bars[0].Close));
            Assert.True(data.Coverage.HasGaps);
            Assert.Equal(DateTimeOffset.Parse("2025-09-22T09:50:00Z"), data.Coverage.EndUtc);
            Assert.Contains("ID 42", Find<TextBlock>(window, "DatasetSummary").Text);
            var layout = window.Chart.PreparedLayout!;
            Assert.Equal(2, layout.Candles.Length);
            // Four M5 slots, including two uncovered interior intervals.
            Assert.Equal(layout.Plot.Left + layout.Plot.Width / 8, layout.Candles[0].X, 6);
            Assert.Equal(layout.Plot.Left + layout.Plot.Width * 7 / 8, layout.Candles[1].X, 6);
            Assert.Equal(layout.Plot.Top + 0.08 * layout.Plot.Height, layout.Candles[0].HighY, 6);
            Assert.Equal(layout.Plot.Top + 0.92 * layout.Plot.Height, layout.Candles[0].LowY, 6);
            Assert.Equal(new[] { -1, 0 }, layout.Candles.Select(c => c.Direction));
            window.Chart.SetVisibleTimeRange(data.Bars[1].StartUtc, data.Bars[1].EndUtc);
            Assert.Single(window.Chart.PreparedLayout!.Candles);
            Find<Button>(window, "FitData").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, window.Chart.PreparedLayout!.Candles.Length);
            // Headless control layout check; actual native window resizing is checked separately.
            window.Chart.Measure(new Avalonia.Size(600, 300));
            window.Chart.Arrange(new Avalonia.Rect(0, 0, 600, 300));
            Assert.NotEqual(layout.Plot.Width, window.Chart.PreparedLayout!.Plot.Width);
            Assert.Same(data, window.Chart.Dataset);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task InvalidSchemaRetainsChartMetadataAndViewportAndNextFileReplacesThem()
    {
        var picker = new Picker(Csv);
        var window = new MainWindow(picker: picker);
        window.Show();
        await WorkspaceTestUi.Ready(window);
        try
        {
            await window.Session.OpenAsync();
            var accepted = window.Chart.Dataset!;
            var metadata = Find<TextBlock>(window, "DatasetSummary").Text;
            window.Chart.SetVisibleTimeRange(accepted.Bars[0].StartUtc, accepted.Bars[0].EndUtc);
            var viewport = window.Chart.Viewport;
            picker.Text = Csv.Replace(",33,", ",32,");
            await window.Session.OpenAsync();
            Assert.Same(accepted, window.Chart.Dataset);
            Assert.Same(viewport, window.Chart.Viewport);
            Assert.Equal(metadata, Find<TextBlock>(window, "DatasetSummary").Text);
            Assert.Contains("rtype", window.Session.Error);
            Assert.Contains("row 2", window.Session.Error);
            Assert.True(Find<Button>(window, "OpenCsv").IsEnabled);
            Assert.Equal(metadata, Find<TextBlock>(window, "DatasetSummary").Text);
            picker.Text = Csv.Replace("ESZ5", "NQH2027").Replace("2025-09-22", "2026-01-02");
            await window.Session.OpenAsync();
            Assert.Null(window.Session.Error);
            Assert.Equal("NQH2027", window.Chart.Dataset!.Instrument.Symbol);
            Assert.Equal(0.25m, window.Chart.Dataset.Instrument.TickSize);
            Assert.Equal(new DateOnly(2027, 3, 1), window.Chart.Dataset.Instrument.ContractMonth);
            Assert.Equal(window.Chart.Dataset.Coverage.StartUtc.Ticks, window.Chart.Viewport!.StartTicks);
            Assert.Contains("2027-03", Find<TextBlock>(window, "DatasetSummary").Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ClosingDuringRealParserReadCancelsPendingIoAndReleasesOwnedResources()
    {
        var input = new PendingStream();
        var released = false;
        var picker = new Picker(Csv)
        {
            Open = () => Task.FromResult<Stream>(input), Release = () => released = true
        };
        var window = new MainWindow(picker: picker);
        window.Show();
        await WorkspaceTestUi.Ready(window);
        var attempt = window.Session.OpenAsync();
        try
        {
            await input.Entered.Task.WaitAsync(Timeout);
            Assert.True(window.Session.IsBusy);
            Assert.False(Find<Button>(window, "OpenCsv").IsEnabled);
            var uiRan = false;
            await Dispatcher.UIThread.InvokeAsync(() => uiRan = true);
            Assert.True(uiRan);
            await window.Session.OpenAsync();
            Assert.Equal(1, picker.Calls);
        }
        finally { window.Close(); }
        await attempt.WaitAsync(Timeout);
        Assert.True(input.Canceled);
        Assert.True(input.Disposed);
        Assert.True(released);
        Assert.Null(window.Chart.Dataset);
        Assert.Null(window.Session.Dataset);
        Assert.True(window.Session.IsClosed);
    }

    private static T Find<T>(MainWindow window, string name) where T : Control =>
        WorkspaceTestUi.Toolbar(window).FindControl<T>(name)!;

    private sealed class Picker(string csv) : ICsvFilePicker
    {
        public string Text { get; set; } = csv;
        public Func<Task<Stream>>? Open { get; init; }
        public Action? Release { get; init; }
        public int Calls { get; private set; }
        public Task<CsvFile?> PickAsync()
        {
            Calls++;
            return Task.FromResult<CsvFile?>(new("invented.csv",
                Open ?? (() => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(Text)))), Release));
        }
    }

    private sealed class PendingStream : MemoryStream
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Canceled { get; private set; }
        public bool Disposed { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            try { await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken); }
            catch (OperationCanceledException) { Canceled = true; throw; }
            return 0;
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
