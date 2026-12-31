using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using TauTick.Charting;
using TauTick.Desktop.Workspace;
using TauTick.UI;
using TauTick.Studies;
using TauTick.MarketData;

namespace TauTick.Desktop.Tests;

public sealed class GeneratedDayTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private static readonly DateOnly First = new(2028, 1, 1);
    private static readonly DateOnly Last = First.AddDays(89);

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
    public async Task LibraryDiscoversOldRecipesAndSelectorOpensJustOneIncludedDay()
    {
        var store = SyntheticRecipeStore.ForProfile(directory.FullName);
        Directory.CreateDirectory(store.DirectoryPath);
        var original = Path.Combine(store.DirectoryPath, "SYN-GEN-v1-2028-01-01_2028-03-30-seed314.json");
        const string json = """
            {"generatorVersion":1,"seed":314,"instrument":"SYN-GEN","firstDay":"2028-01-01","lastDay":"2028-03-30"}
            """;
        File.WriteAllText(original, json);
        File.WriteAllText(Path.Combine(store.DirectoryPath, "invalid.json"), json.Replace(":1,", ":2,"));
        var second = store.Save(SyntheticRecipe.Create(First, Last, -314), TestContext.Current.CancellationToken);
        var chart = new ChartDocument(Guid.NewGuid());
        var host = new Window();
        host.Show();
        try
        {
            var window = new HistoryPickerWindow(directory.FullName, chart);
            var operation = chart.OpenInputAsync(() => window.ShowDialog<HistoryChoice?>(host));
            var picker = Assert.IsType<HistoryPicker>(window.Content);
            var manage = picker.FindControl<Button>("Folders")!;
            await Until(() => manage.IsEnabled);
            picker.FindControl<TextBox>("Filter")!.Text = "unrelated search";
            Click(manage);
            var library = Assert.Single(window.OwnedWindows.OfType<DataLibraryWindow>());
            var synthetic = library.FindControl<Button>("Synthetic")!;
            await Until(() => synthetic.IsEnabled);
            Click(synthetic);
            var list = library.FindControl<ListBox>("RecipeList")!;
            await Until(() => list.ItemCount == 3);
            var choose = library.FindControl<Button>("ChooseDate")!;
            list.SelectedItem = list.Items.Cast<RecipeFile>().Single(item => item.Problem != null);
            Assert.False(choose.IsEnabled);
            list.SelectedItem = list.Items.Cast<RecipeFile>().Single(item => item.Path == original);
            Click(choose);
            var combo = picker.FindControl<ComboBox>("Contract")!;
            await Until(() => combo.SelectedItem is PickerContract c && c.Label.Contains("Seed 314"));
            var labels = combo.Items.Cast<PickerContract>().Select(c => c.Label).ToArray();
            Assert.Equal(2, labels.Length);
            Assert.All(labels, label => Assert.Contains("Synthetic", label));
            Assert.Contains(labels, label => label.Contains("Seed -314"));
            var item = Assert.IsType<PickerContract>(combo.SelectedItem);
            Assert.Null(item.Describe(First.AddDays(-1)));
            Assert.NotNull(item.Describe(First));
            Assert.NotNull(item.Describe(new(2028, 2, 29)));
            Assert.NotNull(item.Describe(Last));
            Assert.Null(item.Describe(Last.AddDays(1)));
            var open = picker.FindControl<Button>("Open")!;
            picker.FindControl<TextBox>("Until")!.Text = "2028-03-31";
            Assert.False(open.IsEnabled);
            picker.FindControl<TextBox>("Until")!.Text = "2028-03-30";
            Assert.False(open.IsEnabled);
            picker.FindControl<TextBox>("From")!.Text = "2028-03-30";
            Assert.True(open.IsEnabled);
            Click(open);
            await operation;
            Assert.Null(chart.Session.Error);
            Assert.Equal(Last, chart.InputReference!.SyntheticDay!.Date);
            Assert.Equal(314, chart.Source!.Recipe!.Seed);
            Assert.Equal(288, chart.Dataset!.Bars.Count);
            Assert.Equal(json, File.ReadAllText(original));
            Assert.Empty(DesktopStorage.History(directory.FullName).Discover("SYN-GEN", TestContext.Current.CancellationToken));
            store.Remove(store.List(default).Single(f => f.Path == second));
            Assert.DoesNotContain(store.List(default), f => f.Path == second);
            Assert.True(File.Exists(original));
        }
        finally { host.Close(); chart.Close(); }
    }

    private HistoryChoice Choice(SyntheticRecipe recipe, DateOnly date) =>
        new(null, ChartTimeframe.M1, new(SyntheticRecipeStore.ForProfile(directory.FullName)
            .Save(recipe, TestContext.Current.CancellationToken), recipe, date));

    [AvaloniaFact]
    public async Task FiveDayViewKeepsOneGeneratedDayAndEmptyMarginsThroughTimeframeChanges()
    {
        var document = new ChartDocument(Guid.NewGuid());
        var view = new ChartView(document);
        var chart = view.Chart;
        var window = new Window { Width = 1100, Height = 620, Content = view };
        try
        {
            window.Show();
            await document.Session.OpenCalendarAsync(Choice(SyntheticRecipe.Create(Last, Last, 314), Last));
            window.UpdateLayout();
            var data = chart.Dataset!;
            var extent = document.Extent!;
            var plot = chart.PreparedLayout!.Plot;
            Point At(Point local) => chart.TranslatePoint(local, window)!.Value;
            window.MouseWheel(At(plot.Center), new(0, -Math.Log(5, 1.2)));
            var map = chart.PreparedLayout!.Coordinates;
            Assert.Equal(0.4, (map.X(extent.StartUtcTicks) - plot.Left) / plot.Width, 8);
            Assert.Equal(0.6, (map.X(extent.EndUtcTicks) - plot.Left) / plot.Width, 8);
            Assert.Equal(1440, chart.PreparedLayout.Visible.Count);
            Assert.Same(data, chart.Dataset);
            Assert.Same(document.Source!.History![ChartTimeframe.M1].Overview, data);
            Assert.Null(document.Footprints);

            await document.BeginPick(RangePick.First);
            var empty = At(new(plot.Left + plot.Width / 8, plot.Center.Y));
            window.MouseMove(empty);
            Assert.Null(chart.InspectedBar);
            Assert.Contains("V unknown", chart.InspectionReadout);
            window.MouseDown(empty, MouseButton.Left);
            window.MouseUp(empty, MouseButton.Left);
            Assert.Null(document.Selection);
            Assert.Equal(RangePick.First, document.Picking);
            window.MouseWheel(At(plot.Center), new(0, -1));
            var delta = new Vector(plot.Width / 5, 25);
            window.MouseDown(empty, MouseButton.Left);
            window.MouseMove(empty + delta, RawInputModifiers.LeftMouseButton);
            window.MouseUp(empty + delta, MouseButton.Left);
            Assert.Null(document.Selection);
            var moved = chart.VisibleTimeRange!;
            Assert.True(moved.EndUtcTicks - moved.StartUtcTicks > 5 * TimeSpan.TicksPerDay);
            Assert.True(chart.PreparedLayout!.Coordinates.X(extent.StartUtcTicks) > plot.Center.X);
            var prices = chart.ManualPriceRange;
            Assert.NotNull(prices);
            chart.WheelMode = ChartWheelMode.Scroll;
            foreach (var width in new[] { ChartTimeframe.H4, ChartTimeframe.M5, ChartTimeframe.M1 })
            {
                document.SetTimeframe(width);
                Assert.Equal(moved, chart.VisibleTimeRange);
                Assert.Equal(prices, chart.ManualPriceRange);
                Assert.Equal(ChartWheelMode.Scroll, chart.WheelMode);
            }
            Assert.Same(data, chart.Dataset);
            Assert.Equal(extent, document.Extent);
            document.FitToData();
            Assert.Equal(extent, chart.VisibleTimeRange);
            Assert.Null(chart.ManualPriceRange);
            Assert.Equal(ChartWheelMode.Scroll, chart.WheelMode);
        }
        finally { window.Close(); document.Close(); }
    }

    [AvaloniaFact]
    public async Task RangeDayAndSingleDayReproduceEventsBarsAndExactBookAfterWorkspaceRestart()
    {
        var workspace = new WorkspaceController();
        var restored = new WorkspaceController();
        var range = SyntheticRecipe.Create(First, Last, 314);
        var solo = SyntheticRecipe.Create(Last, Last, 314);
        var instant = new DateTimeOffset(2028, 3, 30, 11, 0, 0, TimeSpan.Zero);
        try
        {
            var chart = workspace.InitialChart;
            await chart.Session.OpenCalendarAsync(Choice(range, Last));
            Assert.Null(chart.Session.Error);
            var source = chart.Source!;
            Assert.Equal(range.DayRevision(Last), source.Day!.Revision);
            Assert.Equal("Synthetic", source.Source.Provider);
            Assert.Equal(0.25m, source.Instrument.TickSize);
            Assert.Equal(1440, chart.Dataset!.Bars.Count);
            var peer = workspace.AddChart();
            await peer.Session.OpenCalendarAsync(Choice(solo, Last));
            var otherSeed = workspace.AddChart();
            await otherSeed.Session.OpenCalendarAsync(Choice(SyntheticRecipe.Create(Last, Last, 315), Last));
            Assert.NotEqual(source.Day.Revision, otherSeed.Source!.Day!.Revision);
            foreach (var width in ChartTimeframes.Choices)
                Assert.Equal(source.History![width].Intervals, peer.Source!.History![width].Intervals);

            chart.RequestFootprints();
            await Until(() => chart.Footprints != null);
            Assert.Equal(source.Day.Revision, chart.Footprints!.Revision);
            var candle = chart.Dataset.Bars.Single(b => b.StartUtc == instant);
            Assert.Equal(candle.Volume, chart.Footprints.At(instant).Rows.Sum(r => r.BuyVolume + r.SellVolume + r.UnknownVolume));
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            Assert.IsType<VwapResult>(study.Result);

            await chart.BeginPick(RangePick.First);
            chart.Pick(candle);
            chart.Pick(candle);
            chart.CreateReplayGroup();
            var group = Assert.Single(workspace.ReplayGroups);
            peer.JoinReplayGroup(group);
            Assert.Same(group, peer.Replay);
            otherSeed.JoinReplayGroup(group);
            Assert.Null(otherSeed.Replay);
            Assert.True(await group.Prepare(false, instant.AddSeconds(15), 15849));
            Assert.Null(chart.EnterPrice("91"));
            await Until(() => chart.PriceHistory != null);
            chart.StepReplay();
            await Until(() => chart.Frame?.Cursor?.Record == 15852);
            Assert.Equal(23, chart.PriceHistory!.Current.Bid);
            Assert.Equal(chart.Frame!.Cursor, peer.Frame!.Cursor);
            Assert.Equal(chart.Frame.Cursor, chart.Footprints!.AsOf);

            var store = new WorkspaceStore(Path.Combine(directory.FullName, "workspace.json"));
            await store.SaveAsync(workspace.Capture());
            var (state, error) = await store.LoadAsync();
            Assert.Null(error);
            await restored.RestoreAsync(state!);
            var reopened = Assert.Single(restored.ReplayGroups);
            Assert.Equal(2, reopened.Members.Count);
            var copy = reopened.Members.Single(c => c.Id == chart.Id);
            Assert.Equal(PlaybackState.Paused, copy.Frame!.State);
            Assert.Equal(chart.Frame.Cursor, copy.Frame.Cursor);
            Assert.Equal(chart.Frame.Clock, copy.Frame.Clock);
            Assert.Equal(chart.Frame.Bid, copy.Frame.Bid);
            Assert.Equal(chart.Frame.Ask, copy.Frame.Ask);
            Assert.Equal(chart.PriceHistory.Current, copy.PriceHistory!.Current);
            Assert.Equal(chart.Dataset!.Bars, copy.Dataset!.Bars);
            Assert.Equal(chart.Footprints.At(instant).Rows, copy.Footprints!.At(instant).Rows);
            Assert.Single(copy.Studies.Instances);

            // Replay every normalized record against the same single day without a workspace.
            using var generated = copy.Source!.Recipe!.OpenDay(Last);
            using var single = solo.OpenDay(Last);
            while (single.TryRead(out var expected))
            {
                Assert.True(generated.TryRead(out var actual));
                Assert.Equal(expected, actual);
            }
            Assert.False(generated.TryRead(out _));
            using var reference = new MarketDataSession(solo.OpenDay(Last));
            while (reference.LastComplete?.Record != 15852) Assert.True(reference.Step());
            Assert.Equal((91_250_000_000L, 5u), (reference.LatestTrade!.Print.PriceNanos, reference.LatestTrade.Print.Quantity));
            Assert.Equal(reference.LastComplete, copy.Frame.Cursor);
            Assert.Equal(reference.BestBid, copy.Frame.Bid);
            Assert.Equal(reference.BestAsk, copy.Frame.Ask);
            Assert.Equal(reference.QuantityAt(OrderSide.Bid, 91_000_000_000), copy.PriceHistory.Current.Bid);
            Assert.Equal(reference.ReadTimeBars(TimeSpan.FromMinutes(1), instant, instant.AddMinutes(1)).Bars[0].Values,
                copy.Dataset.Bars[^1]);
            copy.StepReplay();
            await Until(() => copy.Frame?.Cursor?.Record == 15855);
            Assert.Equal(16, copy.PriceHistory!.Current.Bid);
            copy.Stop();
            copy.EnterPrice("91.25");
            await Until(() => copy.PriceHistory != null);
            Assert.Equal(copy.Selection!.BeforeRecord, copy.Frame!.Cursor?.Record);
        }
        finally { restored.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task CanceledInvalidOrStaleRecipeNeverReplacesTheActiveChart()
    {
        var chart = new ChartDocument(Guid.NewGuid());
        try
        {
            await chart.Session.OpenCalendarAsync(Choice(SyntheticRecipe.Create(Last, Last), Last));
            var accepted = chart.Source;
            Assert.NotNull(accepted);
            await chart.BeginPick(RangePick.First);
            chart.Pick(chart.Dataset!.Bars[0]);
            var selection = chart.Selection;
            var different = Choice(SyntheticRecipe.Create(First, Last, -1), First);
            var loading = chart.Session.OpenCalendarAsync(different);
            Assert.True(chart.Session.CanCancel);
            chart.Session.CancelImport();
            await loading;
            Assert.Contains("canceled", chart.Session.Status);
            Assert.Same(accepted, chart.Source);
            File.WriteAllText(different.Synthetic!.Path, "invalid json");
            await chart.Session.OpenCalendarAsync(different);
            Assert.Contains("recipe", chart.Session.Error);
            File.Copy(chart.InputReference!.Path, different.Synthetic.Path, true);
            await chart.Session.OpenCalendarAsync(different);
            Assert.Contains("changed", chart.Session.Error);
            Assert.Same(accepted, chart.Source);
            Assert.Equal(selection, chart.Selection);
            chart.StepReplay();
            await Until(() => chart.Frame?.Cursor?.Record == 6);
            Assert.Equal(PlaybackState.Paused, chart.Frame!.State);
        }
        finally { chart.Close(); }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 1000 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    public void Dispose() => directory.Delete(true);
}
