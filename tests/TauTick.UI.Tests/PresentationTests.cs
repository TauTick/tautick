using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TauTick.UI.Gallery;

[assembly: AvaloniaTestApplication(typeof(TauTick.UI.Tests.TestAppBuilder))]

namespace TauTick.UI.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<GalleryApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class PresentationTests
{
    [AvaloniaFact]
    public void CalendarAcceptsFilterInputDuringRefreshWithoutRestoringStaleChoicesOrMovingFocus()
    {
        var picker = new HistoryPicker();
        var window = new Window { Content = picker };
        window.Show();
        try
        {
            PickerContract Item(string symbol) => new(symbol, null, symbol, new(2023, 10, 30),
                _ => null, _ => new(symbol, true, []));
            var contracts = picker.FindControl<ComboBox>("Contract")!;
            var open = picker.FindControl<Button>("Open")!;
            var cancel = picker.FindControl<Button>("Cancel")!;
            var summary = picker.FindControl<TextBlock>("Summary")!;
            picker.ShowContracts([Item("NQZ2023")], ["M15"], "M15", warning: "Source unavailable");
            Assert.True(open.IsEnabled);
            Assert.Contains("Source unavailable", summary.Text);
            picker.BeginRefresh();
            Assert.False(summary.IsVisible);
            picker.FocusFilter();
            window.KeyTextInput("e");
            window.KeyTextInput("s");
            Assert.Equal("es", picker.FindControl<TextBox>("Filter")!.Text);
            Assert.Null(contracts.SelectedItem);
            Assert.False(open.IsEnabled);
            Assert.True(cancel.Focus());

            var match = Item("ESZ2023");
            picker.ShowContracts([Item("NQZ2023"), match], ["M15"], "M15");
            Assert.Same(match, Assert.Single(contracts.Items));
            Assert.True(open.IsEnabled);
            Assert.Equal("ESZ2023", summary.Text);
            Assert.True(cancel.IsFocused);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void BlockingPickerErrorClearsTheSelectionAndKeepsSourceWarningsDuringRecovery()
    {
        var picker = new HistoryPicker();
        var item = new PickerContract("ESZ2023", null, "ESZ2023", new(2023, 11, 14),
            _ => null, _ => new("", true, []));
        var open = picker.FindControl<Button>("Open")!;
        var warning = picker.FindControl<TextBlock>("Summary")!;
        picker.ShowContracts([item], ["M1", "M5"], "M1", warning: "Source unavailable");
        Assert.True(open.IsEnabled);
        picker.ShowError("Selection changed");
        picker.FindControl<ComboBox>("WidthChoice")!.SelectedItem = "M5";
        picker.FindControl<TextBox>("Year")!.Text = "2023";
        Assert.False(open.IsEnabled);
        Assert.Equal("Source unavailable", warning.Text);

        picker.FindControl<TextBox>("Filter")!.Text = "ESZ2023";
        Assert.True(open.IsEnabled);
        Assert.True(picker.FindControl<StackPanel>("Calendar")!.IsVisible);
        Assert.False(picker.FindControl<TextBlock>("Empty")!.IsVisible);
        Assert.Equal("Source unavailable", warning.Text);
    }

    [AvaloniaFact]
    public void CalendarSearchRequiresAnExplicitKeyboardChoiceForCompetingMappings()
    {
        var window = new GalleryWindow(new("conflict", true));
        window.Show();
        try
        {
            var picker = Assert.Single(window.GetVisualDescendants().OfType<HistoryPicker>());
            var open = picker.FindControl<Button>("Open")!;
            var list = picker.FindControl<ComboBox>("Contract")!;
            picker.FocusFilter();
            window.KeyTextInput("nQz6");
            Assert.Equal(["NQZ6", "NQZ6", "MNQZ6"], list.Items.Cast<PickerContract>().Select(c => c.Symbol));
            Assert.Null(list.SelectedItem);
            Assert.False(open.IsEnabled);
            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                window.UpdateLayout();
            }
            Press(Key.Down, PhysicalKey.ArrowDown);
            Assert.True(list.IsDropDownOpen);
            Assert.False(open.IsEnabled);
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.Enter, PhysicalKey.Enter);
            Assert.False(list.IsDropDownOpen);
            Assert.Contains("backup", Assert.IsType<PickerContract>(list.SelectedItem).Label);
            Assert.True(open.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnchangedInstrumentListKeepsRangeAnchorSourceAndTimeframe(bool filtered)
    {
        var window = new GalleryWindow(new("conflict", false));
        window.Show();
        try
        {
            var picker = Assert.Single(window.GetVisualDescendants().OfType<HistoryPicker>());
            var filter = picker.FindControl<TextBox>("Filter")!;
            var list = picker.FindControl<ComboBox>("Contract")!;
            var width = picker.FindControl<ComboBox>("WidthChoice")!;
            var from = picker.FindControl<TextBox>("From")!;
            var until = picker.FindControl<TextBox>("Until")!;
            if (filtered) filter.Text = "esz6";
            var selected = list.SelectedItem;
            width.SelectedItem = "M30";
            void Press(Key key, PhysicalKey physical, bool shift = false)
            {
                var mods = shift ? RawInputModifiers.Shift : RawInputModifiers.None;
                window.KeyPress(key, mods, physical, null);
                window.KeyRelease(key, mods, physical, null);
                window.UpdateLayout();
            }
            void Select(string date, bool extend)
            {
                picker.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "Date-" + date).Focus();
                Press(Key.Enter, PhysicalKey.Enter, extend);
            }
            Select("2026-11-02", false);
            Select("2026-10-30", true);
            ComboBox Source() => picker.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "Source-2026-10-30");
            Source().SelectedIndex = 1;
            picker.FocusFilter();
            Press(Key.Down, PhysicalKey.ArrowDown);
            Assert.True(list.IsDropDownOpen);
            Press(Key.Escape, PhysicalKey.Escape);
            Assert.False(list.IsDropDownOpen);
            Assert.Same(selected, list.SelectedItem);
            Assert.Equal("30 Oct 2026", from.Text);
            Assert.Equal("02 Nov 2026", until.Text);
            Assert.Equal("M30", width.SelectedItem);
            Assert.Equal("B", Assert.IsType<SourceChoice>(Source().SelectedItem).Key);
            Assert.True(picker.FindControl<Button>("Open")!.IsEnabled);
            Select("2026-10-29", true);
            Assert.Equal("29 Oct 2026", from.Text);
            Assert.Equal("02 Nov 2026", until.Text);
            filter.Text = "esh7";
            Assert.Equal("ESH7", Assert.IsType<PickerContract>(list.SelectedItem).Symbol);
            Assert.Equal("30 Oct 2026", until.Text);
            Assert.Null(Source().SelectedItem);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task PointerAndKeyboardShareOneDayTooltipAcrossBothMonths()
    {
        var window = new GalleryWindow(new("calendar", false));
        window.Show();
        try
        {
            var days = window.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is DateOnly).ToArray();
            foreach (var day in days) ToolTip.SetShowDelay(day, 25);
            Button Day(int month, int date) => days.Single(b => (DateOnly)b.Tag! == new DateOnly(2026, month, date));
            Point Center(Button day) => day.TranslatePoint(new Point(day.Bounds.Width / 2, day.Bounds.Height / 2), window)!.Value;
            async Task Expect(Button day)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
                Assert.Same(day, Assert.Single(days, b => ToolTip.GetIsOpen(b)));
                Assert.Contains($"{day.Tag:yyyy-MM-dd}", Assert.IsType<TextBlock>(ToolTip.GetTip(day)).Text);
            }
            void Arrow(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
            }
            var start = Center(Day(10, 29));
            window.MouseDown(start, MouseButton.Left);
            window.MouseUp(start, MouseButton.Left);
            window.MouseMove(Center(Day(10, 12)));
            Arrow(Key.Right, PhysicalKey.ArrowRight);
            Arrow(Key.Left, PhysicalKey.ArrowLeft);
            window.MouseMove(Center(Day(10, 12))); // A popup can cause another move at the stationary pointer.
            await Expect(Day(10, 29));
            window.MouseMove(Center(Day(11, 4)));
            await Expect(Day(11, 4));
            for (int i = 0; i < 3; i++) Arrow(Key.Right, PhysicalKey.ArrowRight);
            window.MouseMove(Center(Day(11, 4)));
            await Expect(Day(11, 1));
            window.MouseMove(Center(Day(10, 12)));
            await Expect(Day(10, 12));
            Arrow(Key.Left, PhysicalKey.ArrowLeft);
            await Expect(Day(10, 31));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CalendarUsesKeyboardAcrossMonthsAndRequiresAnExplicitConflictChoice()
    {
        var window = new GalleryWindow(new("conflict", true));
        window.Show();
        try
        {
            var picker = Assert.Single(window.GetVisualDescendants().OfType<HistoryPicker>());
            var open = picker.FindControl<Button>("Open")!;
            Assert.False(open.IsEnabled);
            var box = picker.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "Source-2026-10-30");
            box.SelectedIndex = 1;
            Assert.True(open.IsEnabled);
            Assert.Null(picker.FindControl<CheckBox>("Range"));
            var start = picker.GetVisualDescendants().OfType<Button>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "Date-2026-10-30");
            Assert.Contains("UTC day", AutomationProperties.GetName(start));
            Assert.Equal(4, Grid.GetColumn(start)); // Friday, Monday-first.
            Assert.Equal(4, Grid.GetRow(start));
            Assert.True(start.Focus());
            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
            }
            Press(Key.Enter, PhysicalKey.Enter);
            Assert.True(open.IsEnabled);
            for (int i = 0; i < 3; i++)
                window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            Assert.Equal("30 Oct 2026", picker.FindControl<TextBox>("From")!.Text);
            Assert.Equal("02 Nov 2026", picker.FindControl<TextBox>("Until")!.Text);
            Assert.Equal(4, picker.GetVisualDescendants().OfType<Button>().Count(b => b.Classes.Contains("selected") && b.Tag is DateOnly));
            Assert.True(open.IsEnabled);
            window.ResetScene();
            window.UpdateLayout();
            Assert.False(window.GetVisualDescendants().OfType<HistoryPicker>().Single().FindControl<Button>("Open")!.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CalendarSearchNavigationEditingAndReverseShiftShareOneAnchor()
    {
        var window = new GalleryWindow(new("calendar", false));
        window.Show();
        try
        {
            var picker = Assert.Single(window.GetVisualDescendants().OfType<HistoryPicker>());
            var filter = picker.FindControl<TextBox>("Filter")!;
            var contracts = picker.FindControl<ComboBox>("Contract")!;
            filter.Text = "s&p";
            Assert.Equal(2, contracts.ItemCount);
            filter.Text = "esh";
            Assert.Equal("ESH7", Assert.IsType<PickerContract>(contracts.SelectedItem).Symbol);
            var from = picker.FindControl<TextBox>("From")!;
            var until = picker.FindControl<TextBox>("Until")!;
            var open = picker.FindControl<Button>("Open")!;
            Button Day(string day) => picker.GetVisualDescendants().OfType<Button>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "Date-" + day);
            void KeyPress(Key key, PhysicalKey physical, bool shift = false)
            {
                var mods = shift ? RawInputModifiers.Shift : RawInputModifiers.None;
                window.KeyPress(key, mods, physical, null);
                window.KeyRelease(key, mods, physical, null);
            }
            Day("2026-11-02").Focus();
            KeyPress(Key.Enter, PhysicalKey.Enter);
            Assert.Equal("02 Nov 2026", from.Text);
            Assert.True(open.IsEnabled);
            Day("2026-10-30").Focus();
            KeyPress(Key.Enter, PhysicalKey.Enter, true);
            Assert.Equal("30 Oct 2026", from.Text);
            Assert.Equal("02 Nov 2026", until.Text);
            foreach (var _ in Enumerable.Range(0, 2))
                picker.FindControl<RecordingMonth>("RightMonth")!.FindControl<Button>("Next")!
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Day("2027-01-03").Focus();
            KeyPress(Key.Enter, PhysicalKey.Enter, true);
            Assert.Equal("02 Nov 2026", from.Text);
            Assert.Equal("03 Jan 2027", until.Text);
            from.Text = "2026-10-31";
            until.Text = "2026-10-31";
            Assert.False(open.IsEnabled);
            until.Text = "2026-11-02";
            Assert.True(open.IsEnabled);
            Assert.Contains("selected", Day("2026-11-01").Classes);
            from.Text = "bad";
            Assert.False(open.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void PointerDragAcrossMonthsCanStartAtEitherEndpoint()
    {
        var window = new GalleryWindow(new("calendar", false));
        window.Show();
        try
        {
            var picker = Assert.Single(window.GetVisualDescendants().OfType<HistoryPicker>());
            Point Center(string id)
            {
                var day = picker.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == id);
                return day.TranslatePoint(new Point(day.Bounds.Width / 2, day.Bounds.Height / 2), window)!.Value;
            }
            var friday = Center("Date-2026-10-30");
            var monday = Center("Date-2026-11-02");
            foreach (var (a, b) in new[] { (friday, monday), (monday, friday) })
            {
                window.MouseDown(a, MouseButton.Left);
                window.MouseMove(b, RawInputModifiers.LeftMouseButton);
                window.MouseUp(b, MouseButton.Left);
                Assert.Equal("30 Oct 2026", picker.FindControl<TextBox>("From")!.Text);
                Assert.Equal("02 Nov 2026", picker.FindControl<TextBox>("Until")!.Text);
                Assert.Equal(2, picker.GetVisualDescendants().OfType<Button>().Count(d => d.Classes.Contains("endpoint")));
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void HeaderHostsTheGalleryMenuAndHidesItInTitleOnlyMode()
    {
        var window = new GalleryWindow(new("toolbar", true));
        window.Show();
        try
        {
            var header = Assert.Single(window.GetVisualDescendants().OfType<WindowHeader>());
            var menu = Assert.Single(header.GetVisualDescendants().OfType<Menu>());
            Assert.Same(header.ApplicationMenu, menu);
            Assert.True(menu.IsEffectivelyVisible);
            header.TitleOnly = true;
            window.UpdateLayout();
            Assert.False(menu.IsEffectivelyVisible);
            Assert.False(header.Tabs.IsEffectivelyVisible);
            header.TitleOnly = false;
            window.UpdateLayout();
            Assert.True(menu.IsEffectivelyVisible);
            var gallery = Assert.IsType<MenuItem>(Assert.Single(menu.Items));
            Assert.Equal("GalleryMenu", AutomationProperties.GetAutomationId(gallery));
            var reset = Assert.IsType<MenuItem>(Assert.Single(gallery.Items));
            var state = window.SceneState;
            reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.NotSame(state, window.SceneState);
            Assert.Equal("toolbar", window.Scene);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void AddMenuAndChooserDispatchOnlyTheSelectedAction()
    {
        var header = new WindowHeader();
        var chooser = new WidgetChooser { CanClose = true };
        var requests = new List<string>();
        header.Tabs.AddRequested += () => requests.Add("tab");
        header.Tabs.NewChartRequested += () => requests.Add("split");
        chooser.ChartRequested += () => requests.Add("pane");
        chooser.CloseRequested += () => requests.Add("close");
        static void Choose(Control owner, string name) =>
            owner.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Choose(header.Tabs, "NewWidget");
        Assert.Empty(requests);
        Choose(header.Tabs, "NewTab");
        Choose(header.Tabs, "NewChart");
        Choose(chooser, "ChooseChart");
        chooser.FindControl<Button>("ClosePane")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["tab", "split", "pane", "close"], requests);
    }

    [AvaloniaFact]
    public void OpenPriceHistoryAdvancesWithTheReadoutAndInvokesOnlyTheChosenEvent()
    {
        var control = new ReplayPriceControl();
        int inspected = 0;
        string? entered = null;
        control.PinRequested += text => entered = text;
        ReplayPriceChoice[] first = [new("#5", () => inspected = 5)];
        ReplayPriceChoice[] next = [first[0], new("#6", () => inspected = 6)];
        control.Show(true, false, "99", "Bid 12", "Inspect history", first);
        var window = new Window { Content = control };
        window.Show();
        try
        {
            var entry = control.FindControl<TextBox>("Entry")!;
            entry.Focus();
            entry.Text = "-0.000000001";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal("-0.000000001", entered);
            var history = control.FindControl<ComboBox>("History")!;
            history.IsDropDownOpen = true;
            control.Show(true, false, "99", "Bid 0", "Inspect history", next);
            Assert.Same(first[0], history.Items[0]);
            Assert.Same(next[1], history.Items[1]);
            control.Show(true, false, "99", "Bid 0", "Inspect history", [next[1]]);
            Assert.Same(next[1], Assert.Single(history.Items));
            Assert.Equal(0, inspected);
            history.SelectedIndex = 0;
            Assert.Equal(6, inspected);
            history.IsDropDownOpen = false;
            control.Show(true, false, null, "Resting liquidity", "", []);
            Assert.False(history.IsVisible);
            Assert.Null(entry.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void FocusedTabOpensItsContextMenuWithShiftF10(bool platformHandlesGesture)
    {
        var tabs = new ContentTabBar();
        tabs.SetTabs([new("a", "First"), new("b", "Second")], "a");
        var window = new Window { Content = tabs }; window.Show();
        var gestures = window.GetPlatformSettings()!.HotkeyConfiguration.OpenContextMenu;
        var originalGestures = gestures.ToArray();
        gestures.Clear();
        gestures.Add(new(Key.Apps));
        if (platformHandlesGesture) gestures.Add(new(Key.F10, KeyModifiers.Shift));
        try
        {
            var header = tabs.GetVisualDescendants().OfType<ContentTabHeader>().Single(h => Equals(h.Tag, "b"));
            var select = header.FindControl<Button>("SelectTab")!;
            select.Focus();
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            if (platformHandlesGesture) Assert.False(select.ContextMenu!.IsOpen);
            window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            Assert.True(select.ContextMenu!.IsOpen);
            Assert.False(header.IsSelected);
            select.ContextMenu.Close();
        }
        finally
        {
            gestures.Clear();
            foreach (var gesture in originalGestures) gestures.Add(gesture);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TabRenameCanCancelOrCommitOnBlurWithoutTakingFocusFromTheNextControl()
    {
        var tabs = new ContentTabBar();
        tabs.SetTabs([new("a", "First"), new("b", "Second")], "a");
        var next = new TextBox();
        var window = new Window { Content = new StackPanel { Children = { tabs, next } } }; window.Show();
        var renames = new List<(string, string)>();
        tabs.RenameRequested += (id, name) => renames.Add((id, name));
        try
        {
            var header = tabs.GetVisualDescendants().OfType<ContentTabHeader>().Single(h => Equals(h.Tag, "b"));
            var editor = header.FindControl<TextBox>("TabNameEditor")!;
            header.FindControl<MenuItem>("RenameTab")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            editor.Focus(); editor.Text = "Discarded";
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Empty(renames); Assert.False(header.IsRenaming);
            header.FindControl<MenuItem>("RenameTab")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            editor.Focus(); editor.Text = " Renamed second ";
            next.Focus();
            Assert.Equal(("b", "Renamed second"), Assert.Single(renames));
            Assert.True(next.IsFocused); Assert.False(header.IsSelected);
            var closed = "";
            tabs.CloseRequested += id => closed = id;
            header.FindControl<MenuItem>("CloseTab")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("b", closed);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ToolbarOffersTheSameInstrumentSelectionForEmptyAndLoadedCharts()
    {
        var opens = 0; var fits = 0;
        var toolbar = new ChartToolbar { CanOpen = false, CanFit = false };
        toolbar.OpenRequested += (_, _) => opens++;
        toolbar.FitCommand = new PresentationCommand(() => fits++);
        var window = new Window { Content = toolbar }; window.Show();
        try
        {
            var year = toolbar.FindControl<TextBox>("ContractYear")!;
            Assert.Null(year);
            Assert.False(toolbar.FindControl<Button>("OpenCsv")!.IsEnabled);
            Assert.False(toolbar.FindControl<Button>("FitData")!.IsEnabled);
            toolbar.CanOpen = true; toolbar.CanFit = true;
            toolbar.FindControl<Button>("OpenCsv")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            toolbar.FindControl<Button>("FitData")!.Command!.Execute(null);
            toolbar.ShowSource("ESZ6", "summary", new[] { "M5" }, "M5", true);
            var instrument = toolbar.FindControl<Button>("Instrument")!;
            Assert.Null(instrument.Flyout);
            instrument.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, opens); Assert.Equal(1, fits);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CompactTransportKeepsPrimaryTargetsAndNeverDispatchesOnResizeOrRefresh()
    {
        var bar = new ChartToolbar();
        var window = new Window { Content = bar, Width = 1200, Height = 100 };
        var requests = new List<string>();
        bar.PlayRequested += () => requests.Add("play");
        bar.PauseRequested += () => requests.Add("pause");
        bar.StepRequested += () => requests.Add("step");
        bar.TimeframeRequested += _ => requests.Add("timeframe");
        bar.Membership.JoinRequested += _ => requests.Add("join");
        bar.Membership.LeaveRequested += () => requests.Add("leave");
        var group = new ReplayGroupChoice(Guid.NewGuid(), "Very long named replay group 7");
        var paused = new ToolbarReplay(group.Name, true, "17:45:01 UTC+05:45", "[17:45, 17:46) UTC+05:45 · end exclusive",
            "Paused · record 5", true, false, false, true, true, false, true, true, true, true);
        Button ButtonNamed(string name) => bar.FindControl<Button>(name)!;
        window.Show();
        try
        {
            foreach (int width in new[] { 1200, 560, 300, 276, 195, 180, 130, 220, 340, 560, 1200, 220 })
            {
                bar.Width = width;
                bar.ShowSource("Extremely long instrument symbol", "Details", new[] { "M1", "M5" }, "M5", false);
                bar.Membership.ShowGroups([group], group.Id, false);
                bar.ShowReplay(paused);
                bar.ShowFeedback(null, null, null, null, null, "Incomplete coverage", null, false);
                bar.ShowPrice("99", "B 12  O 0", "Bid 12 · Offer 0", false);
                window.UpdateLayout();
                Assert.Equal(24, bar.Bounds.Height);
                var label = bar.FindControl<TextBlock>("PositionLabel")!;
                Assert.Equal(width >= 560 ? paused.Position : "", label.Text);
                Assert.Equal(width < 560, bar.FindControl<VectorIcon>("ClockIcon")!.IsVisible);
                if (width >= 560) Assert.True(ButtonNamed("Position").Bounds.Width >= 144);
                Assert.Contains("UTC+05:45", AutomationProperties.GetName(ButtonNamed("Position")));
                var close = ButtonNamed("CloseChart");
                Assert.Equal(new Size(24, 24), close.Bounds.Size);
                Assert.Equal(new Point(width - 24, 0), close.TranslatePoint(default, bar));
                if (width <= 180) Assert.Equal("E", bar.FindControl<TextBlock>("Symbol")!.Text);
                if (width == 300) Assert.Equal(" 99", bar.FindControl<TextBlock>("PinLabel")!.Text);
                var play = ButtonNamed("Play");
                var point = play.TranslatePoint(default, bar);
                Assert.True(play.IsEffectivelyVisible && play.IsEnabled);
                bar.ShowFeedback(null, null, null, null, null, null, null, false);
                bar.ShowReplay(paused with { Playing = true, CanPause = true, CanPlay = false, CanStep = false });
                window.UpdateLayout();
                Assert.Equal(point, ButtonNamed("Pause").TranslatePoint(default, bar));
                bar.ShowFeedback(null, null, null, null, null, "Incomplete coverage", null, false);
                window.UpdateLayout();
                Assert.Equal(point, ButtonNamed("Pause").TranslatePoint(default, bar));
                Assert.False(play.IsVisible);
                Assert.False(ButtonNamed("MenuStep").IsEnabled);
                foreach (var name in new[] { "Instrument", "Interval", "Target", "Pause", "Price", "Pane", "Feedback" })
                {
                    var button = ButtonNamed(name);
                    Assert.True(button.IsEffectivelyVisible && button.Bounds.Width > 0, name);
                    Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(button)));
                    var origin = button.TranslatePoint(default, bar)!.Value;
                    var end = button.TranslatePoint(new(button.Bounds.Width, button.Bounds.Height), bar)!.Value;
                    Assert.InRange(origin.X, 0, bar.Bounds.Width);
                    Assert.InRange(end.X, origin.X, bar.Bounds.Width - 24 + 0.01);
                    Assert.InRange(origin.Y, 0, 24);
                    Assert.InRange(end.Y, origin.Y, 24.01);
                }
            }
            bar.ShowPrice("123456.123456789", "B 25  O 20", "123456.123456789 · Bid 25 · Offer 20", false);
            Assert.Empty(bar.FindControl<TextBlock>("PinLabel")!.Text!);
            Assert.Contains("123456.123456789", AutomationProperties.GetName(ButtonNamed("Price")));
            Assert.Empty(requests);
            Assert.Contains(group.Name, AutomationProperties.GetName(ButtonNamed("Pause")));
            Assert.Contains("exclusive", AutomationProperties.GetName(ButtonNamed("Position")));
            ButtonNamed("Pause").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bar.ShowReplay(paused);
            Assert.True(ButtonNamed("MenuStep").IsVisible && ButtonNamed("MenuStep").IsEnabled);
            ButtonNamed("MenuStep").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(["pause", "step"], requests);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void PlayStaysInTabOrderAndRegainsFocusAfterAnUnavailableState()
    {
        var bar = new ChartToolbar();
        var ready = new ToolbarReplay("Independent", false, "12:00–12:05", "Selected interval", null,
            true, false, false, true, true, false, true, false, false, true);
        bar.ShowSource("SYN", "Details", new[] { "M5" }, "M5", true);
        bar.ShowReplay(ready);
        var window = new Window { Content = bar, Width = 560, Height = 380 };
        window.Show();
        try
        {
            var play = bar.FindControl<Button>("Play")!;
            var target = bar.FindControl<Button>("Target")!;
            Assert.True(target.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.True(play.IsFocused);
            bar.ShowReplay(ready with { CanPlay = false, Clock = "Preparing" });
            Assert.False(play.IsEnabled);
            Assert.True(bar.IsKeyboardFocusWithin);
            bar.ShowReplay(ready with { Clock = "Failed" });
            Assert.True(play.IsFocused);
            bar.ShowReplay(ready with { CanPlay = false, Clock = "Preparing" });
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            var next = window.FocusManager!.GetFocusedElement();
            Assert.NotNull(next);
            bar.ShowReplay(ready with { Playing = true, CanPlay = false, CanPause = true });
            Assert.Same(next, window.FocusManager.GetFocusedElement());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ClearingFeedbackClosesTheFlyoutWithoutTakingFocusFromAnotherControl()
    {
        var bar = new ChartToolbar();
        bar.ShowFeedback("Loading", null, null, null, null, null, null, false);
        var window = new Window { Content = bar, Width = 560, Height = 380 };
        window.Show();
        try
        {
            var status = bar.FindControl<Button>("Feedback")!;
            var open = bar.FindControl<Button>("OpenCsv")!;
            Assert.True(status.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.True(status.Flyout!.IsOpen);
            Assert.True(open.Focus(NavigationMethod.Tab));
            Assert.True(status.Flyout.IsOpen);
            bar.ShowFeedback(null, null, null, null, null, null, null, false);
            Assert.False(status.Flyout.IsOpen);
            Assert.True(open.IsFocused);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void PaneMenuUsesTheSameCommandsAndReturnsFocusOnEscape()
    {
        int invoked = 0;
        var toolbar = new ChartToolbar { CanFit = false, FitCommand = new PresentationCommand(() => invoked++) };
        var window = new Window { Width = 156, Height = 380, Content = toolbar };
        window.Show();
        try
        {
            toolbar.ShowSource("SYN", "Details", new[] { "M5" }, "M5", false);
            window.UpdateLayout();
            var pane = toolbar.FindControl<Button>("Pane")!;
            var fit = toolbar.FindControl<Button>("MenuFit")!;
            Assert.True(fit.IsVisible);
            Assert.False(fit.IsEnabled);
            toolbar.CanFit = true;
            Assert.True(fit.IsEnabled);
            Assert.Same(toolbar.FitCommand, fit.Command);
            pane.Focus(NavigationMethod.Tab);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.UpdateLayout();
            Assert.True(pane.Flyout!.IsOpen);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(pane.Flyout.IsOpen);
            Assert.True(pane.IsFocused);
            Assert.Equal(0, invoked);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void SettingsValidationApplyCancelAndSceneResetUseActualSharedPanel()
    {
        var window = new GalleryWindow(new("settings")); window.Show();
        try
        {
            T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            var panel = Assert.Single(window.GetVisualDescendants().OfType<SettingsPanel>());
            Find<TextBox>("DisplayName").Text = "";
            Assert.False(window.SceneState.CanApply); Assert.False(panel.CanApply); Assert.NotEmpty(panel.ErrorText!);
            Find<TextBox>("DisplayName").Text = "Saved sample";
            panel.ApplyCommand!.Execute(null);
            Find<TextBox>("DisplayName").Text = "Unsaved draft";
            panel.CancelCommand!.Execute(null);
            Assert.Equal("Saved sample", Find<TextBox>("DisplayName").Text);
            window.ResetScene(); window.UpdateLayout();
            Assert.Equal("Research chart", window.SceneState.DisplayName);
            Assert.Equal("Research chart", Find<TextBox>("DisplayName").Text);
            Assert.Equal("settings", window.Scene);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("typography")]
    [InlineData("spacing")]
    [InlineData("icons")]
    [InlineData("navigation")]
    [InlineData("layouts")]
    [InlineData("controls")]
    [InlineData("toolbar")]
    [InlineData("settings")]
    [InlineData("library")]
    [InlineData("empty")]
    [InlineData("calendar")]
    [InlineData("conflict")]
    public void EveryStartupSceneCanResetAndCompact(string scene)
    {
        var window = new GalleryWindow(new(scene, true)); window.Show();
        try
        {
            window.SceneState.DisplayName = "Changed"; window.ResetScene(); window.UpdateLayout();
            Assert.Equal(scene, window.Scene); Assert.Equal("Research chart", window.SceneState.DisplayName);
            Assert.True(window.Bounds.Width < 700);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void LibraryActionsKeepInventoryDuringScanAndResetTheScene()
    {
        var window = new GalleryWindow(new("toolbar")); window.Show();
        try
        {
            T Find<T>(string name) where T : Control =>
                window.GetVisualDescendants().OfType<DataLibraryPanel>().Single().FindControl<T>(name)!;
            window.KeyPress(Key.D4, RawInputModifiers.Control, PhysicalKey.Digit4, null);
            window.KeyRelease(Key.D4, RawInputModifiers.Control, PhysicalKey.Digit4, null);
            window.UpdateLayout();
            Assert.Equal("library", window.Scene);
            void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(4, Find<ListBox>("Files").ItemCount);
            Click("Add");
            Assert.Equal(2, Find<ListBox>("Folders").ItemCount);
            Click("Rescan");
            Assert.False(Find<Button>("Add").IsEnabled);
            Assert.False(Find<Button>("Rescan").IsEnabled);
            Assert.True(Find<Button>("Cancel").IsEnabled);
            Assert.Equal(1, Find<ListBox>("Files").ItemCount);
            Click("Cancel");
            Assert.Contains("Canceled", Find<TextBlock>("Status").Text);
            Assert.True(Find<Button>("Rescan").IsEnabled);
            window.ResetScene(); window.UpdateLayout();
            Assert.Equal(1, Find<ListBox>("Folders").ItemCount);
            Assert.False(Find<Button>("Cancel").IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ManageCacheNarrowsScopeAndResetRestoresTheGallery()
    {
        var window = new GalleryWindow(new("library"));
        window.Show();
        try
        {
            DataLibraryPanel Panel() => Assert.Single(window.GetVisualDescendants().OfType<DataLibraryPanel>());
            T Find<T>(string name) where T : Control => Panel().FindControl<T>(name)!;
            void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var files = Find<ListBox>("Files");
            files.SelectedIndex = 1;
            files.SelectedItems!.Add(files.Items[3]);
            Click("Manage");
            Assert.True(Panel().Managing);
            Assert.Equal(2, Find<ListBox>("Details").ItemCount);
            var scope = Find<ComboBox>("Scope");
            Assert.Equal("Selected recordings (2)", scope.SelectedItem!.ToString());
            scope.SelectedIndex = 2;
            Assert.Equal(4, Find<ListBox>("Details").ItemCount);
            Click("Clear");
            Assert.True(Find<Button>("Refresh").IsVisible);
            Click("Refresh");
            Assert.False(Find<Button>("Clear").IsEnabled);
            Click("Rebuild");
            Assert.False(scope.IsEnabled);
            Assert.False(Find<Button>("Back").IsEnabled);
            Click("Stop");
            Assert.Equal("Canceled", Find<TextBlock>("Totals").Text);
            Click("Back");
            Assert.False(Panel().Managing);
            window.ResetScene();
            window.UpdateLayout();
            Click("Manage");
            Assert.True(Find<Button>("Clear").IsEnabled);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void InvalidStartupArgumentsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => GalleryOptions.Parse(["--scene", "unknown"]));
        Assert.Throws<ArgumentException>(() => GalleryOptions.Parse(["--scene"]));
        Assert.Equal(new("toolbar", true), GalleryOptions.Parse(["--scene", "toolbar", "--compact"]));
    }
}
