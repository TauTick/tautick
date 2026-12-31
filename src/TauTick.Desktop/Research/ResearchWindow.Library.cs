using Avalonia.Platform.Storage;
using TauTick.Adapters.Databento;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Research;

internal partial class ResearchWindow
{
    private IReadOnlyList<RecordingInventory> inventory = [];
    private RecordingInventory[] choices = [];
    private string? inspectedPath;
    private IReadOnlyList<HistoryPin> pins = [];
    private ResearchInput[] csv = [];
    private LocalMarketData Library => history.Library;

    private void WireLibrary()
    {
        Register.Click += (_, _) => Run("Reading headers", async stop =>
        {
            string? path = PathEntry.Text?.Trim();
            if (string.IsNullOrEmpty(path) || File.Exists(path))
                path = (await StorageProvider.OpenFolderPickerAsync(new() { Title = "Register MBO folder" })).FirstOrDefault()?.TryGetLocalPath();
            if (path == null) return;
            stop.ThrowIfCancellationRequested();
            PathEntry.Text = path;
            var files = await Task.Run(() => Library.RegisterFolder(path, stop), stop);
            await RefreshLibrary(stop);
            Status.Text = $"{files.Count} headers registered. Select a contract and UTC period.";
        });
        Csv.Click += (_, _) => Run("Reading minute candles", async stop =>
        {
            string? path = PathEntry.Text?.Trim();
            if (string.IsNullOrEmpty(path) || Directory.Exists(path))
                path = (await StorageProvider.OpenFilePickerAsync(new() { Title = "Minute CSV" })).FirstOrDefault()?.TryGetLocalPath();
            if (path == null) return;
            var result = await Task.Run(() => ResearchInputs.CandlesAsync(path, stop), stop);
            stop.ThrowIfCancellationRequested();
            PathEntry.Text = path;
            csv = result.Contracts.Select(c => new ResearchInput(c.Instrument, Minutes: c, CsvRevision: result.Revision)).ToArray();
            Contract.ItemsSource = csv.Select(c => $"{c.Instrument.Symbol} · CSV · {c.Identity.InstrumentId}").ToArray();
            Contract.SelectedIndex = 0;
            ChooseContract();
            Status.Text = "Choose a contract and load candles. Refresh returns to MBO recordings.";
        });
        Refresh.Click += (_, _) => Run("Reading catalog", RefreshLibrary);
        Contract.SelectionChanged += (_, _) => ChooseContract();
        Sources.SelectionChanged += (_, e) =>
        {
            int index = e.AddedItems.Count == 0 ? Sources.SelectedIndex : Sources.Items.IndexOf(e.AddedItems[^1]);
            inspectedPath = index >= 0 && index < choices.Length ? choices[index].Path : null;
            DescribeSource();
        };
        Browse.Click += (_, _) => Run("Loading candles", Load);
        Pin.Click += (_, _) => Run("Protecting chart files", async stop =>
        {
            var view = Current;
            var pin = await Task.Run(() => Library.PinAsync($"{view.Input.Instrument.Symbol} {view.Start:u} {view.Width:g} {Guid.NewGuid():N}",
                view.Input.Request(view.Start, view.End), view.Width, stop), stop);
            await RefreshUsage(stop);
            Pins.SelectedIndex = pins.ToList().IndexOf(pin);
        });
        Unpin.Click += (_, _) => Run("Releasing pin", async stop =>
        {
            var pin = SelectedPin();
            await Task.Run(() => Library.Unpin(pin.Name), stop);
            await RefreshUsage(stop);
        });
        ReadPin.Click += (_, _) => Run("Loading pin", async stop =>
        {
            var pin = SelectedPin();
            var width = pin.Interval ?? throw new InvalidOperationException("This pin holds executions only.");
            await LoadHistory(pin.Request(), width, stop);
        });
    }

    private HistoryPin SelectedPin() => Pins.SelectedIndex >= 0 ? pins[Pins.SelectedIndex] :
        throw new InvalidOperationException("Select a pin first.");

    private async Task RefreshLibrary(CancellationToken stop)
    {
        RefreshJournal();
        var items = await Task.Run(() => Library.Discover(cancellation: stop), stop);
        stop.ThrowIfCancellationRequested();
        csv = [];
        inventory = items;
        Contract.ItemsSource = items.Select(r => r.Contract.Symbol).Distinct().Order().ToArray();
        Contract.SelectedIndex = items.Count == 0 ? -1 : 0;
        ChooseContract();
        await RefreshUsage(stop);
    }

    private async Task RefreshUsage(CancellationToken stop)
    {
        var (disk, saved) = await Task.Run(() => (Library.DiskUsage(), Library.Pins()), stop);
        stop.ThrowIfCancellationRequested();
        var memory = Library.MemoryUsage;
        Usage.Text = $"{disk.Bytes:N0} bytes on disk · {disk.PinnedBytes:N0} pinned · {memory.ResidentBytes:N0} resident";
        string? selected = Pins.SelectedIndex >= 0 ? pins[Pins.SelectedIndex].Name : null;
        pins = saved;
        ShowPins(pins.Count == 0 ? -1 : Math.Max(0, pins.ToList().FindIndex(p => p.Name == selected)));
    }

    private void ShowPins(int selectedIndex)
    {
        Pins.ItemsSource = pins.Select((p, index) => $"{index + 1} · {p.Symbol}" +
            (p.TickSize is { } tick ? FormattableString.Invariant($" · tick {tick:G29}") : "") +
            $" · {p.Interval:g} · {Zone.Format(p.StartUtc)} – {Zone.Format(p.EndUtc)}").ToArray();
        Pins.SelectedIndex = selectedIndex;
    }

    private void ChooseContract()
    {
        inspectedPath = null;
        choices = [];
        Sources.ItemsSource = null;
        Inventory.Text = "";
        if (Contract.SelectedIndex < 0) return;
        if (csv.Length > 0)
        {
            var bars = csv[Contract.SelectedIndex].Minutes!.Bars;
            PeriodFrom.Text = Format(bars[0].StartUtc);
            PeriodTo.Text = Format(bars[^1].EndUtc);
            Inventory.Text = $"Minute CSV · {bars.Count:N0} candles · no executions or MBO depth";
            return;
        }
        choices = inventory.Where(r => r.Contract.Symbol == Contract.SelectedItem as string).OrderBy(r => r.DeclaredStart).ToArray();
        if (choices.Length == 0) return;
        PeriodFrom.Text = HistoryWorkspace.Utc(choices[0].DeclaredStart).ToString("yyyy-MM-dd");
        PeriodTo.Text = HistoryWorkspace.Utc(choices[^1].DeclaredStart).AddDays(1).ToString("yyyy-MM-dd");
        ShowSources();
    }

    private void ShowSources()
    {
        Sources.ItemsSource = choices.Select((r,i) => $"{i+1} · {HistoryWorkspace.Utc(r.DeclaredStart):yyyy-MM-dd} · {r.Availability} · {r.Contract.Id} · {Path.GetFileName(r.Path)}").ToArray();
        Sources.SelectedIndex = 0;
        DescribeSource();
    }

    private void DescribeSource()
    {
        if (csv.Length > 0) return;
        var item = choices.FirstOrDefault(c => c.Path == inspectedPath);
        if (item == null) { Inventory.Text = ""; return; }
        var source = active.View?.Input.Source;
        var selected = item.Availability != RecordingAvailability.Changed &&
            source?.Symbol == item.Contract.Symbol && source.InstrumentId == item.Contract.Id
            ? source.Segments.FirstOrDefault(s => s.Origin.Path == item.Path && s.Origin.Revision == item.Revision)
            : null;
        Inventory.Text = $"{item.Path}\n{item.Schema} · declared {HistoryWorkspace.Utc(item.DeclaredStart):u} – " +
            (item.DeclaredEnd is { } end ? $"{HistoryWorkspace.Utc(end):u}" : "unknown") + "\n" +
            (item.CoverageChecked ? $"{item.Coverage.Count} covered spans · {item.Quiet.Count} quiet · {item.Gaps.Count} gaps" : "Unverified coverage") +
            $"\nCached · M1 {(item.MinutesCached ? "yes" : "no")} · trades {(item.ExecutionsCached ? "yes" : "no")}" +
            (selected == null ? "" : $"\nLoaded · {selected.SelectionReason}\n{selected.Origin.Revision}");
    }

    private async Task Load(CancellationToken stop)
    {
        var start = Parse(PeriodFrom);
        var end = Parse(PeriodTo);
        var width = Widths[OverviewWidth.SelectedIndex];
        if (Contract.SelectedIndex < 0) throw new InvalidOperationException("Select a contract first.");
        if (csv.Length > 0)
        {
            var input = csv[Contract.SelectedIndex];
            var view = await Task.Run(() => history.Inspect(input, start, end, width, stop), stop);
            stop.ThrowIfCancellationRequested();
            active.Open(view);
            UpdatePane();
            return;
        }
        string[]? paths = Override.IsChecked == true ? Sources.SelectedItems!.Cast<string>()
            .Select(label => choices[Sources.Items.Cast<string>().ToList().IndexOf(label)].Path).ToArray() : null;
        await LoadHistory(new((string)Contract.SelectedItem!, start, end, SourcePaths: paths), width, stop);
    }

    private async Task LoadHistory(HistoryRequest request, TimeSpan width, CancellationToken stop)
    {
        bool append = false;
        await Task.Run(async () =>
        {
            await foreach (var view in history.Browse(request, width, stop))
            {
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    stop.ThrowIfCancellationRequested();
                    PublishHistory(view, append, request.EndUtc);
                    append = true;
                });
            }
        }, stop);
        await RefreshInventory(request.Symbol, stop);
    }

    internal void PublishHistory(HistoryView view, bool append, DateTimeOffset end)
    {
        active.Open(view, append);
        UpdatePane(continuing: append);
        Status.Text = firstPick != null ? "Pick the last candle." :
            view.Provisional ? $"Loading through {end:u} · preview through {view.End:u}. Later prints can revise candles." :
            $"Loaded {view.Rows.Count:N0} intervals. Click a candle or pick a range.";
    }

    private async Task RefreshInventory(string symbol, CancellationToken stop)
    {
        await RefreshUsage(stop);
        var updated = await Task.Run(() => Library.Discover(symbol, stop), stop);
        stop.ThrowIfCancellationRequested();
        inventory = inventory.Where(r => r.Contract.Symbol != symbol).Concat(updated).ToArray();
        if (csv.Length == 0 && Contract.SelectedItem as string == symbol)
        {
            var inspected = inspectedPath;
            var selected = Sources.SelectedItems!.Cast<string>().Select(label =>
                choices[Sources.Items.Cast<string>().ToList().IndexOf(label)].Path).ToHashSet();
            choices = updated.OrderBy(r => r.DeclaredStart).ToArray();
            ShowSources();
            Sources.SelectedItems!.Clear();
            for (int i = 0; i < choices.Length; i++)
                if (selected.Contains(choices[i].Path)) Sources.SelectedItems.Add(Sources.Items[i]);
            if (choices.Any(c => c.Path == inspected)) inspectedPath = inspected;
            DescribeSource();
        }
    }
}
