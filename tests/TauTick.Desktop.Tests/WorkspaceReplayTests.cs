using System.Text;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using System.Text.Json;
using TauTick.Studies;
using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.VisualTree;
using TauTick.Desktop.Studies;
using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;

namespace TauTick.Desktop.Tests;

public sealed partial class WorkspaceReplayTests
{
    private static readonly DateTimeOffset Start = new(2023, 11, 14, 12, 0, 0, TimeSpan.Zero);
    private const ulong Second = 1_000_000_000;

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialKeyboardPlayKeepsTransportFocusUnlessTheUserMovesAway(bool moveAway)
    {
        var host = new MainWindow();
        host.Show();
        try
        {
            await WorkspaceTestUi.Ready(host);
            var chart = host.Controller.InitialChart;
            await OpenPriceFixture(chart, PriceFixture);
            await chart.BeginPick(RangePick.First);
            chart.Pick(chart.Dataset!.Bars.First(b => b.StartUtc == Start));
            host.UpdateLayout();
            var toolbar = WorkspaceTestUi.Toolbar(host);
            var play = toolbar.FindControl<Button>("Play")!;
            var pause = toolbar.FindControl<Button>("Pause")!;
            // A small recording can finish before the key release pumps the dispatcher.
            bool sawDisabledPlay = false;
            void DuringPreparation()
            {
                if (chart.Frame?.State != PlaybackState.Preparing) return;
                chart.Changed -= DuringPreparation;
                sawDisabledPlay = !play.IsEnabled;
                if (moveAway) Assert.True(chart.LatestChart.Focus());
            }
            Assert.True(play.Focus(NavigationMethod.Tab));
            chart.Changed += DuringPreparation;
            WorkspaceTestUi.Press(host, Key.Enter, PhysicalKey.Enter);
            Assert.True(sawDisabledPlay);
            await Until(() => chart.Frame?.State == PlaybackState.Playing);
            if (moveAway) Assert.True(chart.LatestChart.IsFocused);
            else
            {
                Assert.True(pause.IsFocused);
                WorkspaceTestUi.Press(host, Key.Enter, PhysicalKey.Enter);
                await Until(() => chart.Frame?.State == PlaybackState.Paused);
                Assert.True(play.IsFocused);
            }
        }
        finally { host.Controller.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartingReplayKeepsTheOverviewUntilTheFirstVerifiedFrame(bool grouped)
    {
        var ticks = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(ticks - Second, singleContract: true, end: ticks + 300 * Second, symbol: "ESZ2023");
        fixture.Row('T', price: 99, size: 1, eventTime: ticks - Second);
        fixture.Row('T', price: 100, size: 2, eventTime: ticks + 10 * Second);
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "replay-transition.mbo.dbn.zst");
        await File.WriteAllBytesAsync(path, fixture.Compress(), TestContext.Current.CancellationToken);
        var workspace = new WorkspaceController(picker: new LocalPicker(path));
        var document = workspace.InitialChart;
        var view = new ChartView(document);
        var window = new Window { Width = 1000, Height = 560, Content = view };
        try
        {
            window.Show();
            await document.Session.OpenAsync();
            var overview = document.Dataset!;
            var study = document.Studies.Add(VwapDefinition.Id);
            await document.Studies.Pending;
            var historicalStudy = Assert.IsType<VwapResult>(study.Result);
            document.RequestFootprints();
            await Until(() => document.Footprints is not null);
            var historicalFootprints = document.Footprints;
            await document.BeginPick(RangePick.First);
            document.Pick(overview.Bars[1]);
            document.Pick(overview.Bars[1]);
            ChartDocument? peer = null;
            if (grouped)
            {
                document.CreateReplayGroup();
                var owner = Assert.Single(workspace.ReplayGroups);
                peer = workspace.AddChart(picker: new LocalPicker(path));
                await peer.Session.OpenAsync();
                peer.JoinReplayGroup(owner);
                Assert.Same(owner, peer.Replay);
            }
            document.SetViewport(new(Start.AddMinutes(-5).Ticks, Start.AddMinutes(5).Ticks), new(98.75m, 100.25m));
            window.UpdateLayout();
            Assert.Equal(2, view.Chart.PreparedLayout!.Candles.Length);
            Assert.True(view.Chart.ShowingFootprints);
            var overviewPlot = view.Chart.PreparedLayout.Plot;

            var preparation = new List<(Rect Plot, int Candles, bool ShowsFootprints, bool CanChangeTimeframe,
                object? Study, FootprintSeries? Footprints)>();
            document.Changed += CapturePreparation;
            document.Play();
            var preparing = Assert.Single(preparation);
            Assert.False(preparing.CanChangeTimeframe);
            Assert.Equal(2, preparing.Candles);
            Assert.Equal(overviewPlot, preparing.Plot);
            Assert.True(preparing.ShowsFootprints);
            Assert.Same(historicalStudy, preparing.Study);
            Assert.Same(historicalFootprints, preparing.Footprints);

            await Until(() => document.Frame?.State == PlaybackState.Playing);
            document.Pause();
            window.UpdateLayout();
            Assert.Equal(1, document.Frame!.Cursor?.Record);
            Assert.Single(view.Chart.PreparedLayout!.Candles);
            Assert.Equal(Start.AddMinutes(-5), Assert.Single(view.Chart.Dataset!.Bars).StartUtc);
            Assert.Equal(99m, Assert.Single(Assert.IsType<VwapResult>(study.Result).Values));
            Assert.Equal(document.Frame.Cursor, document.Footprints!.AsOf);
            if (peer is not null) Assert.Equal(document.Frame.Cursor, peer.Frame!.Cursor);
            Assert.Equal(document.VisibleTimeRange, view.Chart.VisibleTimeRange);
            Assert.Equal(document.ManualPriceRange, view.Chart.ManualPriceRange);

            document.Overview();
            await File.WriteAllTextAsync(path, "changed bytes", TestContext.Current.CancellationToken);
            document.Play();
            await Until(() => document.Frame?.State == PlaybackState.Failed);
            Assert.NotNull(document.Frame!.Error);
            window.UpdateLayout();
            var toolbar = WorkspaceTestUi.Toolbar(view);
            Assert.True(toolbar.FindControl<Button>("Feedback")!.IsEffectivelyVisible);
            Assert.Equal(document.Frame.Error, toolbar.FindControl<TextBlock>("LoadError")!.Text);
            Assert.True(toolbar.FindControl<Button>("RecoverFile")!.IsVisible);
            Assert.Equal(overviewPlot, view.Chart.PreparedLayout!.Plot);
            Assert.Same(overview, view.Chart.Dataset);
            Assert.Same(historicalFootprints, document.Footprints);
            var timeframe = WorkspaceTestUi.Toolbar(view).FindControl<ComboBox>("Timeframe")!;
            Assert.True(timeframe.IsEnabled);
            timeframe.SelectedItem = ChartTimeframe.M1;
            Assert.Equal(ChartTimeframe.M1, document.Source!.Timeframe);

            void CapturePreparation()
            {
                if (document.Frame?.State != PlaybackState.Preparing) return;
                document.Changed -= CapturePreparation;
                window.UpdateLayout();
                var layout = view.Chart.PreparedLayout!;
                preparation.Add((layout.Plot, layout.Candles.Length, view.Chart.ShowingFootprints,
                    document.CanChangeTimeframe, study.Result, document.Footprints));
            }
        }
        finally { window.Close(); workspace.Close(); directory.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForwardReplayPublishesVwapWithItsCandlesWithoutMovingTheCompactPlot(bool grouped)
    {
        var ticks = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(ticks - Second, singleContract: true, symbol: "ESZ2023");
        fixture.Row('T', price: 99, size: 1, eventTime: ticks - Second, receiveTime: ticks - Second);
        fixture.Row('T', price: 100, size: 3, eventTime: ticks, receiveTime: ticks);
        fixture.Row('A', 'B', 1, 98, 4, eventTime: ticks + Second, receiveTime: ticks + Second);
        fixture.Row('T', price: 100, size: 2, eventTime: ticks + 2 * Second, receiveTime: ticks + 2 * Second);
        fixture.Row('T', price: 106, size: 2, eventTime: ticks + 300 * Second, receiveTime: ticks + 300 * Second);
        fixture.Row('T', price: 103, size: 1, eventTime: ticks + 3 * Second, receiveTime: ticks + 301 * Second);
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "vwap.mbo.dbn.zst");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(path, fixture.Compress(), token);
        var workspace = new WorkspaceController(picker: new LocalPicker(path));
        var chart = workspace.InitialChart;
        var view = new ChartView(chart);
        var window = new Window { Width = 1600, Height = 750, Content = view };
        try
        {
            window.Show();
            await chart.Session.OpenAsync();
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            await chart.BeginPick(RangePick.First);
            var overview = chart.Dataset!;
            Assert.Equal(103m, overview.Bars[1].Close);
            Assert.Equal(6L, overview.Bars[1].Volume);
            chart.Pick(overview.Bars[1]);
            chart.Pick(overview.Bars[^1]);
            var owner = chart.Replay!;
            var close = new VwapSettings(VwapPrice.Close, Start.Ticks);
            ChartDocument? peer = null;
            StudyInstance? other = null;
            if (grouped)
            {
                chart.CreateReplayGroup();
                owner = Assert.Single(workspace.ReplayGroups);
                peer = workspace.AddChart(picker: new LocalPicker(path));
                await peer.Session.OpenAsync();
                other = peer.Studies.Add(VwapDefinition.Id);
                await peer.Studies.Pending;
                peer.Studies.Apply(other, JsonSerializer.SerializeToElement(close), new(), bindAnchor: true);
                await peer.Studies.Pending;
                peer.JoinReplayGroup(owner);
                Assert.Same(owner, peer.Replay);
            }
            Assert.True(await owner.Prepare(false, Start, 2));
            chart.SetViewport(chart.Extent, new(96, 108));
            window.UpdateLayout();
            view.Width = 560;
            window.UpdateLayout();
            Assert.Equal(24, view.Chart.Bounds.Top);
            Rect Plot()
            {
                window.UpdateLayout();
                var plot = view.Chart.PreparedLayout!.Plot;
                return new(view.Chart.TranslatePoint(plot.TopLeft, window)!.Value, plot.Size);
            }
            var bounds = Plot();
            var initial = Assert.IsType<VwapResult>(study.Result);
            Assert.Equal(99.75m, initial.Values[^1]);
            var pending = chart.Studies.Pending;
            var renderer = Assert.Single(view.Chart.Studies).Renderer;
            void Observe()
            {
                if (chart.Frame?.Cursor?.Record is not (>= 2 and <= 6)) return;
                Assert.Equal(StudyStatus.Ready, study.Status);
                var data = chart.Dataset!;
                Assert.Same(data, Assert.Single(view.Chart.Studies).Dataset);
                Assert.Equal(VwapDefinition.Calculate(data, new(), token).Values, ((VwapResult)study.Result!).Values);
                if (peer is not null)
                {
                    Assert.Equal(chart.Frame.Cursor, peer.Frame!.Cursor);
                    Assert.Equal(VwapDefinition.Calculate(peer.Dataset!, close, token).Values, ((VwapResult)other!.Result!).Values);
                }
            }
            chart.Studies.Changed += Observe;
            chart.Changed += Observe;
            await Step(3);
            Assert.Same(initial, study.Result);
            Assert.Same(renderer, Assert.Single(view.Chart.Studies).Renderer);
            Assert.Same(pending, chart.Studies.Pending);
            Assert.Equal(bounds, Plot());
            await Step(4);
            var forming = chart.Dataset!.Bars[^1];
            Assert.Equal((100m, 100m, 100m, 100m, 5L), (forming.Open, forming.High, forming.Low, forming.Close, forming.Volume));
            Assert.Equal(599m / 6, ((VwapResult)study.Result!).Values[^1]);
            Assert.Same(pending, chart.Studies.Pending);
            Assert.Equal(bounds, Plot());
            var held = study.Result;
            chart.Play();
            chart.Pause();
            Assert.Same(held, study.Result);
            await Step(5);
            await Step(6);
            chart.Studies.Changed -= Observe;
            chart.Changed -= Observe;
            chart.Stop();
            Assert.Equal(99m, Assert.Single(((VwapResult)study.Result!).Values));
            if (other is not null)
            {
                Assert.Equal(StudyStatus.WaitingForData, other.Status);
                Assert.Contains("anchor", other.Message);
                Assert.Null(other.Result);
            }
            Assert.True(await owner.Prepare(false, Start, 2));
            Assert.Equal(99.75m, ((VwapResult)study.Result!).Values[^1]);
            var beforeEdit = Plot();
            chart.Studies.Apply(study, JsonSerializer.SerializeToElement(new VwapSettings(VwapPrice.Close)), new());
            Assert.Equal(StudyStatus.Calculating, study.Status);
            Assert.Null(study.Result);
            Assert.Equal(beforeEdit, Plot());
            await chart.Studies.Pending;
            Assert.Equal(VwapPrice.Close, ((VwapResult)study.Result!).Price);
            Assert.Same(chart.Frame!.Vwaps[new VwapSettings(VwapPrice.Close)].Result, study.Result);
            Assert.Equal(beforeEdit, Plot());
            chart.Overview();
            await chart.Studies.Pending;
            Assert.Same(overview, chart.Dataset);
            Assert.Equal(VwapDefinition.Calculate(overview, new(VwapPrice.Close), token).Values,
                Assert.IsType<VwapResult>(study.Result).Values);

            async Task Step(int record)
            {
                chart.StepReplay();
                await Until(() => !owner.Busy && chart.Frame?.Cursor?.Record == record);
                Observe();
            }
        }
        finally { window.Close(); workspace.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task ChangingPriceWhilePlayIsAheadOfTheDisplayKeepsTheNextFrameReady()
    {
        var ticks = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(ticks - Second, singleContract: true, end: ticks + 300 * Second);
        fixture.Row('T', price: 99, size: 1, eventTime: ticks - Second, receiveTime: ticks - Second);
        fixture.Row('T', price: 100, size: 3, eventTime: ticks, receiveTime: ticks);
        fixture.Row('A', 'B', 1, 98, 4, eventTime: ticks + 1_000_000, receiveTime: ticks + 1_000_000);
        fixture.Row('T', price: 100, size: 2, eventTime: ticks + 2_000_000, receiveTime: ticks + 2_000_000);
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "ahead.mbo.dbn.zst");
        await File.WriteAllBytesAsync(path, fixture.Compress(), TestContext.Current.CancellationToken);
        var chart = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        var view = new ChartView(chart);
        var window = new Window { Width = 900, Height = 750, Content = view };
        try
        {
            window.Show();
            await chart.Session.OpenAsync();
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            var clock = new ManualClock();
            var owner = new ReplayOwner(chart, time: clock);
            owner.Attach(chart);
            owner.SetSelection(chart.Source!.Day!.SelectRange(Start, Start.AddMinutes(5)));
            Assert.True(await owner.Prepare(false, Start, 2));
            chart.Play();
            // Hold the UI dispatcher until the replay worker has committed both later events.
            clock.Advance(TimeSpan.FromMilliseconds(2));
            Assert.True(SpinWait.SpinUntil(() => owner.Capture().Cursor?.Record == 4, TimeSpan.FromSeconds(5)));
            Assert.Equal(2, chart.Frame!.Cursor?.Record);

            var close = new VwapSettings(VwapPrice.Close);
            bool ready = false;
            void Observe()
            {
                if (study.ReplaySettings != close) return;
                ready |= study.Status == StudyStatus.Ready;
                if (!ready) return;
                Assert.Equal(StudyStatus.Ready, study.Status);
                Assert.Same(chart.Dataset, Assert.Single(view.Chart.Studies).Dataset);
                Assert.Equal(VwapDefinition.Calculate(chart.Dataset!, close, TestContext.Current.CancellationToken).Values,
                    Assert.IsType<VwapResult>(study.Result).Values);
            }
            chart.Studies.Changed += Observe;
            chart.Changed += Observe;
            chart.Studies.Apply(study, JsonSerializer.SerializeToElement(close), new());
            await chart.Studies.Pending;
            owner.Refresh();
            await Until(() => chart.Frame?.Cursor?.Record == 4 && study.Status == StudyStatus.Ready);
            Observe();
            Assert.True(ready);
            Assert.Equal(599m / 6, chart.Frame!.Vwaps[close].Result!.Values[^1]);
            Assert.Same(chart.Frame.Vwaps[close].Result, study.Result);
            chart.Studies.Changed -= Observe;
            chart.Changed -= Observe;
        }
        finally { window.Close(); chart.Close(); dir.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetiringTheRecordingDiscardsAnOutstandingDetailPublication(bool close)
    {
        using var fixture = new SyntheticMboFile(singleContract: true);
        fixture.Row('T', price: 99, size: 2);
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "invented.mbo.dbn.zst");
        var token = TestContext.Current.CancellationToken;
        var bytes = fixture.Compress();
        await File.WriteAllBytesAsync(path, bytes, token);
        var picker = new ReplacePicker();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var doc = new ChartDocument(Guid.NewGuid(), picker: picker, prepareFootprints: async (day, _, stop) =>
        {
            using var stream = new MemoryStream(bytes);
            var result = day.PrepareFootprints(new DatabentoMboReader(stream), day.Revision, stop);
            started.SetResult(stop);
            await finish.Task;
            returned.SetResult();
            return result;
        });
        try
        {
            var reference = new CsvInputReference(path, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
                bytes.Length, "SYN", 7);
            await doc.RestoreAsync(doc.Capture() with { Input = reference });
            doc.RequestFootprints();
            var lifetime = await started.Task.WaitAsync(token);
            picker.Text = "invalid";
            await doc.Session.OpenAsync();
            Assert.NotNull(doc.Session.Error);
            Assert.False(lifetime.IsCancellationRequested);
            if (close) doc.Close();
            else
            {
                picker.Text = "ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol\n" +
                    "2026-11-02T13:30:00Z,33,1,9,3,3,3,3,1,ESH2027";
                await doc.Session.OpenAsync();
                Assert.Null(doc.Session.Error);
            }
            Assert.True(lifetime.IsCancellationRequested);
            finish.SetResult();
            await returned.Task.WaitAsync(token);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            Assert.Null(doc.Footprints);
            Assert.Null(doc.Source?.Day);
        }
        finally { finish.TrySetResult(); doc.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task ReprojectSelectedRangeAndReplayAFormingH4BeforePreparingHistoricalDetail()
    {
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(start, singleContract: true, end: start + 8 * 3600 * Second);
        fixture.Row('T', 'B', price: 100, size: 2, eventTime: start);
        fixture.Row('T', 'A', price: 100, size: 3, flags: 0, eventTime: start);
        fixture.Row('F', price: 100, size: 1, flags: 0, eventTime: start);
        fixture.Row('F', price: 100, size: 2, eventTime: start);
        fixture.Row('T', price: 101, size: 1, eventTime: start + Second);
        fixture.Row('N', eventTime: start + 300 * Second);
        fixture.Row('T', 'A', price: 100, size: 8, eventTime: start + Second);
        fixture.Row('T', 'B', price: 102, size: 16, eventTime: start + 600 * Second);
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "invented.mbo.dbn.zst");
        await File.WriteAllBytesAsync(path, fixture.Compress(), TestContext.Current.CancellationToken);
        var doc = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        var independent = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        try
        {
            await doc.Session.OpenAsync();
            await independent.Session.OpenAsync();
            Assert.Equal(ChartTimeframe.M5, doc.Source!.Timeframe);
            await doc.BeginPick(RangePick.First);
            doc.Pick(doc.Dataset!.Bars[0]);
            doc.Pick(doc.Dataset.Bars[0]);
            var range = doc.Selection!;
            Assert.Equal((Start, Start.AddMinutes(5)), (range.StartUtc, range.EndUtc));
            foreach (var next in new[] { RangePick.First, RangePick.AdjustStart, RangePick.AdjustEnd })
            {
                doc.SetTimeframe(ChartTimeframe.M5);
                await doc.BeginPick(RangePick.First);
                doc.Pick(doc.Dataset!.Bars[^1]);
                Assert.NotEqual(range, doc.Selection);
                await doc.BeginPick(RangePick.AdjustEnd);
                await doc.BeginPick(next);
                doc.SetTimeframe(ChartTimeframe.H4);
                Assert.Equal(RangePick.None, doc.Picking);
                Assert.Equal(range, doc.Selection);
            }
            Assert.Null(doc.Footprints);
            Assert.Equal(ChartTimeframe.M5, independent.Source!.Timeframe);

            var study = independent.Studies.Add(VwapDefinition.Id);
            await independent.Studies.Pending;
            independent.Studies.Apply(study, JsonSerializer.SerializeToElement(new VwapSettings(AnchorUtcTicks: Start.Ticks)), new(), true);
            await independent.Studies.Pending;
            var binding = study.Saved.AnchorInput;
            independent.SetTimeframe(ChartTimeframe.H4);
            await independent.Studies.Pending;
            Assert.Equal(StudyStatus.Error, study.Status);
            Assert.Equal(binding, study.Saved.AnchorInput);
            independent.SetTimeframe(ChartTimeframe.M5);
            await independent.Studies.Pending;
            Assert.Equal(StudyStatus.Ready, study.Status);

            var clock = new ManualClock();
            using var run = new ChartReplay(doc.Source, path, range, clock);
            await clock.FirstWait.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var opening = run.Prepared!;
            var zero = opening.Footprints!;
            Assert.Null(zero.AsOf);
            Assert.Empty(zero.At(Start).Rows);
            run.Pause();
            var paused = run.Snapshot();
            Assert.Equal(4, paused.Footprints!.AsOf?.Record);
            Assert.Equal(5, paused.Dataset!.Bars[0].Volume);
            Assert.Equal(new FootprintLevel(100_000_000_000, 2, 3, 0), Assert.Single(paused.Footprints.At(Start).Rows));
            run.Resume();
            clock.Advance(TimeSpan.FromMinutes(5));
            await run.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            var ended = run.Snapshot();
            Assert.Equal(5, ended.Cursor?.Record);
            Assert.False(ended.Intervals!.Single().IsClosed);
            Assert.Equal(6, ended.Dataset!.Bars[0].Volume);
            Assert.Equal(1, ended.Footprints!.At(Start).Rows[1].UnknownVolume);
            Assert.Single(paused.Footprints.At(Start).Rows);
            Assert.Empty(zero.At(Start).Rows);
            doc.Play();
            await Until(() => doc.Frame?.Cursor?.Record >= 4);
            doc.Pause();
            doc.RequestFootprints();
            Assert.Equal(doc.Frame!.Cursor, doc.Footprints!.AsOf);
            doc.SetTimeframe(ChartTimeframe.M1);
            Assert.Equal(ChartTimeframe.H4, doc.Source.Timeframe);
            doc.Stop();
            Assert.Empty(doc.Footprints!.At(Start).Rows);
            doc.Overview();
            doc.RequestFootprints();
            await Until(() => doc.Footprints is not null);
            var history = doc.Footprints!;
            Assert.Equal(8, history.AsOf?.Record);
            Assert.Equal(30, doc.Dataset!.Bars[0].Volume);
            Assert.Equal(11, history.At(Start).Rows[0].SellVolume);
            foreach (var tf in ChartTimeframes.Choices)
            {
                doc.SetTimeframe(tf);
                doc.RequestFootprints();
                await Until(() => doc.Footprints is not null);
                Assert.Equal(range, doc.Selection);
                Assert.Equal(tf.Width(), doc.Dataset!.Interval);
                Assert.Equal(tf.Width(), doc.Footprints!.Interval);
            }
            Assert.Same(history, doc.Footprints);
            await independent.RestoreAsync(doc.Capture());
            Assert.Equal(ChartTimeframe.H4, independent.Source!.Timeframe);
            Assert.Null(independent.Selection);
        }
        finally { doc.Close(); independent.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task ColdOverviewFootprintsStillRequireAnExplicitRequestAfterReplayPreparationFails()
    {
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(start, singleContract: true, end: start + 8 * 3600 * Second);
        fixture.Row('T', 'B', price: 100, size: 2, eventTime: start, receiveTime: start);
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "cold-overview.mbo.dbn.zst");
        var bytes = fixture.Compress();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(path, bytes, token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var document = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path), prepareFootprints: async (day, _, stop) =>
        {
            started.SetResult();
            await finish.Task.WaitAsync(stop);
            using var stream = new MemoryStream(bytes);
            return day.PrepareFootprints(new DatabentoMboReader(stream), day.Revision, stop);
        });
        var view = new ChartView(document);
        var window = new Window { Width = 1000, Height = 750, Content = view };
        try
        {
            window.Show();
            await document.Session.OpenAsync();
            var bar = Assert.Single(document.Dataset!.Bars);
            await document.BeginPick(RangePick.First);
            document.Pick(bar);
            document.Pick(bar);
            await File.WriteAllTextAsync(path, "changed bytes", token);

            var status = WorkspaceTestUi.Toolbar(view).FindControl<TextBlock>("FootprintStatus")!;
            string? preparingStatus = null;
            bool? startedDuringPreparation = null;
            document.Changed += ZoomDuringPreparation;
            document.Play();
            Assert.Equal("Waiting for the first replay frame…", preparingStatus);
            Assert.False(startedDuringPreparation);

            await Until(() => document.Frame?.State == PlaybackState.Failed);
            Assert.False(started.Task.IsCompleted);
            Assert.Contains("Load footprint detail", status.Text);
            document.RequestFootprints();
            await Until(() => started.Task.IsCompleted);
            Assert.Equal("Preparing footprint detail…", status.Text);
            finish.SetResult();
            await Until(() => view.Chart.ShowingFootprints);

            void ZoomDuringPreparation()
            {
                if (document.Frame?.State != PlaybackState.Preparing) return;
                document.Changed -= ZoomDuringPreparation;
                document.SetViewport(new(Start.Ticks, Start.AddMinutes(5).Ticks), new(99.95m, 100.05m));
                window.UpdateLayout();
                preparingStatus = status.Text;
                startedDuringPreparation = started.Task.IsCompleted;
            }
        }
        finally { window.Close(); document.Close(); directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task NarrowWorkspaceKeepsItsPlotSizeWhenFootprintStatusChanges()
    {
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(start, singleContract: true, end: start + 8 * 3600 * Second);
        fixture.Row('T', 'B', price: 100, size: 2, eventTime: start, receiveTime: start);
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "narrow.mbo.dbn.zst");
        await File.WriteAllBytesAsync(path, fixture.Compress(), TestContext.Current.CancellationToken);
        var doc = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        var view = new ChartView(doc);
        var window = new Window { Width = 350, Height = 550, Content = view };
        try
        {
            window.Show();
            await doc.Session.OpenAsync();
            Assert.Null(doc.Session.Error);
            Assert.Single(doc.Dataset!.Bars);
            window.UpdateLayout();
            var plotSize = view.Chart.Bounds.Size;
            var status = WorkspaceTestUi.Toolbar(view).FindControl<TextBlock>("FootprintStatus")!;
            Assert.True(string.IsNullOrEmpty(status.Text));
            doc.SetViewport(new(Start.Ticks, Start.AddMinutes(5).Ticks), new(99.95m, 100.05m));
            var load = view.Chart.ContextMenu!.Items.OfType<MenuItem>().Single(i => i.Header as string == "Load footprint detail");
            Assert.True(load.IsEnabled);
            load.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => view.Chart.ShowingFootprints && status.Text?.Contains("Bid × Ask") == true);
            Assert.False(load.IsEnabled);
            window.UpdateLayout();
            Assert.Equal(plotSize, view.Chart.Bounds.Size);
            doc.FitToData();
            await Until(() => string.IsNullOrEmpty(status.Text));
            window.UpdateLayout();
            Assert.Equal(plotSize, view.Chart.Bounds.Size);
        }
        finally { window.Close(); doc.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task ChartRangeTransportPublishesOnlyDueCompleteEventsAndMatchesHeadlessBars()
    {
        var stop = TestContext.Current.CancellationToken;
        var ticks = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(ticks - Second, singleContract: true, symbol: "ESZ3");
        fixture.Row('R', eventTime: ticks - Second);
        fixture.Row('T', price: 98, size: 1, eventTime: ticks - Second);
        fixture.Row('A', 'B', 1, 99, 4, eventTime: ticks); // book only
        fixture.Row('T', price: 100, size: 3, flags: 0, eventTime: ticks + 2 * Second);
        fixture.Row('N', eventTime: ticks + 2 * Second, receiveTime: ticks + 60 * Second);
        fixture.Row('T', price: 101, size: 1, eventTime: ticks + 300 * Second);
        fixture.Row('T', price: 96, size: 2, eventTime: ticks + Second); // late correction
        fixture.Row('T', price: 999, size: 40, eventTime: ticks + 600 * Second); // exclusive end
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "synthetic.mbo.dbn.zst");
        await File.WriteAllBytesAsync(path, fixture.Compress(), stop);
        SyntheticDefinition.Write(Path.Combine(directory.FullName, "invented.definition.dbn"), "ESZ3", 7,
            2023, 12, ticks - Second, 500_000_000);
        var picker = new LocalPicker(path);
        var document = new ChartDocument(Guid.NewGuid(), picker: picker);
        var independent = new ChartDocument(Guid.NewGuid());
        var view = new ChartView(document);
        var window = new Window { Width = 1000, Height = 750, Content = view };
        window.Show();
        try
        {
            await document.Session.OpenAsync();
            Assert.Null(document.Session.Error);
            var source = document.Session.Source!;
            Assert.Equal(0.5m, source.Overview!.Instrument.TickSize);
            Assert.Equal(source.Instrument, view.Chart.Dataset!.Instrument);
            Assert.Contains("Databento · mbo · synthetic.mbo.dbn.zst", source.Summary(source.Intervals));
            Assert.Equal(7, source.Intervals.Single(i => i.StartUtc == Start).CorrectionRecord);
            await document.BeginPick(RangePick.First);
            document.Pick(source.Overview!.Bars[1]);
            var single = document.Selection!;
            Assert.Equal(TimeSpan.FromMinutes(5), single.EndUtc - single.StartUtc);
            document.Pick(source.Overview.Bars[2]);
            var range = document.Selection!;
            Assert.Equal((Start, Start.AddMinutes(10), 2L, 7L), (range.StartUtc, range.EndUtc, range.BeforeRecord, range.ThroughRecord));
            await independent.RestoreAsync(document.Capture());
            Assert.Equal(document.Session.InputReference, independent.Session.InputReference);
            Assert.Equal(source.Instrument, independent.Dataset!.Instrument);
            Assert.Null(independent.Selection);
            using var input = File.OpenRead(path);
            using var reference = new MarketDataSession(new DatabentoMboReader(input));
            reference.RunToEnd();
            var clock = new ManualClock();
            using var run = new ChartReplay(source, path, range, clock);
            await Check(3);
            clock.Advance(TimeSpan.FromSeconds(1));
            run.Pause();
            var held = run.Snapshot();
            Assert.Equal(Start.AddSeconds(1), held.Clock);
            clock.Advance(TimeSpan.FromSeconds(59));
            Assert.Equal(held, run.Snapshot());
            run.Resume();
            clock.Advance(TimeSpan.FromMilliseconds(999));
            Assert.Equal(3, run.Snapshot().Cursor!.Value.Record);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            await Check(5);
            Assert.Equal(3, run.Snapshot().Dataset!.Bars[^1].Volume);
            clock.Advance(TimeSpan.FromSeconds(298));
            await Check(7);
            clock.Advance(TimeSpan.FromMinutes(5));
            await run.Completion.WaitAsync(TimeSpan.FromSeconds(5), stop);
            Assert.Equal(PlaybackState.Ended, run.Snapshot().State);
            await Check(7);
            Assert.Equal(2, run.Prepared!.Cursor!.Value.Record);
            Assert.Single(run.Prepared.Dataset!.Bars);
            Assert.Equal(source.Instrument, run.Prepared.Dataset.Instrument);
            Assert.Equal(source.Instrument, run.Snapshot().Dataset!.Instrument);

            var study = document.Studies.Add(VwapDefinition.Id);
            await document.Studies.Pending;
            document.Studies.Apply(study, JsonSerializer.SerializeToElement(new VwapSettings(AnchorUtcTicks: Start.Ticks)), new(), true);
            await document.Studies.Pending;
            Assert.Equal(StudyStatus.Ready, study.Status);
            window.UpdateLayout();
            var chart = view.Chart;
            var plot = chart.PreparedLayout!.Plot;
            var priceAxis = chart.TranslatePoint(new(plot.Right + 8, plot.Center.Y), window)!.Value;
            window.MouseDown(priceAxis, MouseButton.Left);
            window.MouseMove(priceAxis + new Vector(0, -60), RawInputModifiers.LeftMouseButton);
            window.MouseUp(priceAxis + new Vector(0, -60), MouseButton.Left);
            var manual = chart.ManualPriceRange;
            Assert.NotNull(manual);
            Assert.Equal(range, document.Selection);
            document.Play();
            await Until(() => document.Frame?.Cursor?.Record == 3);
            document.Pause();
            var first = document.Frame!;
            Assert.Equal(manual, chart.ManualPriceRange);
            var barsBefore = first.Dataset!.Bars.ToArray();
            window.UpdateLayout();
            var center = chart.TranslatePoint(chart.PreparedLayout!.Plot.Center, window)!.Value;
            window.MouseWheel(center, new(0, 2), RawInputModifiers.Control);
            Assert.Equal(manual, chart.ManualPriceRange);
            window.MouseWheel(center, new(0, -4.5));
            Assert.True(chart.VisibleTimeRange!.StartUtcTicks < document.Extent!.StartUtcTicks);
            Assert.NotEqual(manual, chart.ManualPriceRange);
            window.MouseDown(center, MouseButton.Left);
            window.MouseMove(center + new Vector(20, 30), RawInputModifiers.LeftMouseButton);
            window.MouseUp(center + new Vector(20, 30), MouseButton.Left);
            var shifted = chart.ManualPriceRange;
            var shiftedTime = chart.VisibleTimeRange;
            Assert.NotEqual(manual, shifted);
            Assert.Equal(first.Cursor, document.Frame!.Cursor);
            Assert.Equal(barsBefore, chart.Dataset!.Bars);
            Assert.Equal(range, document.Selection);
            await document.Studies.Pending;
            Assert.Equal(StudyStatus.WaitingForData, study.Status);
            Assert.Empty(document.Studies.Visuals);
            document.Stop();
            Assert.Equal(2, document.Frame!.Cursor!.Value.Record);
            document.Play();
            await Until(() => document.Frame?.Cursor?.Record == 3);
            document.Pause();
            Assert.Equal(first.Cursor, document.Frame!.Cursor);
            var manager = new IndicatorManager(document);
            manager.Show();
            manager.Select(study);
            manager.UpdateLayout();
            var color = manager.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "VwapColor");
            color.Text = "#123456";
            var anchor = manager.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "VwapAnchor");
            Assert.Contains("unavailable", anchor.SelectedItem!.ToString());
            document.Play();
            await Until(() => document.Frame?.Cursor?.Record == 5);
            Assert.Equal(shifted, chart.ManualPriceRange);
            Assert.Equal(shiftedTime, chart.VisibleTimeRange);
            Assert.Equal(document.Frame!.Dataset!.Bars, chart.Dataset!.Bars);
            await document.Studies.Pending;
            Assert.Equal(StudyStatus.Ready, study.Status);
            Assert.Equal(100, Assert.IsType<VwapResult>(study.Result).Values[^1]);
            Assert.Same(color, manager.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "VwapColor"));
            Assert.Equal("#123456", color.Text);
            Assert.NotEqual(color.Text, study.Saved.Appearance.Color);
            Assert.Contains("12:00:00", anchor.SelectedItem!.ToString());
            manager.Close();
            await document.BeginPick(RangePick.AdjustEnd);
            document.Pick(source.Overview.Bars[1]);
            Assert.Equal(single, document.Selection);
            Assert.Null(document.Frame);
            Assert.Same(source.Overview, document.Dataset);
            Assert.Null(independent.Frame);
            document.Play();
            document.Close();
            Assert.Null(document.Dataset);
            Assert.Null(document.Frame);

            async Task Check(long record)
            {
                await Until(() => run.Snapshot().Cursor?.Record == record);
                var actual = run.Snapshot();
                var direct = reference.ReadTimeBars(FiveMinuteBars.Width, Start.AddMinutes(-5), range.EndUtc, record);
                Assert.Equal(direct.Bars.Select(i => i.Values).OfType<Bar>(), actual.Dataset!.Bars);
                Assert.Equal(direct.Bars, actual.Intervals!.Where(i => i.StartUtc >= Start.AddMinutes(-5)));
                Assert.Equal(direct.AsOf, actual.Cursor);
                Assert.Equal(direct.AsOf, actual.Footprints!.AsOf);
                foreach (var bar in direct.Bars)
                    Assert.Equal(reference.ReadFootprint(direct.Interval, bar.StartUtc, record).Levels,
                        actual.Footprints.At(bar.StartUtc).Rows);
                Assert.Equal(new BookLevel(99_000_000_000, 4), actual.Bid);
            }
        }
        finally { window.Close(); independent.Close(); document.Close(); directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task FractionalTickWatermarkPublishesOnFirstDuePlaybackTick()
    {
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(start, singleContract: true);
        fixture.Row('R', eventTime: start);
        fixture.Row('T', price: 100, size: 4, eventTime: start + 99);
        fixture.Row('T', price: 101, size: 2, eventTime: start + 100);
        var dir = Directory.CreateTempSubdirectory();
        string path = Path.Combine(dir.FullName, "fractional.dbn.zst");
        var stop = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(path, fixture.Compress(), stop);
        var document = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        try
        {
            await document.Session.OpenAsync();
            var source = document.Session.Source!;
            var range = source.Day!.SelectRange(Start, Start.AddMinutes(5));
            var clock = new ManualClock();
            using var replay = new ChartReplay(source, path, range, clock);
            await clock.FirstWait.Task.WaitAsync(TimeSpan.FromSeconds(5), stop);
            Assert.Equal(1, replay.Snapshot().Cursor?.Record);
            Assert.Null(replay.Snapshot().Dataset);
            clock.Advance(TimeSpan.FromTicks(1));
            await Until(() => replay.Snapshot().Cursor?.Record == 3);
            Assert.Equal(6, replay.Snapshot().Dataset!.Bars.Single().Volume);
            clock.Advance(FiveMinuteBars.Width);
            await replay.Completion.WaitAsync(TimeSpan.FromSeconds(5), stop);
        }
        finally { document.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task ReplayKeepsVerifiedBytesWhenTheOriginalFileIsRewrittenInPlace()
    {
        var token = TestContext.Current.CancellationToken;
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        byte[] Recording(uint tradeSize)
        {
            using var fixture = new SyntheticMboFile(start, singleContract: true);
            fixture.Row('R', eventTime: start, receiveTime: start);
            // Keep the final trade beyond the decoder's compressed read-ahead.
            var random = new Random(2026);
            for (int i = 0; i < 50_000; i++)
                fixture.Row('N', order: (ulong)random.NextInt64(), eventTime: start + Second, receiveTime: start + Second);
            fixture.Row('T', price: 123, size: tradeSize, eventTime: start + 2 * Second, receiveTime: start + 2 * Second);
            return fixture.Compress();
        }

        var dir = Directory.CreateTempSubdirectory();
        string path = Path.Combine(dir.FullName, "rewritten.mbo.dbn.zst");
        var document = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        try
        {
            await File.WriteAllBytesAsync(path, Recording(1), token);
            await document.Session.OpenAsync();
            var source = document.Session.Source!;
            Assert.Equal(1L, Assert.Single(source.Overview!.Bars).Volume);
            var range = source.Day!.SelectRange(Start, Start.AddMinutes(5));
            var clock = new ManualClock();
            using var replay = new ChartReplay(source, path, range, clock);
            await clock.FirstWait.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            replay.Pause();
            Assert.Equal(1, replay.Snapshot().Cursor!.Value.Record);
            await File.WriteAllBytesAsync(path, Recording(9), token);
            replay.Resume();
            clock.Advance(FiveMinuteBars.Width);
            await replay.Completion.WaitAsync(TimeSpan.FromSeconds(10), token);
            var frame = replay.Snapshot();
            Assert.Equal(PlaybackState.Ended, frame.State);
            Assert.Equal(50_002, frame.Cursor!.Value.Record);
            Assert.Equal(source.Overview.Bars[0], Assert.Single(frame.Dataset!.Bars));

            using var reopened = new ChartReplay(source, path, range, clock);
            await reopened.Completion.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal(PlaybackState.Failed, reopened.Snapshot().State);
            Assert.Contains("recording changed", reopened.Snapshot().Error);
            Assert.Null(reopened.Prepared);
        }
        finally { document.Close(); dir.Delete(true); }
    }

    private static async Task<WorkspaceSource> LoadRecording(string path,
        Func<IReadOnlyList<RecordedContract>, Task<RecordedContract?>>? choose = null)
    {
        var result = await RecordingSelection.LoadAsync([path], null, null, choose ?? (_ => throw new InvalidOperationException()),
            new Progress<string>(), TestContext.Current.CancellationToken);
        return Assert.IsType<WorkspaceSource>(result.Source);
    }

    private static async Task<WorkspaceSource> LoadRecording(byte[] bytes, uint? instrument = null)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "synthetic.mbo.dbn.zst");
            File.WriteAllBytes(path, bytes);
            return await LoadRecording(path, choices => Task.FromResult<RecordedContract?>(choices.Single(c => c.Id == instrument)));
        }
        finally { dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task MidnightArrivalKeepsItsExchangeDateAndDoesNotInflateTheOpeningCandle()
    {
        var midnight = new DateTimeOffset(Start.UtcDateTime.Date, TimeSpan.Zero);
        ulong start = (ulong)(midnight - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(start, singleContract: true, end: start + 86_400 * Second);
        fixture.Row('R', eventTime: start, receiveTime: start);
        fixture.Row('T', price: 100, size: 1, eventTime: start - 25, receiveTime: start + 100);
        fixture.Row('T', price: 110, size: 3, eventTime: start + 1_000, receiveTime: start + 1_100);
        using var input = new MemoryStream(fixture.Compress());
        var source = await LoadRecording(input.ToArray());
        var candle = Assert.Single(source!.Overview!.Bars);
        Assert.Equal((midnight, 3L, 110m), (candle.StartUtc, candle.Volume, candle.Close));
        input.Position = 0;
        using var replay = new MarketDataSession(new DatabentoMboReader(input));
        replay.RunToEnd();
        var prior = replay.ReadTimeBars(FiveMinuteBars.Width, midnight - FiveMinuteBars.Width, midnight);
        Assert.Equal(1, prior.Bars.Single().Volume);
    }

    [AvaloniaTheory]
    [InlineData(true, 60, 60, "[2023-11-14T12:00:00Z, 2023-11-14T13:00:00Z) UTC")]
    [InlineData(false, 60, 65, "Last indexed record 2023-11-14T13:00:00Z · exclusive end unknown")]
    [InlineData(false, 0, 5, "Last indexed record 2023-11-14T12:00:00Z · exclusive end unknown")]
    public async Task RecordingSummaryDistinguishesExclusiveEndFromLastIndexedRecord(
        bool hasEnd, int boundaryMinutes, int fittedMinutes, string coverageText)
    {
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        ulong boundary = start + (ulong)boundaryMinutes * 60 * Second;
        using var fixture = new SyntheticMboFile(start, singleContract: true, end: hasEnd ? boundary : null);
        ulong tradeTime = hasEnd ? boundary - 1 : boundary;
        fixture.Row('T', price: 100, size: 1, eventTime: tradeTime, receiveTime: tradeTime);
        using var input = new MemoryStream(fixture.Compress());
        var source = await LoadRecording(input.ToArray());
        Assert.Contains(coverageText, source!.Summary(source.Intervals));
        Assert.Equal(Start.AddMinutes(fittedMinutes).Ticks, source.Extent.EndUtcTicks);
        Assert.Equal(Start.AddMinutes(fittedMinutes - 5), Assert.Single(source.Overview!.Bars).StartUtc);
    }

    [AvaloniaFact]
    public async Task ObservedFileEndIncludesOtherContractsWithoutCertifyingSelectedTradeCoverage()
    {
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        ulong last = start + 3600 * Second;
        using var fixture = new SyntheticMboFile(start);
        fixture.Row('T', price: 100, size: 1, eventTime: start, receiveTime: start);
        fixture.Row('T', price: 150, size: 7, instrument: 8, eventTime: last - 1, receiveTime: last);
        using var input = new MemoryStream(fixture.Compress());
        foreach (uint selected in new uint[] { 7, 8, 7 })
        {
            var source = await LoadRecording(input.ToArray(), selected);
            Assert.Null(source!.ExclusiveEnd);
            Assert.Equal(Start.AddHours(1), source.LastIndexedRecord?.ToDateTimeOffset());
            Assert.Equal(Start.AddMinutes(65).Ticks, source.Extent.EndUtcTicks);
            Assert.Equal(TradeCoverageStatus.Missing, source.Intervals[^1].Coverage);
            var candle = Assert.Single(source.Overview!.Bars);
            Assert.Equal(selected == 7 ? Start : Start.AddMinutes(55), candle.StartUtc);
            if (selected == 7) Assert.All(source.Intervals.Skip(1), interval => Assert.Null(interval.Volume));
        }
    }

    [AvaloniaFact]
    public async Task MissingFileIndexAndEndLeaveTheEndUnknown()
    {
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(start, singleContract: true);
        fixture.Row('T', price: 100, size: 2, eventTime: start + Second, receiveTime: ulong.MaxValue);
        using var input = new MemoryStream(fixture.Compress());
        var source = await LoadRecording(input.ToArray());
        Assert.Null(source!.ExclusiveEnd);
        Assert.Null(source.LastIndexedRecord);
        Assert.Contains("end unknown", source.Summary(source.Intervals));
        Assert.Equal(2, source.Overview!.Bars.Single().Volume);
    }

    [AvaloniaTheory]
    [InlineData(true, false, false, 60, false)]
    [InlineData(false, false, false, 60, false)]
    [InlineData(true, true, false, 60, false)]
    [InlineData(true, true, false, 240, true)]
    [InlineData(true, false, true, 240, true)]
    public async Task DefinitionMustCoverAllTradesWhenTheReceiveIndexIsIncomplete(
        bool firstIndexed, bool lastIndexed, bool declaredEnd, uint changeSeconds, bool verified)
    {
        var stop = TestContext.Current.CancellationToken;
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "invented.mbo.dbn.zst");
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "opening.definition.dbn"), "ESZ3", 7,
                2023, 12, start, 250_000_000);
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "update.definition.dbn"), "ESZ3", 7,
                2023, 12, start + changeSeconds * Second, 500_000_000, action: 'M');
            using var fixture = new SyntheticMboFile(start, singleContract: true,
                end: declaredEnd ? start + 181 * Second : null, symbol: "ESZ3");
            fixture.Row('T', price: 100, size: 2, eventTime: start + Second,
                receiveTime: firstIndexed ? start + Second : ulong.MaxValue);
            fixture.Row('T', price: 105, size: 4, eventTime: start + 180 * Second,
                receiveTime: lastIndexed ? start + 180 * Second : ulong.MaxValue);
            await File.WriteAllBytesAsync(path, fixture.Compress(), stop);
            for (int open = 0; open < 2; open++)
            {
                if (!verified)
                {
                    var error = await Assert.ThrowsAsync<InvalidDataException>(() => LoadRecording(path));
                    Assert.Contains("Conflicting tick sizes", error.Message);
                    Assert.Contains(path, error.Message);
                    continue;
                }
                var source = await LoadRecording(path);
                Assert.Equal(0.25m, source.Overview!.Instrument.TickSize);
                Assert.Equal(new Bar(Start, FiveMinuteBars.Width, 100, 105, 100, 105, 6), Assert.Single(source.Overview.Bars));
            }
        }
        finally { dir.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData(null, 1)]
    [InlineData(300, 1)]
    [InlineData(301, 2)]
    public async Task ShortRecordingFitsCoveredM5BucketsAndRetainsNanosecondBoundaries(int? declaredEndSeconds, int count)
    {
        ulong at = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        ulong first = at + 20 * Second + 123_456_789;
        ulong? end = declaredEndSeconds.HasValue ? at + (ulong)declaredEndSeconds.Value * Second : null;
        using var file = new SyntheticMboFile(first, singleContract: true, end: end);
        file.Row('R', eventTime: first, receiveTime: first);
        file.Row('T', price: 100, size: 1, eventTime: first + 25 * Second, receiveTime: first + 25 * Second);
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "short.mbo.dbn.zst");
        await File.WriteAllBytesAsync(path, file.Compress(), TestContext.Current.CancellationToken);
        var chart = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        try
        {
            await chart.Session.OpenAsync();
            Assert.Null(chart.Session.Error);
            var source = chart.Session.Source!;
            Assert.Equal(count, source.Intervals.Count);
            Assert.Equal(Start.Ticks, chart.VisibleTimeRange!.StartUtcTicks);
            Assert.Equal(Start.AddMinutes(5 * count).Ticks, chart.VisibleTimeRange.EndUtcTicks);
            Assert.Contains("12:00:20.123456789", source.Summary(source.Intervals));
            if (!end.HasValue) Assert.Contains("12:00:45.123456789", source.Summary(source.Intervals));
        }
        finally { chart.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task BookOnlyPublicationClosesAQuietIntervalWithoutInventingPrices()
    {
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(start, singleContract: true);
        fixture.Row('R', eventTime: start);
        fixture.Row('N', eventTime: start + 60 * Second);
        fixture.Row('N', eventTime: start + 300 * Second);
        var directory = Directory.CreateTempSubdirectory();
        string path = Path.Combine(directory.FullName, "quiet.mbo.dbn.zst");
        await File.WriteAllBytesAsync(path, fixture.Compress(), TestContext.Current.CancellationToken);
        var document = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        try
        {
            await document.Session.OpenAsync();
            var source = document.Session.Source!;
            var range = source.Day!.SelectRange(Start, Start.AddMinutes(10));
            var clock = new ManualClock();
            using var replay = new ChartReplay(source, path, range, clock);
            await Until(() => replay.Snapshot().Cursor?.Record == 1);
            clock.Advance(TimeSpan.FromMinutes(1));
            await Until(() => replay.Snapshot().Cursor?.Record == 2);
            var partial = replay.Snapshot();
            var first = partial.Intervals![^2];
            Assert.Equal(TradeCoverageStatus.Partial, first.Coverage);
            Assert.Null(first.Volume);
            clock.Advance(TimeSpan.FromMinutes(4));
            await Until(() => replay.Snapshot().Cursor?.Record == 3);
            var closed = replay.Snapshot();
            Assert.Null(closed.Dataset);
            Assert.True(closed.Intervals![^2].IsKnownQuiet);
            Assert.True(closed.Intervals[^2].IsClosed);
            Assert.Equal(0L, closed.Intervals[^2].Volume);
            Assert.Equal(TradeCoverageStatus.Missing, closed.Intervals[^1].Coverage);
            Assert.Null(closed.Intervals[^1].Volume);
            Assert.Equal(first, partial.Intervals[^2]);
            clock.Advance(TimeSpan.FromMinutes(5));
            await replay.Completion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally { document.Close(); directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task IndependentContractAndSupersededWorkersKeepTheirOwnCursorAndSource()
    {
        var stop = TestContext.Current.CancellationToken;
        ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(start);
        fixture.Row('T', price: 100, size: 3, eventTime: start);
        fixture.Row('T', price: 250, size: 1, instrument: 8, eventTime: start);
        fixture.Row('T', price: 101, size: 2, eventTime: start + 30 * Second);
        var dir = Directory.CreateTempSubdirectory();
        string path = Path.Combine(dir.FullName, "invented.dbn.zst");
        var bytes = fixture.Compress();
        await File.WriteAllBytesAsync(path, bytes, stop);
        var reference = new CsvInputReference(path, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), bytes.Length);
        var picker = new ReplacePicker();
        var first = new ChartDocument(Guid.NewGuid(), picker: picker);
        var other = new ChartDocument(Guid.NewGuid());
        try
        {
            var choice = await LoadRecording(path, options =>
                {
                    Assert.Equal([new("SYN", 7), new RecordedContract("OTHER", 8)], options);
                    return Task.FromResult<RecordedContract?>(options[1]);
                });
            Assert.Equal(250, choice!.Overview!.Bars.Single().Close);
            await first.RestoreAsync(first.Capture() with { Input = reference with { Symbol = "SYN", InstrumentId = 7 } });
            await other.RestoreAsync(other.Capture() with { Input = reference with { Symbol = "OTHER", InstrumentId = 8 } });
            foreach (var doc in new[] { first, other })
            {
                await doc.BeginPick(RangePick.First);
                doc.Pick(doc.Dataset!.Bars.Single());
                doc.Play();
                await Until(() => doc.Frame?.Cursor is not null);
                doc.Pause();
            }
            var held = first.Frame;
            var otherFrame = other.Frame;
            Assert.Equal(1, held!.Cursor!.Value.Record);
            Assert.Equal(2, otherFrame!.Cursor!.Value.Record);
            await first.Session.OpenAsync(); // canceled picker
            Assert.Same(held, first.Frame);
            picker.Text = "invalid";
            await first.Session.OpenAsync();
            Assert.NotNull(first.Session.Error);
            Assert.Same(held, first.Frame);

            first.Play();
            picker.Text = "ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol\n" +
                "2026-11-02T13:30:00Z,33,1,9,3,3,3,3,1,ESH2027";
            await first.Session.OpenAsync();
            Assert.Null(first.Session.Error);
            await Task.Delay(100, stop);
            Assert.Null(first.Frame);
            Assert.Null(first.Selection);
            Assert.Equal("ESH2027", first.Dataset!.Instrument.Symbol);
            Assert.Same(otherFrame.Dataset, other.Dataset);
            Assert.Equal(otherFrame, other.Frame);
        }
        finally { first.Close(); other.Close(); dir.Delete(true); }
    }

    private sealed class ReplacePicker : ICsvFilePicker
    {
        internal string? Text { get; set; }
        internal int Calls { get; private set; }
        public Task<CsvFile?> PickAsync()
        {
            Calls++;
            return Task.FromResult<CsvFile?>(Text is null ? null
                : new("invented.csv", () => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(Text)))));
        }
    }

    [AvaloniaTheory]
    [InlineData("ESZ3", true)]
    [InlineData("NQZ3", true)]
    [InlineData("CLZ3", false)]
    public async Task DefinitionWithoutExpirationCannotReviveAnOlderDeliveryMonth(string symbol, bool hasProductFallback)
    {
        var stop = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "invented.csv");
            ulong stale = (ulong)(Start.AddYears(-10) - DateTimeOffset.UnixEpoch).Ticks * 100;
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "stale.definition.dbn"), symbol, 7,
                2013, 12, stale, 500_000_000);
            await File.WriteAllTextAsync(path, FormattableString.Invariant($"""
                ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol
                {Start:O},33,1,7,100,101,99,100,2,{symbol}
                """), stop);
            using var input = File.OpenRead(path);
            using var file = new CsvFile(Path.GetFileName(path), () => Task.FromResult<Stream>(input), localPath: path);
            var source = await WorkspaceSource.LoadCsvAsync(input, file, null, null, _ => throw new InvalidOperationException(), stop);
            Assert.Null(source!.Instrument.ContractMonth);
            Assert.Equal(hasProductFallback ? 0.25m : (decimal?)null, source.Overview!.Instrument.TickSize);

            var current = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "current.definition.dbn"), symbol, 7,
                2023, 12, current - Second, 10_000_000, expiration: current + 86_400 * Second);
            input.Position = 0;
            var reopened = await WorkspaceSource.LoadCsvAsync(input, file, null, null, _ => throw new InvalidOperationException(), stop);
            Assert.Equal(new DateOnly(2023, 12, 1), reopened!.Instrument.ContractMonth);
            Assert.Equal(0.01m, reopened.Overview!.Instrument.TickSize);
        }
        finally { dir.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task CsvContractsWithDisjointMinutesShareTheFileExtent(int lastMinute)
    {
        var first = Start.AddMinutes(1);
        var last = Start.AddHours(1).AddMinutes(lastMinute);
        var csv = FormattableString.Invariant($"""
            ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol
            {first:O},33,1,7,100,100,100,100,2,ESZ6
            {last:O},33,1,8,105,105,105,105,3,NQH2027
            """);
        foreach (var (id, start, price, volume) in new[] { (7u, Start, 100, 2), (8u, Start.AddHours(1), 105, 3) })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            var file = new CsvFile("invented.csv", () => Task.FromResult<Stream>(input));
            var source = await WorkspaceSource.LoadCsvAsync(input, file, null, null,
                choices => Task.FromResult<RecordedContract?>(choices.Single(c => c.Id == id)), TestContext.Current.CancellationToken);
            Assert.NotNull(source);
            Assert.Contains("Databento · ohlcv-1m · invented.csv", source.Summary(source.Intervals));
            Assert.Equal(first, source.CoverageStart.ToDateTimeOffset());
            Assert.Equal(last.AddMinutes(1), source.ExclusiveEnd!.Value.ToDateTimeOffset());
            Assert.Equal(Start.Ticks, source.Extent.StartUtcTicks);
            Assert.Equal(Start.AddMinutes(65).Ticks, source.Extent.EndUtcTicks);
            Assert.Equal(TradeCoverageStatus.Partial, Assert.Single(source.Intervals).Coverage);
            Assert.Equal(new Bar(start, FiveMinuteBars.Width, price, price, price, price, volume), Assert.Single(source.Overview!.Bars));
        }
    }

    [AvaloniaFact]
    public async Task CsvContractChoiceAndLegacyReferenceRestoreUseVerifiedIdentity()
    {
        const string csv = """
            ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol
            2026-11-02T13:30:00Z,33,1,7,100,100,100,100,2,ESZ6
            2026-11-02T13:30:00Z,33,1,8,105,105,105,105,3,NQH2027
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var file = new CsvFile("invented.csv", () => Task.FromResult<Stream>(input));
        var selected = await WorkspaceSource.LoadCsvAsync(input, file, null, null, choices =>
        {
            Assert.Equal([new("ESZ6", 7), new RecordedContract("NQH2027", 8)], choices);
            return Task.FromResult<RecordedContract?>(choices[1]);
        }, default);
        Assert.Equal(new DateOnly(2027, 3, 1), selected!.Instrument.ContractMonth);
        Assert.Equal(3, selected.Overview!.Bars.Single().Volume);
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "legacy.csv");
        var document = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        var view = new ChartView(document);
        var window = new Window { Content = view };
        window.Show();
        try
        {
            await File.WriteAllTextAsync(path, csv[..csv.LastIndexOf('\n')], TestContext.Current.CancellationToken);
            await document.Session.OpenAsync();
            Assert.Null(document.Dataset!.Instrument.ContractMonth);
            Assert.False(document.CanPinPrice);
            var explanation = WorkspaceTestUi.Toolbar(view).FindControl<TextBlock>("SourceHint")!;
            Assert.True(explanation.IsVisible);
            Assert.Contains("resting liquidity require the underlying MBO", explanation.Text);
            var saved = document.Capture();
            // Shape written before contract choice and automatic identity resolution.
            var legacy = saved with { Input = saved.Input! with { Symbol = null, InstrumentId = null }, InputContractYear = 2036 };
            await document.RestoreAsync(legacy);
            Assert.Equal(new DateOnly(2036, 12, 1), document.Dataset!.Instrument.ContractMonth);
            Assert.Equal("7", document.Dataset.Source.InstrumentId);
        }
        finally { window.Close(); document.Close(); directory.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData("NQZ2023")]
    [InlineData("NQZ3")]
    public async Task RestoringVerifiedCsvPreservesThePreTickStudyBindingWhenDefinitionsChange(string symbol)
    {
        string csv = $"""
            ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol
            2023-11-14T12:00:00Z,33,1,7,100,101,99,100,2,{symbol}
            """;
        var stop = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        string path = Path.Combine(directory.FullName, "invented.csv");
        var document = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        var reopened = new ChartDocument(document.Id);
        try
        {
            await File.WriteAllTextAsync(path, csv, stop);
            await document.Session.OpenAsync();
            var data = document.Dataset!;
            Assert.Equal(0.25m, data.Instrument.TickSize);
            var study = document.Studies.Add(VwapDefinition.Id);
            await document.Studies.Pending;
            document.Studies.Apply(study, JsonSerializer.SerializeToElement(new VwapSettings(
                AnchorUtcTicks: data.Bars[0].StartUtc.Ticks)), new(), true);
            await document.Studies.Pending;

            // Recreate the bytes hashed by the previous release, independently of the current fingerprint.
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var oldIdentity = symbol == "NQZ3" ? new InstrumentIdentity(symbol, "GLBX", InstrumentKind.GenericSymbol)
                : new InstrumentIdentity(symbol, "GLBX", InstrumentKind.DatedContract, new DateOnly(2023, 12, 1));
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(oldIdentity));
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(data.Source));
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(Assert.Single(data.Bars)));
            Assert.Equal(Convert.ToHexString(hash.GetHashAndReset()), study.Saved.AnchorInput);

            var saved = document.Capture();
            if (symbol == "NQZ3")
                SyntheticDefinition.Write(Path.Combine(directory.FullName, "older.definition.dbn"), symbol, 7,
                    2013, 12, 1, 250_000_000, expiration: 1000);
            SyntheticDefinition.Write(Path.Combine(directory.FullName, "local.definition.dbn"), symbol, 7,
                2023, 12, (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100, 10_000_000);
            await reopened.RestoreAsync(saved);
            await reopened.Studies.Pending;
            Assert.Equal(0.01m, reopened.Dataset!.Instrument.TickSize);
            Assert.Equal(StudyStatus.Ready, Assert.Single(reopened.Studies.Instances).Status);
            Assert.Equal(new DateOnly(2023, 12, 1), reopened.Dataset.Instrument.ContractMonth);
            var rebound = reopened.Studies.Instances[0].Saved.AnchorInput;
            Assert.Equal(ChartStudies.Fingerprint(reopened.Dataset, stop), rebound);
            Assert.Equal(symbol == "NQZ3", study.Saved.AnchorInput != rebound);
            Assert.Equal(data.Bars, reopened.Dataset.Bars);
        }
        finally { document.Close(); reopened.Close(); directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task VerifiedLegacyMinuteAnchorMigratesOnlyAtAnExistingFiveMinuteBoundary()
    {
        const string csv = """
            ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol
            2026-11-02T12:00:00Z,33,1,7,100,100,100,100,2,ESZ6
            2026-11-02T12:01:00Z,33,1,7,103,103,103,103,1,ESZ6
            """;
        var dir = Directory.CreateTempSubdirectory();
        string path = Path.Combine(dir.FullName, "legacy.csv");
        await File.WriteAllTextAsync(path, csv, TestContext.Current.CancellationToken);
        var old = new ChartDocument(Guid.NewGuid(), new DatabentoMinuteCsvReader(2036), new LocalPicker(path))
            { ContractYearText = "2036" };
        var restored = new ChartDocument(old.Id);
        var reopened = new ChartDocument(old.Id);
        try
        {
            await old.Session.OpenAsync();
            foreach (var bar in old.Dataset!.Bars)
            {
                var study = old.Studies.Add(VwapDefinition.Id);
                await old.Studies.Pending;
                old.Studies.Apply(study, JsonSerializer.SerializeToElement(new VwapSettings(AnchorUtcTicks: bar.StartUtc.Ticks)), new(), true);
                await old.Studies.Pending;
            }
            await restored.RestoreAsync(old.Capture());
            var saved = restored.Capture();
            await restored.Studies.Pending;
            Assert.Equal(StudyStatus.Ready, restored.Studies.Instances[0].Status);
            Assert.NotEqual(old.Studies.Instances[0].Saved.AnchorInput, restored.Studies.Instances[0].Saved.AnchorInput);
            Assert.Equal(StudyStatus.Error, restored.Studies.Instances[1].Status);
            Assert.Equal(old.Studies.Instances[1].Saved.AnchorInput, restored.Studies.Instances[1].Saved.AnchorInput);
            await reopened.RestoreAsync(saved);
            var migrated = reopened.Studies.Instances[0];
            await reopened.Studies.Pending;
            Assert.Equal(StudyStatus.Ready, migrated.Status);
            Assert.Equal(102, Assert.IsType<VwapResult>(migrated.Result).Values.Single());
        }
        finally { old.Close(); restored.Close(); reopened.Close(); dir.Delete(true); }
    }

    private static async Task Until(Func<bool> test)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!test()) await Task.Delay(5, timeout.Token);
    }

    private sealed class LocalPicker(string path) : ICsvFilePicker
    {
        public Task<CsvFile?> PickAsync() => Task.FromResult<CsvFile?>(new(Path.GetFileName(path),
            () => Task.FromResult<Stream>(File.OpenRead(path)), localPath: path));
    }

    // Advancing time wakes the worker so it can recheck the deadline against this clock.
    private sealed class ManualClock : TimeProvider
    {
        private long ticks;
        private TimerCallback? wake;
        internal TaskCompletionSource FirstWait { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public void Advance(TimeSpan duration)
        {
            Interlocked.Add(ref ticks, duration.Ticks);
            wake?.Invoke(null);
        }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            wake = callback;
            return new InertTimer(FirstWait);
        }
        private sealed class InertTimer(TaskCompletionSource firstWait) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                firstWait.TrySetResult();
                return true;
            }
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
