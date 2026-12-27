using System.Collections.Concurrent;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.Charting;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.Studies;

namespace TauTick.Desktop.Tests;

public sealed partial class RecordingSelectionTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RapidSelectionsKeepTheLastWidthViewportAndStudyInTheirOwnPane(bool calendar)
    {
        var stop = TestContext.Current.CancellationToken;
        picker.Paths = [Write(0), Write(29)];
        var reads = new ConcurrentQueue<HistoryProgress>();
        var cache = new LocalMarketData(Cache, reads.Enqueue);
        var chart = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: cache);
        var peer = Chart();
        var restored = Chart();
        var view = new ChartView(chart);
        var other = new ChartView(peer);
        Grid.SetColumn(other, 1);
        var window = new Window
        {
            Width = 1400, Height = 680,
            Content = new Grid { ColumnDefinitions = new("*,*"), Children = { view, other } }
        };
        try
        {
            window.Show();
            if (calendar)
            {
                cache.AddFolder(folder.FullName, stop);
                var day = DateOnly.FromDateTime(Start.Date);
                var preview = Assert.Single(cache.RecordingCalendars(stop)).Preview(
                    new(day, day.AddDays(29)), 2023, new Dictionary<DateOnly, string>());
                await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(new(preview.Selection!, ChartTimeframe.M1)));
            }
            else
            {
                await chart.OpenInputAsync();
                chart.SetTimeframe(ChartTimeframe.M1);
            }
            await peer.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.Null(peer.Session.Error);
            window.UpdateLayout();
            var peerData = other.Chart.Dataset;
            var toolbar = WorkspaceTestUi.Toolbar(view);
            var selector = toolbar.FindControl<ComboBox>("Timeframe")!;
            var label = toolbar.FindControl<Button>("Interval")!;
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            chart.Studies.Apply(study, JsonSerializer.SerializeToElement(new VwapSettings(AnchorUtcTicks: Start.Ticks)),
                new(), bindAnchor: true);
            await chart.Studies.Pending;
            var binding = study.Saved.AnchorInput;
            var prepared = chart.Source!.History!;
            reads.Clear();

            var plot = view.Chart.PreparedLayout!.Plot;
            Point At(Point local) => view.Chart.TranslatePoint(local, window)!.Value;
            var gap = At(plot.Center);
            window.MouseMove(gap);
            Assert.Null(view.Chart.InspectedBar);
            Assert.Contains("V unknown", view.Chart.InspectionReadout);
            window.MouseWheel(gap, new(0, 3));
            Assert.Empty(view.Chart.PreparedLayout!.Candles);
            window.MouseDown(gap, MouseButton.Left);
            window.MouseMove(gap + new Vector(30, 30), RawInputModifiers.LeftMouseButton);
            window.MouseUp(gap + new Vector(30, 30), MouseButton.Left);
            var time = chart.VisibleTimeRange;
            var price = chart.ManualPriceRange;
            Assert.NotNull(price);
            Assert.NotEqual(chart.Extent, time);

            foreach (var width in ChartTimeframes.Choices.Concat(ChartTimeframes.Choices.Reverse()))
            {
                selector.SelectedItem = width;
                window.Width = width == ChartTimeframe.H4 ? 1100 : 1400;
                window.UpdateLayout();
                Assert.Equal(width.ToString(), label.Content);
                Assert.Equal(width, chart.Source.Timeframe);
                Assert.Same(prepared[width].Overview, view.Chart.Dataset);
                Assert.Equal(time, view.Chart.VisibleTimeRange);
                Assert.Equal(price, view.Chart.ManualPriceRange);
                Assert.All(view.Chart.Studies, visual => Assert.Same(view.Chart.Dataset, visual.Dataset));
            }
            await chart.Studies.Pending;
            Assert.Equal(StudyStatus.Ready, study.Status);
            Assert.Same(view.Chart.Dataset, Assert.Single(view.Chart.Studies).Dataset);
            selector.SelectedItem = ChartTimeframe.M30;
            await chart.Studies.Pending;
            Assert.Equal(StudyStatus.Error, study.Status);
            Assert.Contains("Anchor", study.Message);
            Assert.Equal(binding, study.Saved.AnchorInput);
            Assert.Empty(view.Chart.Studies);
            Assert.Empty(reads);
            Assert.Same(peerData, other.Chart.Dataset);
            Assert.Equal(peer.Extent, other.Chart.VisibleTimeRange);
            Assert.Null(other.Chart.ManualPriceRange);
            Assert.Equal(ChartTimeframe.M5, peer.Source!.Timeframe);

            var state = JsonSerializer.Deserialize<ChartState>(JsonSerializer.Serialize(chart.Capture()))!;
            await restored.RestoreAsync(state);
            Assert.Null(restored.Session.Error);
            Assert.Equal(ChartTimeframe.M30, restored.Source!.Timeframe);
            Assert.Equal(time, restored.VisibleTimeRange);
            Assert.Equal(price, restored.ManualPriceRange);
            restored.SetTimeframe(ChartTimeframe.M1);
            await restored.Studies.Pending;
            Assert.Equal(StudyStatus.Ready, Assert.Single(restored.Studies.Instances).Status);
            view.Chart.Focus();
            WorkspaceTestUi.Press(window, Key.D0, PhysicalKey.Digit0, RawInputModifiers.Control);
            Assert.Equal(chart.Extent, view.Chart.VisibleTimeRange);
            Assert.Null(view.Chart.ManualPriceRange);
        }
        finally { window.Close(); chart.Close(); peer.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("price reset", false)]
    [InlineData("restore", false)]
    [InlineData("plot", true)]
    [InlineData("Ctrl+0", true)]
    [InlineData("Fit", true)]
    public async Task SingleCoarseCandleDiscardsTimeFocusOnlyOnExplicitFit(string action, bool fit)
    {
        var path = Path.Combine(folder.FullName, "short.dbn.zst");
        var start = HistoryProjection.Nanos(Start);
        using var recording = new SyntheticMboFile(start, true, HistoryProjection.Nanos(Start.AddHours(2)), "ESZ3");
        recording.Row('T', price: 99, size: 2, eventTime: start, receiveTime: start);
        File.WriteAllBytes(path, recording.Compress());
        picker.Paths = [path];
        var chart = Chart();
        var view = new ChartView(chart);
        var window = new Window { Width = 900, Height = 620, Content = view };
        try
        {
            window.Show();
            await chart.OpenInputAsync();
            chart.SetTimeframe(ChartTimeframe.M1);
            var narrow = new ChartTimeRange(Start.AddMinutes(5).Ticks, Start.AddMinutes(15).Ticks);
            chart.SetViewport(narrow, new(90, 110));
            chart.SetTimeframe(ChartTimeframe.H4);
            window.UpdateLayout();
            Assert.Equal(chart.Extent, view.Chart.VisibleTimeRange);
            Assert.Equal(new ChartPriceRange(90, 110), view.Chart.ManualPriceRange);
            var plot = view.Chart.PreparedLayout!.Plot;
            DoubleClick(view.Chart, new(plot.Right + 10, plot.Center.Y));
            Assert.Null(chart.ManualPriceRange);
            Assert.Null(view.Chart.ManualPriceRange);

            // A single H4 candle already fills this recording, even before an explicit Fit.
            switch (action)
            {
                case "price reset": break;
                case "restore": Assert.True(view.Chart.TryRestoreTimeRange(chart.Extent!)); break;
                case "plot": DoubleClick(view.Chart, plot.Center); break;
                case "Ctrl+0":
                    view.Chart.Focus();
                    WorkspaceTestUi.Press(window, Key.D0, PhysicalKey.Digit0, RawInputModifiers.Control);
                    break;
                case "Fit":
                    WorkspaceTestUi.Toolbar(view).FindControl<Button>("FitData")!
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
            chart.SetTimeframe(ChartTimeframe.M1);
            Assert.Equal(fit ? chart.Extent : narrow, chart.VisibleTimeRange);
            Assert.Equal(chart.VisibleTimeRange, view.Chart.VisibleTimeRange);
            Assert.Null(view.Chart.ManualPriceRange);
        }
        finally { window.Close(); chart.Close(); }

        static void DoubleClick(BarChart chart, Point point)
        {
            for (var count = 1; count <= 2; count++)
            {
                var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
                chart.RaiseEvent(new PointerPressedEventArgs(chart, pointer, chart, point, 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                    KeyModifiers.None, count));
                chart.RaiseEvent(new PointerReleasedEventArgs(chart, pointer, chart, point, 0,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                    KeyModifiers.None, MouseButton.Left));
            }
        }
    }

    [AvaloniaFact]
    public async Task WiderMinimumSpanPreservesFocusAtBothEdgesUntilTimeNavigationOrFit()
    {
        picker.Paths = [Write(0)];
        var chart = Chart();
        try
        {
            await chart.OpenInputAsync();
            chart.SetTimeframe(ChartTimeframe.M1);
            foreach (var minute in new[] { 0, 720, 1439 })
            {
                var focus = Start.AddMinutes(minute);
                var narrow = new ChartTimeRange(focus.Ticks, focus.AddMinutes(1).Ticks);
                chart.SetViewport(narrow, new(90, 110));
                chart.SetTimeframe(ChartTimeframe.H4);
                var left = minute switch
                {
                    0 => Start, 1439 => Start.AddHours(20), _ => focus.AddSeconds(30).AddHours(-2)
                };
                Assert.Equal(new ChartTimeRange(left.Ticks, left.AddHours(4).Ticks), chart.VisibleTimeRange);
                chart.SetViewport(chart.VisibleTimeRange, new(95, 105));
                chart.SetTimeframe(ChartTimeframe.M15);
                chart.SetTimeframe(ChartTimeframe.M1);
                Assert.Equal(narrow, chart.VisibleTimeRange);
                Assert.Equal(new ChartPriceRange(95, 105), chart.ManualPriceRange);
            }
            chart.SetTimeframe(ChartTimeframe.H4);
            var moved = new ChartTimeRange(Start.AddHours(5).Ticks, Start.AddHours(9).Ticks);
            chart.SetVisibleTimeRange(moved);
            chart.SetTimeframe(ChartTimeframe.M1);
            Assert.Equal(moved, chart.VisibleTimeRange);
            chart.SetTimeframe(ChartTimeframe.H4);
            chart.FitToData();
            chart.SetTimeframe(ChartTimeframe.M1);
            Assert.Equal(chart.Extent, chart.VisibleTimeRange);
            Assert.Null(chart.ManualPriceRange);
        }
        finally { chart.Close(); }
    }
}
