using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.Desktop.Research;
using TauTick.Desktop.Studies;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.Studies;

namespace TauTick.Desktop.Tests;

public sealed partial class WorkspaceReplayTests
{
    [Theory]
    [InlineData(3, 12, 6, "01:00 EST–03:00 EDT", "01:00–02:00 UTC−05:00")]
    [InlineData(11, 5, 5, "01:00 EDT–01:00 EST", "00:00–01:00 UTC−05:00")]
    public void DisplayTimeZoneCompactRangeIdentifiesBothOffsetsAtNewYorkTransitions(
        int month, int day, int hour, string expected, string fixedRange)
    {
        var start = new DateTimeOffset(2023, month, day, hour, 0, 0, TimeSpan.Zero);
        var interval = new RecordedInterval("fixture", 1, start, start.AddHours(1), 0, 1);
        Assert.Equal(expected, ChartView.CompactRange(DisplayTimeZone.NewYork!, interval));
        Assert.Equal(fixedRange, ChartView.CompactRange(DisplayTimeZone.FixedOffset(-300), interval));
    }

    private static void ChooseZone(MainWindow window, string name, bool cancel = false)
    {
        WorkspaceTestUi.ChooseMenu(window, "Settings", "TimeZone");
        var dialog = Assert.Single(window.OwnedWindows.OfType<TimeZoneDialog>());
        var selector = dialog.FindControl<ComboBox>("DisplayZone")!;
        Assert.Equal(window.Controller.DisplayTime.Current, DisplayTimePreference.Choices[selector.SelectedIndex]);
        selector.SelectedItem = name;
        Assert.Equal(name, selector.SelectedItem);
        dialog.FindControl<Button>(cancel ? "CancelZone" : "ApplyZone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(dialog.IsVisible);
    }

    [AvaloniaFact]
    public async Task DisplayTimeZoneMenuIsSharedAcrossWindowsAndIndependentOfNamedLayouts()
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new WorkspaceStore(Path.Combine(dir.FullName, "active.json"));
        var host = new MainWindow(store: store);
        host.Show();
        var workspace = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            await Until(() => !workspace.PersistenceBusy);
            Assert.Same(DisplayTimeZone.Utc, host.Chart.DisplayZone);
            WorkspaceTestUi.ChooseMenu(host, "Settings", "TimeZone");
            var selector = Assert.Single(host.OwnedWindows.OfType<TimeZoneDialog>());
            var box = selector.FindControl<ComboBox>("DisplayZone")!;
            Assert.Equal("UTC", box.SelectedItem);
            Assert.Equal("New York (EST / EDT, automatic)", box.Items[1]);
            string[] offsets = """
                −12:00 −11:00 −10:00 −09:30 −09:00 −08:00 −07:00 −06:00 −05:00 −04:00 −03:30 −03:00 −02:30 −02:00 −01:00
                +01:00 +02:00 +03:00 +03:30 +04:00 +04:30 +05:00 +05:30 +05:45 +06:00 +06:30 +07:00 +08:00 +08:45
                +09:00 +09:30 +10:00 +10:30 +11:00 +12:00 +12:45 +13:00 +13:45 +14:00
                """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(offsets.Select(o => "UTC" + o), box.Items.Cast<string>().Skip(2));
            selector.Close();
            await ChooseWorkspace(host, true, "Original");
            var tab = workspace.AddTab(host.Model);
            var peer = workspace.AddChart(tab);
            var detached = workspace.DetachTab(tab).Host!;
            await WorkspaceTestUi.Ready(detached);
            await WorkspaceTestUi.Ready(host);
            ChooseZone(detached, "UTC+05:45");
            ChooseZone(host, "UTC−03:30", cancel: true);
            Assert.Equal("UTC+05:45", peer.LatestChart.DisplayZone.Label);
            Assert.Same(peer.LatestChart.DisplayZone, host.Chart.DisplayZone);
            var added = workspace.AddChart(tab);
            await Until(() => added.LatestChart.IsAttachedToVisualTree());
            Assert.Same(peer.LatestChart.DisplayZone, added.LatestChart.DisplayZone);
            await ChooseWorkspace(host, false, "Original");
            await WorkspaceTestUi.Ready(host);
            Assert.Equal("UTC+05:45", host.GetVisualDescendants().OfType<BarChart>().Single().DisplayZone.Label);
            await host.ExitAsync();
            var reopened = new MainWindow(store: store);
            try
            {
                reopened.Show();
                await Until(() => !reopened.Controller.PersistenceBusy);
                await WorkspaceTestUi.Ready(reopened);
                Assert.Equal("UTC+05:45", reopened.GetVisualDescendants().OfType<BarChart>().Single().DisplayZone.Label);
                ChooseZone(reopened, "New York (EST / EDT, automatic)");
                Assert.Same(DisplayTimeZone.NewYork, new DisplayTimePreference(dir.FullName).Current);
            }
            finally { reopened.Controller.Close(); }
            File.WriteAllText(Path.Combine(dir.FullName, "display-time-zone.txt"), "UTC+04:59");
            Assert.Same(DisplayTimeZone.Utc, new DisplayTimePreference(dir.FullName).Current);
        }
        finally { workspace.Close(); dir.Delete(true); }
    }

    [AvaloniaFact]
    public async Task DisplayTimeZoneRelabelsTheSamePriceHistoryAndExactTiedEventWithoutSeeking()
    {
        var dir = Directory.CreateTempSubdirectory();
        var host = new MainWindow(store: new WorkspaceStore(Path.Combine(dir.FullName, "active.json")));
        var workspace = host.Controller;
        host.Show();
        try
        {
            await WorkspaceTestUi.Ready(host);
            await Until(() => !workspace.PersistenceBusy);
            var chart = workspace.InitialChart;
            await OpenPriceFixture(chart, PriceFixture);
            chart.SetTimeframe(ChartTimeframe.M1);
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            chart.OpenIndicators(study);
            var manager = Assert.Single(host.OwnedWindows.OfType<IndicatorManager>());
            manager.UpdateLayout();
            var anchor = manager.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "VwapAnchor");
            anchor.SelectedItem = anchor.Items.Single(item => item!.ToString()!.Contains("12:00:00.0000000 UTC"));
            var draft = manager.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "VwapColor");
            draft.Text = "#AB1245";
            var result = study.Result;
            ChooseZone(host, "New York (EST / EDT, automatic)");
            Assert.Contains("07:00:00.0000000 EST", anchor.SelectedItem!.ToString());
            Assert.Equal("#AB1245", draft.Text);
            Assert.Same(result, study.Result);
            manager.Close();
            var owner = new ReplayOwner(chart, time: new ManualClock());
            owner.Attach(chart);
            var range = chart.Source!.Day!.SelectRange(Start, Start.AddMinutes(1));
            owner.SetSelection(range);
            Assert.Null(chart.EnterPrice("99"));
            Assert.True(await owner.Prepare(false, Start.AddSeconds(1).AddTicks(1), 5));
            chart.SetViewport(new(Start.Ticks, Start.AddMinutes(1).Ticks), new(96, 103));
            host.UpdateLayout();
            var toolbar = WorkspaceTestUi.Toolbar(chart.LatestChart.FindAncestorOfType<ChartView>()!);
            var history = toolbar.Inspection.FindControl<ComboBox>("History")!;
            var seek = toolbar.FindControl<TextBox>("SeekUtc")!;
            seek.Text = "2023-11-14 12:00:01.0000001";
            var paused = chart.Frame!;
            var setup = owner.Capture();
            var prices = chart.PriceHistory!;
            var view = host.Chart.Viewport;
            Assert.Equal(5, paused.Cursor!.Value.Record);
            Assert.Equal(PlaybackState.Paused, paused.State);
            Assert.Equal(new(12, 0), prices.Current);
            Assert.Contains("07:00:01.000000037 EST", history.Items[0]!.ToString());
            ChooseZone(host, "UTC−03:30");
            Assert.Contains("08:30:01.000000037 UTC−03:30", history.Items[0]!.ToString());
            ChooseZone(host, "UTC+05:45");
            Assert.Equal("17:45:01 UTC+05:45", toolbar.FindControl<TextBlock>("PositionLabel")!.Text);
            Assert.Contains("17:45:01.0000001 UTC+05:45 · record 5", toolbar.FindControl<TextBlock>("ReplayClock")!.Text);
            Assert.Contains("17:45:01.000000037 UTC+05:45", history.Items[0]!.ToString());
            ChooseZone(host, "UTC+14:00");
            Assert.Contains("2023-11-15 02:00 UTC+14:00", toolbar.FindControl<TextBlock>("ReplayRange")!.Text);
            Assert.Contains("2023-11-15 02:00:01.000000037 UTC+14:00", history.Items[0]!.ToString());
            Assert.Equal("2023-11-14 12:00:01.0000001", seek.Text);
            Assert.Same(view, host.Chart.Viewport);
            Assert.Same(range, chart.Selection);
            Assert.Same(paused, chart.Frame);
            Assert.Same(prices, chart.PriceHistory);
            Assert.Equal(setup, owner.Capture());
            chart.StepReplay();
            await Until(() => !owner.Busy && chart.Frame?.Cursor?.Record == 6);
            Assert.Equal(new(0, 0), chart.PriceHistory!.Current);
            chart.Play();
            await Until(() => chart.Frame?.State == PlaybackState.Playing);
            ChooseZone(host, "UTC");
            Assert.Equal(PlaybackState.Playing, chart.Frame!.State);
            Assert.Equal(6, chart.Frame.Cursor!.Value.Record);
        }
        finally { workspace.Close(); dir.Delete(true); }
    }
}

public sealed partial class ResearchWorkspaceTests
{
    [AvaloniaTheory]
    [InlineData(940, 600)]
    [InlineData(945, 820)]
    [InlineData(1140, 820)]
    public async Task DisplayTimeZoneKeepsPreciseReplayAndReopenedBookmarkChartsInPlace(int width, int height)
    {
        DesktopStorage.History(root).RegisterFile(PriceHistoryFixture, Stop);
        var preference = new DisplayTimePreference();
        var window = new ResearchWindow(root, preference);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        const string seek = "2023-11-14 12:00:32";
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PeriodFrom").Text = "2023-11-14 12:00";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 12:01";
            await FinishWork(window, "Browse");
            Find<TextBox>("From").Text = "2023-11-14 12:00:00.0000001";
            foreach (var action in new[] { "Replay", "OpenMark" })
            {
                await FinishWork(window, action);
                var replay = Assert.Single(window.OwnedWindows.OfType<ReplayWindow>());
                T Group<T>(string id) where T : Control => replay.FindControl<T>(id)!;
                replay.Width = width;
                replay.Height = height;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                await FinishSeek(replay);
                var input = Group<TextBox>("Destination");
                if (action == "Replay")
                {
                    input.Text = seek;
                    Group<Button>("Seek").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await FinishSeek(replay);
                }
                replay.UpdateLayout();
                Assert.Equal(width, replay.ClientSize.Width);
                Assert.Equal(height, replay.ClientSize.Height);
                var fast = Group<BarChart>("Fast");
                var slow = Group<BarChart>("Slow");
                var bounds = (fast.Bounds, slow.Bounds);
                var book = Group<TextBlock>("Book").Text;
                var clock = Group<TextBlock>("Clock");
                var title = Group<TextBlock>("TitleText");
                Assert.Contains("11:55:00.0000001 UTC", title.Text);
                Assert.Contains("record 30 ", clock.Text);
                preference.Apply(DisplayTimeZone.FixedOffset(345));
                replay.UpdateLayout();
                Assert.Equal(bounds, (fast.Bounds, slow.Bounds));
                Assert.Contains("17:40:00.0000001 UTC+05:45 – 2023-11-14 17:46:00 UTC+05:45", title.Text);
                Assert.Contains("17:45:32.0000000 UTC+05:45", clock.Text);
                Assert.Contains("record 30 ", clock.Text);
                Assert.Equal(book, Group<TextBlock>("Book").Text);
                Assert.Equal(seek, input.Text);
                if (action == "OpenMark")
                {
                    var bookmark = Group<TextBlock>("BookmarkText");
                    Assert.True(bookmark.IsEffectivelyVisible);
                    Assert.Contains("Check · 2023-11-14 17:40:00.0000001 UTC+05:45", bookmark.Text);
                    Assert.Contains("paused at 2023-11-14 17:45:32 UTC+05:45", bookmark.Text);
                    var details = Group<ScrollViewer>("BookmarkDetails");
                    Assert.True(details.Extent.Height <= details.Viewport.Height);
                }
                preference.Apply(DisplayTimeZone.Utc);
                replay.UpdateLayout();
                Assert.Equal(bounds, (fast.Bounds, slow.Bounds));
                if (action == "Replay")
                {
                    Group<TextBox>("NameEntry").Text = "Check";
                    Group<Button>("Capture").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await FinishSeek(replay);
                    Assert.Equal("Exact event saved.", Group<TextBlock>("Feedback").Text);
                }
                replay.Close();
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DisplayTimeZoneChangesReachResearchBookmarksTapeAndPausedPreviewWithoutMovingTheSlider()
    {
        DesktopStorage.History(root).RegisterFile(PriceHistoryFixture, Stop);
        var preference = new DisplayTimePreference();
        var window = new ResearchWindow(root, preference);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PeriodFrom").Text = "2023-11-14 12:00";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 12:01";
            await FinishWork(window, "Browse");
            var chart = window.GetVisualDescendants().OfType<BarChart>().Single();
            var data = chart.Dataset;
            await FinishWork(window, "LoadDetail");
            var tape = Find<ListBox>("Tape");
            tape.SelectedIndex = 0;
            var rows = tape.ItemsSource;
            Find<TextBox>("MarkName").Text = "fixture interval";
            await FinishWork(window, "SaveInterval");
            Find<TextBox>("Lead").Text = "0";
            await FinishWork(window, "OpenMark");
            var replay = Assert.Single(window.OwnedWindows.OfType<ReplayWindow>());
            T Group<T>(string id) where T : Control => replay.FindControl<T>(id)!;
            await FinishSeek(replay);
            Group<Button>("Step").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await FinishSeek(replay);
            Assert.Contains("record 5 ", Group<TextBlock>("Clock").Text);
            var book = Group<TextBlock>("Book").Text;
            var slider = Group<Slider>("Playhead");
            slider.Value = .5;
            Group<TextBox>("Destination").Text = "2023-11-14 12:00:42";
            Find<TextBox>("From").Text = "2023-11-14 12:00:33.0000001";
            preference.Apply(DisplayTimeZone.NewYork!);
            window.UpdateLayout();
            replay.UpdateLayout();
            Assert.Same(data, chart.Dataset);
            Assert.Same(preference.Current, chart.DisplayZone);
            Assert.Same(preference.Current, Group<BarChart>("Fast").DisplayZone);
            Assert.Same(preference.Current, Group<BarChart>("Slow").DisplayZone);
            Assert.Contains("07:00:00 EST", Find<TextBlock>("Annotation").Text);
            Assert.Contains("07:00:00 EST", Group<TextBlock>("TitleText").Text);
            Assert.Contains("07:00:01.000000037 EST", Group<TextBlock>("Clock").Text);
            Assert.Contains("record 5 ", Group<TextBlock>("Clock").Text);
            Assert.Contains("07:00:30.0000000 EST", Group<TextBlock>("Preview").Text);
            Assert.Equal(.5, slider.Value);
            Assert.Equal(book, Group<TextBlock>("Book").Text);
            Assert.Equal("2023-11-14 12:00:42", Group<TextBox>("Destination").Text);
            Assert.Equal("2023-11-14 12:00:33.0000001", Find<TextBox>("From").Text);
            Assert.Equal("2023-11-14 12:00", Find<TextBox>("PeriodFrom").Text);
            Assert.Same(rows, tape.ItemsSource);
            Assert.Equal(0, tape.SelectedIndex);
            Assert.Contains(" EST", tape.SelectedItem!.ToString());
            Assert.Contains(tape.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains(" EST") == true);
            preference.Apply(DisplayTimeZone.FixedOffset(345));
            window.UpdateLayout();
            Assert.Contains("17:45:00 UTC+05:45", Group<TextBlock>("TitleText").Text);
            Assert.Contains("17:45:30.0000000 UTC+05:45", Group<TextBlock>("Preview").Text);
            Assert.Contains(tape.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("UTC+05:45") == true);
            Group<Button>("Step").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await FinishSeek(replay);
            Assert.Contains("record 6 ", Group<TextBlock>("Clock").Text);
        }
        finally { window.Close(); }
    }
}
