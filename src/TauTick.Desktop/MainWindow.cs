using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TauTick.Charting;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.UI;

namespace TauTick.Desktop;

public sealed class MainWindow : Window
{
    private readonly TextBlock _status = new() { Name = "WorkspaceStatus", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "tauCaption" }, Margin = new(8, 4) };
    private readonly TextBlock _appearanceWarning = new()
    {
        Text = "Appearance changed for this session only. Check the settings folder and choose the appearance again.",
        TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "tauError" }, Margin = new(8, 4), IsVisible = false
    };
    private readonly ContentControl _content = new();
    private ContentTab? _presentedTab;
    private readonly WindowHeader _header = new();
    private ContentTabBar _tabs => _header.Tabs;
    private readonly Button _retrySave = new() { Name = "RetryWorkspaceSave", Margin = new(8, 0, 0, 8), Content = "Retry", Classes = { "tau", "primary" }, IsVisible = false };
    private readonly Button _discardAndClose = new() { Content = "Close without saving", Classes = { "tau" }, IsVisible = false };
    private bool _allowClose;
    private bool _layoutClose;
    private bool _resumeCloseAfterPersistence;
    private CloseIntent _failedSaveIntent;
    private enum CloseIntent { None, Window, Application }
    private WindowGeometry? _normalBounds;
    private readonly bool _startup;
    internal WorkspaceStore? Store { get; }
    internal WorkspaceWindow Model { get; }
    internal WorkspaceController Controller { get; }
    public IChartHost ChartHost => Controller;
    public BarChart Chart => Controller.InitialChart.LatestChart;
    public CsvViewerSession Session => Controller.InitialChart.Session;

    public MainWindow(IHistoricalBarReader? reader = null, ICsvFilePicker? picker = null, string? notice = null, WorkspaceStore? store = null)
        : this(new WorkspaceController(reader, picker, new DisplayTimePreference(
            store == null ? DesktopStorage.Root : Path.GetDirectoryName(store.Path))), null, store, true)
    { if (notice is not null) SetStatus(notice); }

    internal MainWindow(WorkspaceController controller, WorkspaceWindow model, WorkspaceStore? store)
        : this(controller, model, store, false) { }

    private MainWindow(WorkspaceController controller, WorkspaceWindow? model, WorkspaceStore? store, bool startup)
    {
        Title = "TauTick — Workspace";
        Width = 1200; Height = 800; MinWidth = 560; MinHeight = 380;
        WindowHeader.ConfigureWindow(this);
        Controller = controller; Model = model ?? controller.Windows[0]; Model.Host = this;
        Store = store; _startup = startup;
        var menu = new WorkspaceMenu();
        _header.ApplicationMenu = menu;
        menu.TimeZone.Click += async (_, _) => await new TimeZoneDialog(Controller.DisplayTime).ShowDialog(this);
        menu.Research.Click += (_, _) => new Research.ResearchWindow(DesktopStorage.Root, Controller.DisplayTime).Show(this);
        menu.Library.Click += (_, _) =>
        {
            if (OwnedWindows.OfType<DataLibraryWindow>().FirstOrDefault() is { } library) library.Activate();
            else
            {
                var manager = new DataLibraryWindow(DesktopStorage.Root);
                manager.Closed += async (_, _) =>
                {
                    if ((!manager.ImportRequested && manager.SelectedRecipe == null) ||
                        Controller.IsClosed || Model.SelectedTab is not { } tab) return;
                    var target = tab.ActiveChartId is { } id && tab.Charts.TryGetValue(id, out var chart)
                        ? chart : Controller.AddChart(tab);
                    if (manager.SelectedRecipe is { } recipe)
                    {
                        var dialog = new HistoryPickerWindow(DesktopStorage.Root, target, recipe);
                        await target.OpenInputAsync(() => dialog.ShowDialog<HistoryChoice?>(this));
                        if (!dialog.ImportRequested) return;
                    }
                    await target.OpenInputAsync();
                };
                manager.Show(this);
            }
        };
        menu.AddChart.Click += (_, _) => Controller.AddChart(Model.SelectedTab);
        menu.LightMode.Click += (_, _) => ChooseAppearance(ThemeVariant.Light);
        menu.DarkMode.Click += (_, _) => ChooseAppearance(ThemeVariant.Dark);
        menu.SaveWorkspace.Click += async (_, _) => await ChooseWorkspaceAsync(save: true);
        menu.LoadWorkspace.Click += async (_, _) => await ChooseWorkspaceAsync(save: false);
        menu.ExitApplication.Click += async (_, _) => await ExitAsync();
        _retrySave.Click += async (_, _) => await RetrySaveAsync();
        _discardAndClose.Click += (_, _) => CompleteClose(_failedSaveIntent);
        AutomationProperties.SetAutomationId(_status, "WorkspaceStatus");
        AutomationProperties.SetAutomationId(_appearanceWarning, "AppearanceWarning");
        AutomationProperties.SetLiveSetting(_appearanceWarning, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_retrySave, "RetryWorkspaceSave");
        AutomationProperties.SetAutomationId(_discardAndClose, "CloseWithoutSaving");
        var recovery = new WrapPanel { ItemSpacing = 8, Children = { _retrySave, _discardAndClose } };
        var header = new StackPanel { Children = { _header, _status, recovery, _appearanceWarning } };
        _status.IsVisible = false;
        var root = new DockPanel(); DockPanel.SetDock(header, Avalonia.Controls.Dock.Top);
        root.Children.Add(header); root.Children.Add(_content); Content = root;
        _tabs.AddRequested += () => Controller.AddTab(Model);
        _tabs.NewChartRequested += () => { if (Model.SelectedTab is { } tab) Controller.AddWidget(tab); };
        _tabs.SelectionRequested += id => Controller.SelectTab(Model, Model.Tabs.Single(t => t.Id.ToString() == id));
        _tabs.CloseRequested += id => Controller.CloseTab(Model.Tabs.Single(t => t.Id.ToString() == id));
        _tabs.DetachRequested += id => Controller.DetachTab(Model.Tabs.Single(t => t.Id.ToString() == id));
        _tabs.RenameRequested += (id, name) => Controller.Rename(Model.Tabs.Single(t => t.Id.ToString() == id), name);
        _tabs.DragMoved += drag => Drag(drag, false);
        _tabs.DragCompleted += drag => Drag(drag, true);
        _tabs.DragCancelled += ClearInsertion;
        Controller.Changed += Refresh;
        Controller.PersistenceCompleted += PersistenceCompleted;
        Activated += (_, _) => Controller.ActivateWindow(Model);
        Opened += async (_, _) =>
        {
            TrackBounds();
            if (!_startup || Store is null) return;
            await LoadAsync(null);
        };
        PositionChanged += (_, _) => TrackBounds(); SizeChanged += (_, _) => TrackBounds();
        Closing += async (_, e) =>
        {
            _tabs.CancelDrag();
            if (_allowClose || Store is null) return;
            if (Controller.Windows.Count > 1 && !Controller.PersistenceBusy) return;
            e.Cancel = true;
            if (Controller.PersistenceBusy) { _resumeCloseAfterPersistence = true; return; }
            await SaveAndCloseAsync(CloseIntent.Window);
        };
        Closed += (_, _) =>
        {
            Controller.Changed -= Refresh;
            Controller.PersistenceCompleted -= PersistenceCompleted;
            if (!_layoutClose) Controller.CloseWindow(Model);
        };
        KeyDown += async (_, e) =>
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.Control || Model.SelectedTab is not { } tab
                || tab.ActiveChartId is not { } id || !tab.Charts.TryGetValue(id, out var chart)) return;
            if (e.Key == Key.O)
            {
                e.Handled = true;
                if (!chart.IsRestoring && !chart.Session.IsBusy)
                {
                    Controller.ActivateChart(id);
                    if (chart.LatestChart.FindAncestorOfType<ChartView>() is { } view) await view.ChooseInstrumentAsync();
                }
            }
            else if (e.Key == Key.D0) { e.Handled = true; Controller.ActivateChart(id); chart.FitToData(); }
            else if (e.Key == Key.I) { e.Handled = true; chart.OpenIndicators(); }
        };
        Refresh();
    }

    // Dock replaces presenters during layout. Resolve the surviving surface
    // after that work, unless the user has left this window or tab.
    internal void FocusAfterPaneClose(ContentTab tab)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_presentedTab != tab || !IsActive) return;
            Control? target = tab.ActiveChartId is { } id ? tab.Charts.GetValueOrDefault(id)?.LatestChart
                : _content.GetVisualDescendants().OfType<WidgetChooser>().FirstOrDefault(c => c.IsEffectivelyVisible)
                    ?.FindControl<Button>("ChooseWidget");
            target?.Focus();
        }, DispatcherPriority.ContextIdle);
    }

    internal void ReleaseContent()
    {
        _content.Content = null;
        _presentedTab?.ReleaseSurface();
        _presentedTab = null;
    }
    internal void CloseForLayout() { _layoutClose = true; _allowClose = true; Close(); }
    private void Refresh()
    {
        if (Controller.IsClosed) return;
        _tabs.SetTabs(Model.Tabs.Select(t => new ContentTabItem(t.Id.ToString(), t.Title)), Model.SelectedTabId?.ToString());
        var selected = Model.SelectedTab;
        if (!ReferenceEquals(selected, _presentedTab))
        {
            ReleaseContent();
            _presentedTab = selected;
            _content.Content = selected?.Surface;
        }
        if (Controller.Notice is { } notice) SetStatus(notice);
        Title = "TauTick — Workspace";
    }
    private void Drag(ContentTabDrag drag, bool complete)
    {
        var tab = Controller.Tabs.FirstOrDefault(t => t.Id.ToString() == drag.Id);
        if (tab is null) { ClearInsertion(); return; }
        // Only the foremost workspace window under the pointer can receive a drop.
        // A covered strip behind another window's ordinary content is not a target.
        var hit = Controller.Windows.OrderByDescending(w => w.ActivationOrder).FirstOrDefault(w => Contains(w, drag.Position));
        var insertion = hit?.Host?._tabs.InsertionAt(drag.Position);
        foreach (var window in Controller.Windows)
        {
            window.Host?._tabs.ShowInsertion(window == hit ? insertion : null);
        }
        if (!complete) return;
        ClearInsertion();
        if (hit is not null && insertion is { } index) Controller.MoveTab(tab, hit, index);
        else if (hit is null)
            Controller.DetachTab(tab, drag.Position);
        // A release over ordinary window content is a cancelled transfer.
    }
    private static bool Contains(WorkspaceWindow window, PixelPoint point) => window.Host is { IsVisible: true } host
        && host.WindowState != WindowState.Minimized
        && new PixelRect(host.Position, PixelSize.FromSize(host.Bounds.Size, host.RenderScaling)).Contains(point);
    private void ClearInsertion() { foreach (var window in Controller.Windows) window.Host?._tabs.ShowInsertion(null); }

    private void ChooseAppearance(ThemeVariant variant)
    {
        Application.Current!.RequestedThemeVariant = variant;
        try
        {
            DesktopStorage.Appearance.Save(variant);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _appearanceWarning.IsVisible = true;
            return;
        }

        foreach (var window in Controller.Windows)
            if (window.Host is { } host) host._appearanceWarning.IsVisible = false;
    }

    private async Task<bool> PersistAsync(Func<WorkspaceStore, Task<bool>> operation)
    {
        if (Store is null || Controller.IsClosed || !Controller.TryBeginPersistence()) return false;
        try { return await operation(Store); }
        finally { await Controller.EndPersistenceAsync(); }
    }

    private Task<bool> ChooseWorkspaceAsync(bool save) => PersistAsync(async store =>
    {
        IReadOnlyList<string> names;
        try { names = await Task.Run(store.Names); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetStatus("The saved workspace folder could not be read. The current arrangement was kept.");
            return false;
        }
        if (Controller.IsClosed || !IsVisible) return false;
        var dialog = new WorkspaceDialog(save, Controller.Name, names);
        var choice = await dialog.ShowDialog<WorkspaceChoice?>(this);
        if (choice is null || Controller.IsClosed) return false;
        if (save) return await SaveCoreAsync(store, choice.Name);
        var selected = choice.File is { } path ? new WorkspaceStore(path) : store.Named(choice.Name!);
        return await LoadCoreAsync(selected, startup: false);
    });

    public Task<bool> SaveAsync(bool saveNamed = false) =>
        PersistAsync(store => SaveCoreAsync(store, saveNamed ? Controller.Name : null));

    private async Task<bool> SaveCoreAsync(WorkspaceStore store, string? name, CloseIntent intent = CloseIntent.None)
    {
        try
        {
            var state = Controller.Capture() with { Name = name ?? Controller.Name };
            if (name is not null) await store.Named(name).SaveAsync(state);
            await store.SaveAsync(state);
            Controller.Name = state.Name;
            if (name is not null)
            {
                var confirmation = $"Workspace “{name}” saved.";
                SetStatus(confirmation);
                DispatcherTimer.RunOnce(() =>
                {
                    if (_status.Text == confirmation) _status.IsVisible = false;
                }, TimeSpan.FromSeconds(4));
            }
            ClearSaveRecovery();
            return true;
        }
        catch (Exception)
        {
            if (name is not null)
            {
                SetStatus("Could not complete the workspace save. Check the settings folder and chart settings, then choose Save workspace again.");
                return false;
            }
            SetStatus("The arrangement could not be saved. Check the settings folder and chart settings, then Retry or Close without saving.");
            _failedSaveIntent = intent;
            _retrySave.IsVisible = _discardAndClose.IsVisible = true; return false;
        }
    }

    internal Task<bool> LoadAsync(string? name) =>
        PersistAsync(store => LoadCoreAsync(name is null ? store : store.Named(name), startup: name is null));

    private async Task<bool> LoadCoreAsync(WorkspaceStore store, bool startup)
    {
        if (startup)
        {
            // Let native initial sizing settle before restoring the visible host.
            // Hold persistence ownership while queued so an early exit cannot
            // overwrite the saved arrangement with the initial empty window.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        }
        var loaded = await store.LoadAsync();
        if (Controller.IsClosed) return false;
        if (loaded.State is { } state)
        {
            ClearSaveRecovery();
            _status.IsVisible = false;
            await Controller.RestoreAsync(state, Model);
        }
        if (!startup && loaded.State is null) SetStatus("The selected layout could not be read. The current arrangement was kept.");
        else if (loaded.Error is { } error) SetStatus(error);
        return loaded.State is not null;
    }
    internal Task ExitAsync() => Controller.ExitAsync(Model);
    internal Task SaveAndExitAsync() => SaveAndCloseAsync(CloseIntent.Application);
    private async Task SaveAndCloseAsync(CloseIntent intent)
    {
        if (Controller.IsClosed) return;
        if (Store is null || (intent == CloseIntent.Window && Controller.Windows.Count > 1)
            || await PersistAsync(store => SaveCoreAsync(store, null, intent)))
            CompleteClose(intent);
    }
    private async Task RetrySaveAsync()
    {
        if (_failedSaveIntent == CloseIntent.None) await SaveAsync();
        else if (_failedSaveIntent == CloseIntent.Application) await ExitAsync();
        else await SaveAndCloseAsync(CloseIntent.Window);
    }
    private void ClearSaveRecovery()
    {
        _failedSaveIntent = CloseIntent.None;
        _retrySave.IsVisible = _discardAndClose.IsVisible = false;
    }
    private void CompleteClose(CloseIntent intent)
    {
        if (intent == CloseIntent.Application) Controller.Close();
        else { _allowClose = true; Close(); }
    }
    private void PersistenceCompleted()
    {
        if (!_resumeCloseAfterPersistence || Controller.IsClosed) return;
        _resumeCloseAfterPersistence = false;
        Dispatcher.UIThread.Post(async () => await SaveAndCloseAsync(CloseIntent.Window));
    }
    internal WindowGeometry CaptureGeometry() => (_normalBounds ?? new(Position.X, Position.Y, Width, Height, false)) with { Maximized = WindowState == WindowState.Maximized };
    internal void SetRestoredNormalGeometry(WindowGeometry geometry)
    {
        _normalBounds = geometry with { Maximized = false };
        // A detached window is positioned before Show. Its first native DPI
        // and layout updates can still replace the requested client size.
        // Supply the header's one-shot restore after that initial layout.
        if (!IsLoaded && !geometry.Maximized) Loaded += RestoreAfterLoad;
        else SetHeaderBounds();

        void RestoreAfterLoad(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            Loaded -= RestoreAfterLoad;
            SetHeaderBounds();
        }

        void SetHeaderBounds() =>
            _header.SetRestoreBounds(new(geometry.Width, geometry.Height), new((int)geometry.X, (int)geometry.Y));
    }
    private void TrackBounds()
    {
        if (WindowState == WindowState.Normal && double.IsFinite(Width) && double.IsFinite(Height) && Width > 0 && Height > 0)
            _normalBounds = new(Position.X, Position.Y, Width, Height, false);
    }
    private void SetStatus(string message) { _status.Text = message; _status.IsVisible = true; }
}
