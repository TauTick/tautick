using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using TauTick.Adapters.Databento.Tests;
using TauTick.Charting;
using TauTick.Desktop.Research;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Tests;

public sealed partial class ResearchWorkspaceTests
{
    [AvaloniaTheory]
    [InlineData("automatic")]
    [InlineData("pick")]
    [InlineData("typed")]
    public async Task OnlyUneditedFieldsFollowAProgressiveChart(string action)
    {
        const string crude = "CLZ2023";
        ulong t = HistoryProjection.Nanos(Edge);
        using var a = new SyntheticMboFile(t - HistoryProjection.Day, true, t, crude);
        a.Row('T', 'A', price: 99.98m, size: 7, eventTime: t - 100, receiveTime: t - 100);
        File.WriteAllBytes(First, a.Compress());
        using var b = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, crude);
        b.Row('T', 'B', price: 100.02m, size: 2, eventTime: t, receiveTime: t);
        File.WriteAllBytes(Second, b.Compress());
        SyntheticDefinition.Write(Path.Combine(root, "first.definition.dbn.zst"), crude, 7, 2023, 12,
            t - HistoryProjection.Day, 10_000_000);
        SyntheticDefinition.Write(Path.Combine(root, "second.definition.dbn.zst"), crude, 7, 2023, 12,
            t, 0, action: 'M');
        var host = new HistoryWorkspace(new(Path.Combine(root, "history")));
        host.Library.RegisterFolder(root, Stop);
        var request = new HistoryRequest(crude, Edge - M1, Edge + M1);
        var views = await host.Browse(request, M1, Stop).ToArrayAsync(Stop);
        Assert.True(views[0].Provisional);
        Assert.Null(views[^1].Input.Instrument.TickSize);
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            window.PublishHistory(views[0], false, request.EndUtc);
            window.UpdateLayout();
            Assert.Equal("0.01", Find<TextBox>("Tick").Text);
            if (action == "pick")
            {
                var chart = Assert.Single(Assert.IsType<Grid>(Find<Grid>("Plot").Children[0]).Children.OfType<BarChart>());
                var layout = chart.PreparedLayout!;
                var x = layout.Coordinates.CenterX(Assert.Single(chart.Dataset!.Bars));
                var point = chart.TranslatePoint(new(x, layout.Plot.Center.Y), window)!.Value;
                Find<Button>("Pick").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 2; i++)
                {
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                }
                Assert.False(chart.PickingBars);
            }
            if (action == "typed")
            {
                Find<TextBox>("Until").Text = "";
                Find<TextBox>("Until").Text = ResearchWindow.Format(Edge);
                Find<TextBox>("Tick").Text = "0.010";
            }
            window.PublishHistory(views[0], true, request.EndUtc);
            window.PublishHistory(views[^1], true, request.EndUtc);
            var end = action == "automatic" ? Edge + M1 : Edge;
            Assert.Equal(ResearchWindow.Format(Edge - M1), Find<TextBox>("From").Text);
            Assert.Equal(ResearchWindow.Format(end), Find<TextBox>("Until").Text);
            Assert.Equal(action == "typed" ? "0.010" : "", Find<TextBox>("Tick").Text ?? "");
            Find<TextBox>("MarkName").Text = "selection";
            await FinishWork(window, "SaveInterval");
            Assert.Contains("Saved", Find<TextBlock>("Status").Text);
            var journal = new ResearchJournal(host.Library, new(Path.Combine(root, "research.sqlite")));
            var mark = Assert.Single(journal.Entries);
            Assert.Equal(Edge - M1, mark.Start);
            Assert.Equal(end, mark.End);
            Assert.Equal(action == "typed" ? 10_000_000L : null, mark.SuppliedTickNanos);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ReconciledTickReplacesThePreviewValueBeforeOpeningReplay()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "later")).FullName;
        var moved = Path.Combine(folder, Path.GetFileName(Second));
        File.Move(Second, moved);
        SyntheticDefinition.Write(Path.Combine(folder, "es.definition.dbn.zst"), Symbol, 7, 2023, 12,
            HistoryProjection.Nanos(Edge) - HistoryProjection.Day - 100, 100_000_000);
        history.Library.RegisterFile(moved, Stop);
        var views = await history.Browse(Request, M1, Stop).ToArrayAsync(Stop);
        var window = new ResearchWindow(root);
        try
        {
            window.Show();
            await FinishWork(window);
            window.PublishHistory(views[0], false, Request.EndUtc);
            Assert.Equal("0.25", window.FindControl<TextBox>("Tick")!.Text);
            window.PublishHistory(views[^1], true, Request.EndUtc);
            Assert.Equal("0.1", window.FindControl<TextBox>("Tick")!.Text);
            Assert.Equal("2023", window.FindControl<TextBox>("Year")!.Text);
            await FinishWork(window, "Replay");
            var group = Assert.Single(window.OwnedWindows.OfType<ReplayWindow>());
            var cancel = group.FindControl<Button>("CancelSeek")!;
            for (int i = 0; i < 1000 && cancel.IsEnabled; i++) await Task.Delay(10, Stop);
            Assert.False(cancel.IsEnabled, group.FindControl<TextBlock>("Feedback")!.Text);
            Assert.Contains("UTC", group.FindControl<TextBlock>("Clock")!.Text);
        }
        finally { window.Close(); }
    }

    private sealed class CountingTrades(int count, Action? onRead = null) : IReadOnlyList<PublishedTrade>
    {
        public int Reads { get; private set; }
        public int Count => count;
        public PublishedTrade this[int index]
        {
            get
            {
                Reads++;
                onRead?.Invoke();
                var position = new ReplayPosition(index + 1, HistoryProjection.Nanos(Edge), 0, 0, false, false);
                return new(new(7, position, 100_000_000_000, 1, OrderSide.Ask), position);
            }
        }
        public IEnumerator<PublishedTrade> GetEnumerator()
        {
            for (int i = 0; i < count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [AvaloniaFact]
    public async Task LargeTapeUsesIndexedRowsAndCanceledMergeKeepsTheOriginalList()
    {
        var pane = new ResearchPane(1);
        pane.Open(await View());
        var trades = new CountingTrades(520_118);
        await pane.Replace(DetailKind.Trades, Edge, Edge + M1,
            new(DetailKind.Trades, Edge, Edge + M1, Trades: trades), Stop);
        var original = pane.Tape;
        Assert.Equal(0, trades.Reads);
        var list = new ListBox { ItemsSource = original, Height = 118 };
        var window = new Window { Content = list, Width = 850, Height = 250 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.Equal(trades.Count, list.Items.Count);
            list.SelectedIndex = trades.Count - 1;
            list.ScrollIntoView(list.SelectedIndex);
            window.UpdateLayout();
            Assert.Contains("record 520118", list.SelectedItem!.ToString());
            Assert.InRange(trades.Reads, 1, 100);

            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            var more = new CountingTrades(520_118, cancel.Cancel);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pane.Replace(DetailKind.Trades,
                Edge - M1, Edge, new(DetailKind.Trades, Edge - M1, Edge, Trades: more), cancel.Token));
            Assert.Equal(1, more.Reads);
            Assert.Same(original, pane.Tape);
            Assert.Same(trades, Assert.Single(pane.Detail).Trades);
        }
        finally { window.Close(); }
    }
}
