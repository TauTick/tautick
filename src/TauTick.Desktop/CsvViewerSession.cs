using Avalonia.Threading;
using TauTick.Desktop.Workspace;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Desktop;

/// <summary>UI-thread-owned orchestration. A failed attempt never changes the accepted dataset.</summary>
public sealed class CsvViewerSession
{
    private readonly ICsvFilePicker picker;
    private readonly Func<IHistoricalBarReader>? createReader;
    private readonly LocalMarketData? historyCache;
    private readonly Func<int?>? restoreYear;
    private readonly Func<IReadOnlyList<RecordedContract>, CancellationToken, Task<RecordedContract?>>? choose;

    public CsvViewerSession(Func<IHistoricalBarReader> createReader, ICsvFilePicker picker)
        => (this.createReader, this.picker) = (createReader, picker);

    internal CsvViewerSession(ICsvFilePicker picker, Func<int?> restoreYear,
        Func<IReadOnlyList<RecordedContract>, CancellationToken, Task<RecordedContract?>> choose, LocalMarketData? historyCache)
        => (this.picker, this.restoreYear, this.choose, this.historyCache) = (picker, restoreYear, choose, historyCache);

    public CsvViewerSession(IHistoricalBarReader reader, ICsvFilePicker picker) : this(() => reader, picker) { }

    private CancellationTokenSource? _operation;
    private IDisposable? chartLease;

    internal WorkspaceSource? Source { get; private set; }

    public event Action? Changed;
    public BarDataset? Dataset { get; private set; }
    public CsvInputReference? InputReference { get; private set; }
    public bool IsBusy { get; private set; }
    public bool IsClosed { get; private set; }
    public string Status { get; private set; } = "Ready";
    public string? Error { get; private set; }

    public Task OpenAsync() => OpenCoreAsync(picker.PickAsync, null);

    internal Task OpenCalendarAsync(HistoryChoice choice) => OpenCoreAsync(() =>
        Task.FromResult<CsvFile?>(choice.Synthetic is { } synthetic ? CsvFile.Local(synthetic.Path) :
            CsvFile.Recordings(choice.Selection!.Files.Select(f => f.Header.Path).ToArray())),
        null, calendar: choice);

    public Task RestoreAsync(CsvInputReference input) => RestoreAsync(input, null);

    internal Task RestoreAsync(CsvInputReference input, Action<WorkspaceSource, ReplayInput, CancellationToken>? inspect,
        bool restoreAnchors = false) => OpenCoreAsync(() =>
        Task.FromResult<CsvFile?>(input.Recordings is { } files
            ? CsvFile.Recordings(files.Select(f => f.Path).ToArray()) : CsvFile.Local(input.Path)), input, inspect, restoreAnchors);

    private async Task OpenCoreAsync(Func<Task<CsvFile?>> select, CsvInputReference? expected,
        Action<WorkspaceSource, ReplayInput, CancellationToken>? inspect = null, bool restoreAnchors = false,
        HistoryChoice? calendar = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsBusy || IsClosed) return;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        var token = operation.Token;
        IDisposable? pendingLease = null;
        IsBusy = true;
        Error = null;
        var syntheticDate = calendar?.Synthetic?.Date ?? expected?.SyntheticDay?.Date;
        Status = syntheticDate is { } date ? $"Generating {date:yyyy-MM-dd} UTC…" : "Choose a Databento file…";
        Changed?.Invoke();
        try
        {
            // Capture the UI's import configuration once for this attempt, before any worker work.
            var reader = createReader?.Invoke();
            // Native pickers have no cancellation token. A late selection is disposed and ignored on close.
            using var file = await select();
            if (IsClosed) return;
            if (file is null)
            {
                Status = "Selection canceled.";
                return;
            }
            if (syntheticDate == null) Status = $"Loading {file.Name}…";
            Changed?.Invoke();
            // Move BOTH stream opening and the reader's synchronous prefix/CPU work off the UI thread.
            // Keep the stream alive until the reader really finishes, including after cancellation.
            if (choose is not null)
            {
                var year = calendar?.Selection?.Year ?? restoreYear!();
                Task<RecordedContract?> Choose(IReadOnlyList<RecordedContract> contracts) => choose(contracts, token);
                (WorkspaceSource? Source, CsvInputReference? Input) result;
                if (syntheticDate is { } day)
                {
                    CanCancel = true;
                    Changed?.Invoke();
                    result = await Task.Run(() => CsvInputSnapshot.ReadAsync<WorkspaceSource?>(file, stream =>
                        Task.FromResult<WorkspaceSource?>(SyntheticSelection.Load(stream, day, calendar?.Synthetic?.Recipe,
                            expected?.SyntheticDay, token)), expected, token), token);
                }
                else if (file.RecordingPaths is not null || file.Name.EndsWith(".dbn.zst", StringComparison.OrdinalIgnoreCase))
                {
                    var paths = file.RecordingPaths ?? [file.LocalPath ??
                        throw new InvalidDataException("Choose a local daily MBO recording.")];
                    CanCancel = true;
                    Changed?.Invoke();
                    var progress = new Progress<string>(message =>
                    {
                        if (IsClosed || _operation != operation || token.IsCancellationRequested) return;
                        Status = message;
                        Changed?.Invoke();
                    });
                    result = await Task.Run(() => RecordingSelection.LoadAsync(paths, expected, year, Choose, progress,
                        token, historyCache, restoreAnchors, calendar?.Selection, lease => pendingLease = lease), token);
                }
                else result = await Task.Run(() => CsvInputSnapshot.ReadAsync(file, stream =>
                    WorkspaceSource.LoadCsvAsync(stream, file, expected, year, Choose, token), expected, token), token);
                if (inspect != null && result.Source is { Day: { } timeline } accepted)
                {
                    await Task.Run(async () =>
                    {
                        using var snapshot = await ReplayInput.OpenAsync(accepted, [result.Input!.Path], timeline.Revision, token);
                        inspect(accepted, snapshot, token);
                    }, token);
                }
                var (source, reference) = result;
                file.Dispose();
                token.ThrowIfCancellationRequested();
                if (IsClosed) return;
                if (source is null) { Status = "Selection canceled."; return; }
                if (calendar != null) source = source.WithTimeframe(calendar.Timeframe);
                InputReference = reference is null ? null : reference with
                {
                    SyntheticDay = syntheticDate is { } generated ? new(generated, source.Day!.Revision) : null,
                    Symbol = source.Instrument.Symbol,
                    InstrumentId = uint.Parse(source.Source.InstrumentId!, System.Globalization.CultureInfo.InvariantCulture)
                };
                chartLease?.Dispose();
                chartLease = pendingLease;
                pendingLease = null;
                Source = source;
                Dataset = source.Overview;
                Status = "Loaded.";
                return;
            }
            var loaded = await Task.Run(() => CsvInputSnapshot.ReadAsync(file,
                stream => reader!.ReadAsync(stream, file.Name, token), expected, token), token);
            file.Dispose();
            if (IsClosed || token.IsCancellationRequested) return;
            switch (loaded.Result)
            {
                case BarReadResult.Success success:
                    Dataset = success.Dataset;
                    InputReference = loaded.Input;
                    Status = "Loaded.";
                    break;
                case BarReadResult.Failure failure:
                    Error = FormatError(failure.Errors[0]);
                    if (failure.Errors.Count > 1) Error += $" (+{failure.Errors.Count - 1} more errors)";
                    Status = RetainedStatus;
                    break;
                default:
                    throw new InvalidOperationException("The reader returned no result.");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!IsClosed) Status = "Loading canceled.";
        }
        catch (Exception exception)
        {
            if (IsClosed) return;
            Error = exception switch
            {
                ChangedCsvInputException when syntheticDate != null => "The saved recipe has changed. Choose it again in Data Library.",
                ChangedCsvInputException => "The saved file has changed. Open the Databento file again to accept its current contents.",
                FileNotFoundException or DirectoryNotFoundException => "The selected file no longer exists. Choose it again or select another file.",
                UnauthorizedAccessException => "The selected file cannot be read. Check its access permissions.",
                CsvInputException csv => FormatError(csv.Error),
                InvalidDataException invalid => invalid.Message,
                IOException => "The selected file could not be read. It may be unavailable or in use.",
                NotSupportedException => "File selection or reading is unavailable on this desktop.",
                // Unexpected reader errors are distinct from format failures; do not expose paths or file contents.
                _ => $"An unexpected error occurred while opening the file ({exception.GetType().Name})."
            };
            Status = RetainedStatus;
        }
        finally
        {
            pendingLease?.Dispose();
            _operation = null;
            CanCancel = false;
            if (!IsClosed)
            {
                IsBusy = false;
                Changed?.Invoke();
            }
        }
    }

    internal bool CanCancel { get; private set; }

    internal void CancelImport()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!CanCancel || _operation is not { } operation) return;
        _ = ObserveCancellationAsync(operation);
        Status = "Canceling import…";
        Changed?.Invoke();
    }

    public void Close()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsClosed) return;
        IsClosed = true;
        IsBusy = false;
        Dataset = null;
        InputReference = null;
        Source = null;
        chartLease?.Dispose();
        chartLease = null;
        // CancelAsync marks the token immediately and executes reader callbacks off the UI thread.
        if (_operation is { } operation) _ = ObserveCancellationAsync(operation);
    }

    private static async Task ObserveCancellationAsync(CancellationTokenSource operation)
    {
        try { await operation.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* A reader's faulty cancellation callback cannot crash a closed window. */ }
    }

    private string RetainedStatus => Source is null && Dataset is null
        ? "No dataset loaded. Try another file."
        : "The previous chart and its metadata are unchanged.";

    private static string FormatError(ImportError error)
    {
        var context = error.RowNumber is { } row ? $" · row {row}" : "";
        if (error.Field is { } field) context += $" · field {field}";
        return $"{error.Kind}{context}: {error.Message}";
    }
}
