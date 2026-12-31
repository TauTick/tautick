using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using TauTick.Adapters.Databento.Tests;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.UI;

namespace TauTick.Desktop.Tests;

public sealed partial class WorkspaceReplayTests
{
    private const long Price99 = 99_000_000_000;
    private static string PriceFixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "replay-price-history.mbo.dbn.zst");

    private static async Task OpenPriceFixture(ChartDocument chart, string path, string symbol = "ESZ2023")
    {
        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        await chart.Session.RestoreAsync(new(path, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, symbol, 7));
        Assert.Null(chart.Session.Error);
    }

    [AvaloniaFact]
    public async Task TiedPriceRowsSurviveOnePaintAndRestoreTheEarlierLinkedBoundary()
    {
        var workspace = new WorkspaceController();
        var reopened = new WorkspaceController();
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "invented.mbo.dbn.zst");
        File.Copy(PriceFixture, path);
        var chart = workspace.InitialChart;
        var window = new Window { Width = 1200, Height = 800 };
        try
        {
            await OpenPriceFixture(chart, path);
            chart.SetTimeframe(ChartTimeframe.M1);
            var clock = new ManualClock();
            var owner = new ReplayOwner(chart, time: clock);
            owner.Attach(chart);
            var range = chart.Source!.Day!.SelectRange(Start, Start.AddMinutes(1));
            Assert.Equal((4L, 31L), (range.BeforeRecord, range.ThroughRecord));
            owner.SetSelection(range);
            chart.CreateReplayGroup();
            var peer = workspace.AddChart();
            await OpenPriceFixture(peer, path);
            peer.JoinReplayGroup(owner);
            var independent = workspace.AddChart();
            await OpenPriceFixture(independent, path);
            var other = new ReplayOwner(independent);
            other.Attach(independent);
            other.SetSelection(range);
            Assert.True(await other.Prepare(false, Start.AddSeconds(2), 9));
            Assert.Null(chart.EnterPrice("99"));
            Assert.NotNull(chart.EnterPrice("99.125"));
            Assert.Equal(Price99, chart.PinnedPriceNanos);
            Assert.Null(peer.EnterPrice("100"));
            Assert.True(await owner.Prepare(false));
            Assert.Equal(new(0, 0), chart.PriceHistory!.Current);
            Assert.Empty(chart.PriceHistory.Rows);
            Assert.Equal(new(8, 0), peer.PriceHistory!.Current);
            chart.SetViewport(chart.Extent, new(96, 103));
            peer.SetViewport(peer.Extent, new(95, 105));
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            var bounds = view.Chart.Bounds;
            var toolbar = WorkspaceTestUi.Toolbar(view);
            var pin = toolbar.FindControl<TextBlock>("PinLabel")!;
            chart.Play();
            clock.Advance(TimeSpan.FromTicks(10_000_001));
            Assert.True(SpinWait.SpinUntil(() => owner.Capture().Cursor?.Record == 6, TimeSpan.FromSeconds(5)));
            Assert.Equal(4, chart.Frame!.Cursor?.Record);
            chart.Pause();
            Assert.Equal(new long[] { 5, 6 }, chart.PriceHistory.Rows.Select(r => r.Cursor.Record));
            Assert.Equal(new(0, 0), chart.PriceHistory.Current);
            Assert.Equal(chart.PriceHistory.Rows[0].Cursor.EventNanoseconds, chart.PriceHistory.Rows[1].Cursor.EventNanoseconds);
            Assert.Equal(new(12, 0), chart.PriceHistory.Rows[0].After);
            window.UpdateLayout();
            Assert.Equal(bounds, view.Chart.Bounds);
            Assert.Contains("99  B 0  O 0", pin.Text);
            var history = toolbar.Inspection.FindControl<ComboBox>("History")!;
            history.SelectedIndex = 0;
            await Until(() => !owner.Busy && chart.Frame?.Cursor?.Record == 5);
            Assert.Equal(new(12, 0), chart.PriceHistory!.Current);
            Assert.Single(chart.PriceHistory.Rows);
            window.UpdateLayout();
            Assert.Equal(bounds, view.Chart.Bounds);
            Assert.Contains("99  B 12  O 0", pin.Text);
            Assert.Equal(chart.Frame!.Cursor, peer.Frame!.Cursor);
            Assert.Equal(9, independent.Frame!.Cursor?.Record);
            Assert.Equal(new TauTick.Charting.ChartPriceRange(96, 103), chart.ManualPriceRange);
            Assert.Equal(new TauTick.Charting.ChartPriceRange(95, 105), peer.ManualPriceRange);
            var store = new WorkspaceStore(Path.Combine(dir.FullName, "workspace.json"));
            await store.SaveAsync(workspace.Capture());
            chart.StepReplay();
            await Until(() => !owner.Busy && chart.Frame?.Cursor?.Record == 6);
            Assert.Equal(new(0, 0), chart.PriceHistory!.Current);
            Assert.Equal(chart.Frame!.Cursor, peer.Frame.Cursor);
            var saved = (await store.LoadAsync()).State!;
            await reopened.RestoreAsync(saved);
            var restored = reopened.Charts.OfType<ChartDocument>().Single(c => c.Id == chart.Id);
            var restoredPeer = reopened.Charts.OfType<ChartDocument>().Single(c => c.Id == peer.Id);
            Assert.Equal((PlaybackState.Paused, 5L, ChartTimeframe.M1, Price99), (restored.Frame!.State,
                restored.Frame.Cursor!.Value.Record, restored.Source!.Timeframe, restored.PinnedPriceNanos!.Value));
            Assert.Equal(new(12, 0), restored.PriceHistory!.Current);
            Assert.Single(restored.PriceHistory.Rows);
            Assert.Equal(ChartTimeframe.M5, restoredPeer.Source!.Timeframe);
            Assert.Equal(new(8, 0), restoredPeer.PriceHistory!.Current);
            Assert.Equal(restored.Frame.Cursor, restoredPeer.Frame!.Cursor);
            var legacy = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            foreach (var item in legacy["Windows"]![0]!["Tabs"]![0]!["Charts"]!.AsArray())
                item!.AsObject().Remove(nameof(ChartState.PinnedPriceNanos));
            await File.WriteAllTextAsync(store.Path, legacy.ToJsonString(), TestContext.Current.CancellationToken);
            await reopened.RestoreAsync((await store.LoadAsync()).State!);
            Assert.All(reopened.Charts.OfType<ChartDocument>(), c => Assert.Null(c.PinnedPriceNanos));
            File.WriteAllBytes(path, [1, 2, 3]);
            await reopened.RestoreAsync(saved);
            Assert.All(reopened.Charts.OfType<ChartDocument>(), c => Assert.Null(c.PriceHistory));
            File.Delete(path);
            await reopened.RestoreAsync(saved);
            Assert.All(reopened.Charts.OfType<ChartDocument>(), c => Assert.Null(c.PriceHistory));
        }
        finally { window.Close(); reopened.Close(); workspace.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task LatePinUsesVerifiedBytesAndMatchesSequentialMultiPrintGapAndRecovery()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "late.mbo.dbn.zst");
        File.Copy(PriceFixture, path);
        var chart = new ChartDocument(Guid.NewGuid());
        try
        {
            await OpenPriceFixture(chart, path);
            var source = chart.Source!;
            var range = source.Day!.SelectRange(Start, Start.AddMinutes(1));
            using var replay = new ChartReplay(source, [path], range, autoPlay: false, seek: range.EndUtc,
                exactRecord: 31, prices: [Price99]);
            await replay.Ready;
            var sequential = replay.Snapshot().Prices[Price99];
            Assert.Equal(new long[] { 5, 6, 9, 22, 23, 25, 27, 30, 31 }, sequential.Rows.Select(r => r.Cursor.Record));
            Assert.Equal(new long[] { 0, 0, 0, 6, 2, 0, 4, 0, 0 }, sequential.Rows.Select(r => r.Executed));
            Assert.Equal(new(0, 6), sequential.Rows[3].Before);
            Assert.Equal(new(0, 0), sequential.Rows[3].After);
            Assert.Equal(new(null, null), sequential.Rows[5].After);
            Assert.Equal(new(null, null), sequential.Rows[6].Before);
            Assert.Equal(new(4, 0), sequential.Rows[7].After);
            Assert.Equal(new(7, 0), sequential.Current);
            Assert.Equal(0, sequential.Omitted);
            Assert.Equal(range.EndUtc, sequential.Rows[^1].PlaybackClock);
            Assert.Contains("Exchange time unavailable", ChartView.Describe(sequential.Rows[7]));
            Assert.DoesNotContain("(", ChartView.Describe(sequential.Rows[6]));
            Assert.Contains("12:00:01.000000037 UTC", ChartView.Describe(sequential.Rows[0]));
            Assert.Equal((31L, 30L), replay.Work.Published);

            // End the foreground reader, then remove the original input. The verified snapshot
            // must still support a new pin without changing the displayed charts or cursor.
            replay.Resume();
            await replay.Completion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            File.Delete(path);
            replay.ConfigurePrices([]);
            replay.ConfigurePrices([Price99, 101_000_000_000]);
            await replay.PriceConfiguration;
            Assert.True(replay.Snapshot().PriceError is null, replay.Snapshot().PriceError);
            var rebuilt = replay.Snapshot().Prices[Price99];
            Assert.Equal(sequential.Rows.ToArray(), rebuilt.Rows.ToArray());
            Assert.Equal(sequential.Current, rebuilt.Current);
            Assert.Equal((31L, 30L), (replay.Work.PricePreparation.Records, replay.Work.PricePreparation.Applications));
            Assert.Equal((31L, 30L), replay.Work.Published);
            Assert.Equal(new(0, 0), replay.Prepared!.Prices[Price99].Current);
        }
        finally { chart.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task RetainsNewestHundredAndRebuildsTheEarlierPrefix()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "hundred.mbo.dbn.zst");
        ulong ns = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(ns - Second, singleContract: true, end: ns + 60 * Second, symbol: "ESZ2023");
        fixture.Row('R', eventTime: ns - 1, receiveTime: ns - 1);
        for (uint i = 1; i <= 101; ++i)
            fixture.Row('A', 'B', i, 99, 1, eventTime: ns + i, receiveTime: ns + i);
        File.WriteAllBytes(path, fixture.Compress());
        var chart = new ChartDocument(Guid.NewGuid(), picker: new LocalPicker(path));
        try
        {
            await chart.Session.OpenAsync();
            var owner = new ReplayOwner(chart);
            owner.Attach(chart);
            owner.SetSelection(chart.Source!.Day!.SelectRange(Start, Start.AddMinutes(1)));
            chart.PinPrice(Price99);
            Assert.True(await owner.Prepare(false, Start.AddSeconds(1), 102));
            var history = chart.PriceHistory!;
            Assert.Equal((100, 1L, 101L), (history.Rows.Count, history.Omitted, history.Current.Bid!.Value));
            Assert.Equal(3, history.Rows[0].Cursor.Record);
            var prior = history.Rows[^2];
            owner.SeekPriceRow(chart, Price99, chart.Frame!.Generation, prior);
            await Until(() => !owner.Busy && chart.Frame?.Cursor == prior.Cursor);
            Assert.Equal((100, 0L, 2L), (chart.PriceHistory!.Rows.Count, chart.PriceHistory.Omitted, chart.PriceHistory.Rows[0].Cursor.Record));
            chart.Stop();
            Assert.Equal(new(0, 0), chart.PriceHistory.Current);
            Assert.Empty(chart.PriceHistory.Rows);
            chart.PinPrice(100_000_000_000);
            Assert.True(owner.CanPlay);
            await Until(() => !owner.Busy && chart.PriceHistory is not null);
            Assert.Equal(PlaybackState.Stopped, chart.Frame!.State);
            Assert.Empty(chart.PriceHistory!.Rows);
            File.Delete(path);
            chart.PinPrice(101_000_000_000);
            await Until(() => chart.Frame?.PriceError is not null);
            Assert.Equal(PlaybackState.Stopped, chart.Frame!.State);
            Assert.Null(chart.PriceHistory);
            Assert.True(owner.CanPlay);
        }
        finally { chart.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task ChangingPriceSeekingAndClosingDuringCatchUpOnlyPublishCurrentRequests()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "advancing.mbo.dbn.zst");
        ulong ns = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
        using var fixture = new SyntheticMboFile(ns - Second, singleContract: true, end: ns + 60 * Second, symbol: "ESZ2023");
        fixture.Row('R', eventTime: ns - Second, receiveTime: ns - Second);
        const int opening = 40_001;
        for (int i = 1; i < opening; ++i)
            fixture.Row('N', eventTime: ns - 1, receiveTime: ns - 1);
        fixture.Row('A', 'B', 1, 99, 12, eventTime: ns + Second, receiveTime: ns + Second);
        fixture.Row('C', 'B', 1, 99, 12, eventTime: ns + 2 * Second, receiveTime: ns + 2 * Second);
        fixture.Row('T', price: 99, size: 3, eventTime: ns + 3 * Second, receiveTime: ns + 3 * Second);
        fixture.Row('A', 'A', 2, 101, 9, eventTime: ns + 4 * Second, receiveTime: ns + 4 * Second);
        File.WriteAllBytes(path, fixture.Compress());
        var workspace = new WorkspaceController(picker: new LocalPicker(path));
        var first = workspace.InitialChart;
        try
        {
            await first.Session.OpenAsync();
            var clock = new ManualClock();
            var owner = new ReplayOwner(first, time: clock);
            owner.Attach(first);
            owner.SetSelection(first.Source!.Day!.SelectRange(Start, Start.AddMinutes(1)));
            first.CreateReplayGroup();
            var tab = workspace.SelectedTab!;
            var peer = workspace.AddChart(picker: new LocalPicker(path), pane: tab.Factory.SplitRight(tab.ActivePane));
            await peer.Session.OpenAsync();
            peer.JoinReplayGroup(owner);
            first.PinPrice(101_000_000_000);
            Assert.True(await owner.Prepare(false));
            first.Play();
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True(SpinWait.SpinUntil(() => owner.Capture().Cursor?.Record == opening + 1, TimeSpan.FromSeconds(5)));
            peer.PinPrice(100_000_000_000);
            var superseded = owner.PriceConfiguration;
            peer.PinPrice(Price99);
            Assert.True(owner.CanPause);
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.True(SpinWait.SpinUntil(() => owner.Capture().Cursor?.Record == opening + 3, TimeSpan.FromSeconds(5)));
            first.Pause();
            await Task.WhenAll(superseded, owner.PriceConfiguration);
            owner.Refresh();
            Assert.Equal(new long[] { opening + 1, opening + 2, opening + 3 }, peer.PriceHistory!.Rows.Select(row => row.Cursor.Record));
            Assert.Equal(3, peer.PriceHistory.Rows[^1].Executed);
            Assert.Equal(new(0, 0), peer.PriceHistory.Current);
            Assert.DoesNotContain(100_000_000_000, peer.Frame!.Prices.Keys);
            Assert.Equal(first.Frame!.Cursor, peer.Frame.Cursor);
            Assert.True(owner.CanStep);

            peer.PinPrice(100_000_000_000);
            var beforeSeek = owner.PriceConfiguration;
            first.SeekReplay(Start);
            await Until(() => !owner.Busy && first.Frame?.Cursor?.Record == opening);
            await beforeSeek;
            Assert.Empty(peer.PriceHistory!.Rows);
            Assert.Equal(new(0, 0), peer.PriceHistory.Current);
            peer.PinPrice(Price99);
            var beforeClose = owner.PriceConfiguration;
            var cursor = first.Frame!.Cursor;
            workspace.CloseChart(tab, peer.Id);
            await beforeClose;
            owner.Refresh();
            Assert.True(peer.IsClosed);
            Assert.Same(owner, first.Replay);
            Assert.Equal(cursor, first.Frame!.Cursor);
            Assert.Equal("tabs", Assert.Single(workspace.Capture().Windows[0].Tabs[0].Layout.Root.Children).Kind);
            Assert.Null(peer.PriceHistory);
            Assert.Equal(new long[] { 101_000_000_000 }, first.Frame!.Prices.Keys);
            first.StepReplay();
            await Until(() => !owner.Busy && first.Frame?.Cursor?.Record == opening + 1);
        }
        finally { workspace.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task UnfinishedEventNeverPublishesThePendingTradeOrBookChange()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "unfinished.mbo.dbn.zst");
        var chart = new ChartDocument(Guid.NewGuid());
        try
        {
            await OpenPriceFixture(chart, PriceFixture);
            var source = chart.Source!;
            ulong ns = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
            using var fixture = new SyntheticMboFile(ns - Second, singleContract: true, end: ns + 60 * Second, symbol: "ESZ2023");
            fixture.Row('R', eventTime: ns - Second, receiveTime: ns - Second);
            fixture.Row('A', 'B', 1, 99, 12, eventTime: ns, receiveTime: ns);
            fixture.Row('T', price: 99, size: 5, flags: 0, eventTime: ns + 1, receiveTime: ns + 1);
            fixture.Row('C', 'B', 1, 99, 12, flags: 0, eventTime: ns + 1, receiveTime: ns + 1);
            var bytes = fixture.Compress();
            File.WriteAllBytes(path, bytes);
            var range = new RecordedInterval(Convert.ToHexStringLower(SHA256.HashData(bytes)), 7, Start, Start.AddMinutes(1), 1, 4);
            using var replay = new ChartReplay(source, [path], range, autoPlay: false, seek: range.EndUtc, prices: [Price99]);
            await replay.Completion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<InvalidDataException>(() => replay.Ready);
            var frame = replay.Snapshot();
            Assert.Equal(PlaybackState.Failed, frame.State);
            Assert.Equal(2, frame.Cursor?.Record);
            var history = frame.Prices[Price99];
            Assert.Equal(new(12, 0), history.Current);
            Assert.Equal(0, Assert.Single(history.Rows).Executed);
        }
        finally { chart.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task BundledDepthKeepsUnchangedBestQuotesAndAcceptsExactUnknownTick()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "depth.dbn.zst");
        var chart = new ChartDocument(Guid.NewGuid());
        try
        {
            await OpenPriceFixture(chart, path, "SYN");
            var owner = new ReplayOwner(chart);
            owner.Attach(chart);
            owner.SetSelection(chart.Source!.Day!.SelectRange(Start, Start.AddMinutes(1)));
            Assert.Null(chart.Source.Instrument.TickSize);
            Assert.Null(chart.EnterPrice("-0.000000001"));
            Assert.Equal(-1, chart.PinnedPriceNanos);
            Assert.NotNull(chart.EnterPrice("99.00000000001"));
            Assert.NotNull(chart.EnterPrice("9223372036.854775807"));
            Assert.Null(chart.EnterPrice("99.0000000000"));
            Assert.True(await owner.Prepare(false, Start.AddSeconds(15), 5));
            Assert.Equal(new(12, 0), chart.PriceHistory!.Current);
            Assert.DoesNotContain(chart.PriceHistory.Rows, row => row.Cursor.Record == 5);
            var bid = chart.Frame!.Bid;
            var ask = chart.Frame.Ask;
            chart.StepReplay();
            await Until(() => !owner.Busy && chart.Frame?.Cursor?.Record == 6);
            Assert.Equal(new(7, 0), chart.PriceHistory!.Current);
            Assert.Equal((bid, ask), (chart.Frame.Bid, chart.Frame.Ask));
            Assert.Equal(6, chart.PriceHistory.Rows[^1].Cursor.Record);
        }
        finally { chart.Close(); }
    }
}
