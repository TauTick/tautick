using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using TauTick.Adapters.Databento;
using TauTick.Desktop.Research;
using TauTick.Runtime;

namespace TauTick.Desktop.Tests;

public sealed partial class ResearchWorkspaceTests
{
    [Theory]
    [InlineData("2023-11-14", 0)]
    [InlineData("2023-11-14 00:01", 600_000_000)]
    [InlineData("2023-11-14 00:00:00.1", 1_000_000)]
    [InlineData("2023-11-14 00:00:00.9999999", 9_999_999)]
    [InlineData("2023-11-14T00:00:00.00000010Z", 1)]
    [InlineData("2023-11-14T00:00:01.000000100+00:00", 10_000_001)]
    [InlineData("2023-11-14T01:00:01.000000100+01:00", 10_000_001)]
    public void UtcFieldsRoundTripExactTicks(string text, int ticks)
    {
        Assert.True(UtcEntry.TryParse(text, out var time));
        Assert.Equal(TimeSpan.Zero, time.Offset);
        Assert.Equal(Edge.AddTicks(ticks), time);
        Assert.True(UtcEntry.TryParse(ResearchWindow.Format(time), out var again));
        Assert.Equal(time, again);
    }

    [Theory]
    [InlineData("2023-11-14 12:00:01.999999999")]
    [InlineData("2023-11-14 12:00:01.000000037")]
    [InlineData("2023-11-14T12:00:01.00000001Z")]
    [InlineData("2023-11-14T12:00:01.000000050+00:00")]
    [InlineData("2023-11-14T12:00:01,999999999Z")]
    [InlineData("2023-11-14 12:00:01.0000000001")]
    public void UtcFieldsNeverRoundUnrepresentableFractions(string text) => Assert.False(UtcEntry.TryParse(text, out _));

    private static string PriceHistoryFixture =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "replay-price-history.mbo.dbn.zst");

    [AvaloniaFact]
    public async Task RejectedDirectSeekLeavesTheFirstTiedEventAndBookIntact()
    {
        var library = new LocalMarketData(Path.Combine(root, "fixture"));
        library.RegisterFile(PriceHistoryFixture, Stop);
        var start = Edge.AddHours(12);
        var input = ResearchInput.From((await library.GetBarsAsync(new(Symbol, start, start + M1), M1, Stop)).Source);
        var window = new ReplayWindow(new(input, start, start + M1, [S15, M1], 1), start, null, Journal, null, () => { });
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        async Task<string?> Move(string? id = null, string? time = null)
        {
            if (time != null) Find<TextBox>("Destination").Text = time;
            if (id != null) Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 1000 && Find<Button>("CancelSeek").IsEnabled; i++) await Task.Delay(10, Stop);
            Assert.False(Find<Button>("CancelSeek").IsEnabled, Find<TextBlock>("Feedback").Text);
            return Find<TextBlock>("Clock").Text;
        }
        try
        {
            window.Show();
            Assert.Contains("record 4 ", await Move());
            var tied = await Move("Step");
            Assert.Contains("record 5 ", tied);
            var book = Find<TextBlock>("Book").Text;
            foreach (var time in new[] { "2023-11-14 12:00:01.999999999", "2023-11-14 12:00:01.000000037" })
            {
                Assert.Equal(tied, await Move("Seek", time));
                Assert.Contains("100 ns", Find<TextBlock>("Feedback").Text);
                Assert.Equal(time, Find<TextBox>("Destination").Text);
                Assert.Equal(book, Find<TextBlock>("Book").Text);
            }
            Assert.Contains("record 6 ", await Move("Step"));
            Assert.Contains("record 4 ", await Move("Seek", "2023-11-14 12:00:01"));
            Assert.Contains("record 6 ", await Move("Seek", "2023-11-14T12:00:01.000000100Z"));
            Assert.Contains("record 9 ", await Move("Seek", "2023-11-14 12:00:02.000000000"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task InvalidPeriodAndSelectionEndpointsCannotLoadOrPersistRoundedIntervals()
    {
        var library = new LocalMarketData(Path.Combine(root, "history"));
        library.RegisterFile(PriceHistoryFixture, Stop);
        var journal = new ResearchJournal(library, new(Path.Combine(root, "research.sqlite")));
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PeriodFrom").Text = "2023-11-14 12:00:01.999999999";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 12:01";
            await FinishWork(window, "Browse");
            Assert.Contains("100 ns", Find<TextBlock>("Status").Text);
            Assert.False(Find<Button>("Replay").IsEnabled);
            Find<TextBox>("PeriodFrom").Text = "2023-11-14 12:00";
            await FinishWork(window, "Browse");
            Assert.True(Find<Button>("Replay").IsEnabled);
            Find<TextBox>("MarkName").Text = "unchanged";
            var from = Find<TextBox>("From");
            var until = Find<TextBox>("Until");
            from.Text = "2023-11-14 12:00:01.999999999";
            until.Text = "2023-11-14 12:00:03.0000001";
            await FinishWork(window, "SavePoint");
            Assert.Contains("100 ns", Find<TextBlock>("Status").Text);
            Assert.Empty(journal.Entries);
            from.Text = "2023-11-14 12:00:01.999999900";
            until.Text = "2023-11-14 12:00:03.000000037";
            await FinishWork(window, "SaveInterval");
            Assert.Contains("100 ns", Find<TextBlock>("Status").Text);
            Assert.Empty(journal.Entries);
            until.Text = "2023-11-14 12:00:03.000000100";
            await FinishWork(window, "SaveInterval");
            var saved = Assert.Single(journal.Entries);
            Assert.Equal(Edge.AddHours(12).AddSeconds(2).AddTicks(-1), saved.Start);
            Assert.Equal(Edge.AddHours(12).AddSeconds(3).AddTicks(1), saved.End);
        }
        finally { window.Close(); }
    }
}
