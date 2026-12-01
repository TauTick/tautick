using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.MarketData;

namespace TauTick.ReplayInspector.Tests;

public sealed class GeneratedDayTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private static readonly DateOnly First = new(2028, 1, 1);
    private static readonly DateOnly Last = First.AddDays(89);

    [Fact]
    public async Task ReopenedRecipeReplaysTheLastDayAgainstUninterruptedHeadlessEvents()
    {
        var stop = TestContext.Current.CancellationToken;
        var recipe = SyntheticRecipe.Create(First, Last, 314);
        var store = new SyntheticRecipeStore(directory.FullName);
        string path = store.Save(recipe, stop);
        var reopened = SyntheticRecipeStore.Read(path);
        Assert.Equal(recipe, reopened);
        Assert.InRange(new FileInfo(path).Length, 1, 1024);
        var source = new GeneratedInspectorDay(reopened, Last);
        var opened = await source.ReadDayAsync(new RecordedDayCache(directory.FullName), stop);
        Assert.Single(directory.GetFiles());
        var day = opened.Day;
        Assert.Equal(0.25m, opened.Data!.Instrument.TickSize);
        Assert.Equal("Synthetic", opened.Data.Instrument.Venue);
        Assert.Equal(day.Revision, opened.Data.Source.SourceName);
        var interval = day.Select(day.StartUtc.AddHours(18).AddSeconds(15));
        using var headless = new MarketDataSession(recipe.OpenDay(Last));
        while (headless.LastComplete?.Record != interval.BeforeRecord) Assert.True(headless.Step());
        long inspectPrice = headless.BestBid!.Value.PriceNanos;
        using var replay = new InspectorRecording(source, stop, 2, TimeSpan.Zero, interval);
        void CompareCursor()
        {
            var actual = replay.Capture(inspectPrice);
            Assert.Equal(headless.LastComplete, actual.Cursor);
            Assert.Equal(headless.LatestTrade, actual.Trade);
            Assert.Equal(DepthStatus.Available, actual.Depth);
            Assert.Equal(headless.BestBid, actual.Bid);
            Assert.Equal(headless.BestAsk, actual.Ask);
            Assert.Equal(headless.QuantityAt(OrderSide.Bid, inspectPrice), actual.BidQuantity);
            Assert.Equal(headless.QuantityAt(OrderSide.Ask, inspectPrice), actual.AskQuantity);
            var bar = Assert.Single(headless.ReadTimeBars(RecordedDay.Width, interval.StartUtc, interval.EndUtc).Bars);
            Assert.Equal(bar, actual.Candle);
        }
        CompareCursor();
        while (!replay.Ended)
        {
            Assert.True(headless.Step());
            replay.Step();
            CompareCursor();
        }
        var final = replay.Capture(inspectPrice);
        Assert.Equal(interval.ThroughRecord, final.Cursor!.Value.Record);
        headless.RunToEnd();
        var historical = Assert.Single(headless.ReadTimeBars(RecordedDay.Width, interval.StartUtc, interval.EndUtc).Bars);
        Assert.Equal(historical, day.Bars.Single(b => b.StartUtc == interval.StartUtc));
        Assert.Equal(historical.Values, final.Candle!.Values);

        var run = new InspectorRun(source, inspectPrice, interval);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => run.Read().Frame?.Cursor?.Record == interval.BeforeRecord, TimeSpan.FromSeconds(5)));
            run.Step();
            Assert.True(SpinWait.SpinUntil(() => run.Read().Frame?.Cursor?.Record > interval.BeforeRecord, TimeSpan.FromSeconds(5)));
            run.Play(true);
            Assert.True(SpinWait.SpinUntil(() => run.Read().Frame?.Ended == true, TimeSpan.FromSeconds(5)));
            Assert.Equal(final, run.Read().Frame);
        }
        finally { await run.StopAsync(); }

        Assert.Throws<InvalidDataException>(() => new InspectorRecording(new GeneratedInspectorDay(recipe, First),
            stop, 2, TimeSpan.Zero, interval));
        var otherSeed = SyntheticRecipe.Create(First, Last, 0);
        Assert.Throws<InvalidDataException>(() => new InspectorRecording(new GeneratedInspectorDay(otherSeed, Last),
            stop, 2, TimeSpan.Zero, interval));
    }

    [Theory]
    [InlineData("generatorVersion")]
    [InlineData("seed")]
    [InlineData("instrument")]
    [InlineData("firstDay")]
    [InlineData("lastDay")]
    public void RecipeRequiresEveryReproductionField(string field)
    {
        var store = new SyntheticRecipeStore(directory.FullName);
        string path = store.Save(SyntheticRecipe.Create(First, Last, 0), TestContext.Current.CancellationToken);
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(json.Remove(field));
        File.WriteAllText(path, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => SyntheticRecipeStore.Read(path));
    }

    [AvaloniaFact]
    public async Task GenerationFormExpandsLeapMonthAndKeepsInvalidCustomRangeEditable()
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var dialog = new SyntheticRecipeDialog();
            var result = dialog.ShowDialog<SyntheticRecipe?>(owner);
            var period = dialog.FindControl<ComboBox>("Period")!;
            var submit = dialog.FindControl<Button>("Generate")!;
            period.SelectedIndex = 2;
            dialog.FindControl<TextBox>("StartDate")!.Text = "2028-03-01";
            dialog.FindControl<TextBox>("EndDate")!.Text = "2028-02-29";
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(result.IsCompleted);
            Assert.Contains("on or after", dialog.FindControl<TextBlock>("Feedback")!.Text);
            period.SelectedIndex = 1;
            dialog.FindControl<TextBox>("Month")!.Text = "2028-02";
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(SyntheticRecipe.Create(new(2028, 2, 1), new(2028, 2, 29)), await result);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task CancelInvalidAndSupersededRequestsKeepTheAcceptedDatasetAndDateNavigationTogether()
    {
        var stop = TestContext.Current.CancellationToken;
        var recipes = new SyntheticRecipeStore(Path.Combine(directory.FullName, "recipes"));
        var window = new InspectorWindow(new RecordedDayCache(Path.Combine(directory.FullName, "dbn")), recipes);
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.SetResult();
        window.Show();
        try
        {
            var recipe = SyntheticRecipe.Create(First, Last, 314);
            await window.GenerateAsync(recipe);
            var chart = window.FindControl<BarChart>("Chart")!;
            var range = window.FindControl<TextBlock>("RecipeRange")!;
            var readout = window.FindControl<SelectableTextBlock>("Readout")!;
            var accepted = chart.Dataset!;
            Assert.Contains("90 days", range.Text);
            Assert.Equal(recipe.DayRevision(First), accepted.Source.SourceName);
            string path = Assert.Single(Directory.GetFiles(recipes.DirectoryPath));
            var replacement = SyntheticRecipe.Create(Last, Last, -27);

            var canceled = window.GenerateAsync(replacement);
            Click("CancelOpen");
            await canceled;
            Assert.Same(accepted, chart.Dataset);
            Assert.Contains("Seed 314", range.Text);
            Assert.Contains("canceled", readout.Inlines!.Text);

            window.FindControl<TextBox>("BrowseDate")!.Text = "2028-03-31";
            Click("OpenDate");
            await Until(() => readout.Inlines.Text!.Contains("Choose a day from", StringComparison.Ordinal));
            Assert.Same(accepted, chart.Dataset);
            Assert.Contains("2028-03-30", readout.Inlines.Text);

            var stale = window.GenerateAsync(replacement);
            Click("LastDay");
            await stale;
            await Until(() => chart.Dataset?.Source.SourceName == recipe.DayRevision(Last));
            Assert.Contains("Seed 314", range.Text);
            Assert.Equal("2028-03-30", window.FindControl<TextBox>("BrowseDate")!.Text);

            var last = chart.Dataset;
            string invalid = Path.Combine(directory.FullName, "invalid.json");
            await File.WriteAllTextAsync(invalid, "{}", stop);
            await window.OpenRecipeAsync(invalid);
            Assert.Same(last, chart.Dataset);
            Assert.Contains("Select a TauTick recipe", readout.Inlines.Text);
            await window.OpenDayAsync(InspectorSource.Fixture);
            Assert.False(window.FindControl<WrapPanel>("RecipeNavigation")!.IsVisible);
            await window.OpenRecipeAsync(path);
            Assert.True(window.FindControl<WrapPanel>("RecipeNavigation")!.IsVisible);
            Assert.Equal(accepted.Bars, chart.Dataset!.Bars);
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), stop);
        }

        void Click(string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Until(Func<bool> done)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!done() && DateTime.UtcNow < deadline) await Task.Delay(10, stop);
            Assert.True(done());
        }
    }

    public void Dispose() => directory.Delete(true);
}
