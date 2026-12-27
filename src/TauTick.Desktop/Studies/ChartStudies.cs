using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Threading;
using TauTick.Charting.Studies;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.Studies;

namespace TauTick.Desktop.Studies;

public sealed record StudyAppearance(string Color = "#F4CF78", double Width = 2);
public sealed record SavedStudy(StudyDescriptor Descriptor, StudyAppearance Appearance, string? AnchorInput = null);
public sealed class StudyInstance(SavedStudy saved)
{
    public SavedStudy Saved { get; internal set; } = saved;
    public StudyStatus Status { get; internal set; } = StudyStatus.WaitingForData;
    public string Message { get; internal set; } = "Waiting for OHLCV bars.";
    public object? Result { get; internal set; }
    internal IStudyRenderer? Renderer { get; set; }
    internal CancellationTokenSource? Cancellation { get; set; }
    internal long Generation { get; set; }
    internal VwapSettings? ReplaySettings { get; set; }
    internal IStudyDefinition? Definition { get; set; }
    internal string Label => $"{(Saved.Descriptor.Visible ? "●" : "○")} {Saved.Descriptor.TypeId.Replace("builtin.", "")} · {Saved.Descriptor.Id.ToString()[..6]}";
    public override string ToString() => $"{Label} · {Status}";
}

/// <summary>UI-thread owner, registered with the document. Workers only receive immutable inputs.
/// Extension registration includes calculation and presentation, independent of manager layout.</summary>
public sealed record StudyRegistration(IStudyDefinition Definition,
    Func<BarDataset, object, StudyAppearance, IStudyRenderer> CreateRenderer);

public sealed class ChartStudies : IChartSettingsParticipant
{
    private readonly IChartDocument _document;
    private readonly List<StudyInstance> _instances = [];
    private readonly Dictionary<string, StudyRegistration> _catalog;
    private BarDataset? _dataset;
    private bool _datasetStaged;
    private Task<string>? _fingerprint;
    private BarDataset? _fingerprintData;
    private CancellationTokenSource? _fingerprintCancellation;
    private bool _disposed;
    public ChartStudies(IChartDocument document, IEnumerable<StudyRegistration>? catalog = null)
    {
        _document = document;
        _catalog = (catalog ?? [new(new VwapDefinition(), (d, r, a) => new VwapRenderer(d, (VwapResult)r, a.Color, a.Width))])
            .ToDictionary(r => r.Definition.TypeId);
        document.DatasetChanged += DatasetChanged;
        DatasetChanged();
    }
    public string Key => "indicators";
    public IReadOnlyList<StudyInstance> Instances => _instances.AsReadOnly();
    public IEnumerable<StudyRegistration> Catalog => _catalog.Values;
    internal IEnumerable<VwapSettings> ReplaySettings => _instances.Select(i => i.ReplaySettings).OfType<VwapSettings>();
    public event Action? Changed;
    public Task Pending { get; private set; } = Task.CompletedTask;
    public IEnumerable<StudyVisual> Visuals => _dataset is { } data
        ? _instances.Where(i => i.Saved.Descriptor.Visible && i.Renderer is not null).Select(i => new StudyVisual(i.Saved.Descriptor.Id, data, i.Renderer!)) : [];

    /// <summary>Registers a built-in extension supplied by application composition, not a DLL loader.</summary>
    public void Register(StudyRegistration registration)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(registration);
        _catalog.Add(registration.Definition.TypeId, registration);
        foreach (var instance in _instances.Where(i => i.Saved.Descriptor.TypeId == registration.Definition.TypeId)) Start(instance);
        Changed?.Invoke();
    }

    public StudyInstance Add(string typeId)
    {
        Verify();
        var definition = _catalog[typeId].Definition;
        var instance = new StudyInstance(new(new(Guid.NewGuid(), typeId, 1, definition.DefaultSettings), new()));
        _instances.Add(instance);
        Start(instance);
        return instance;
    }
    public void Apply(StudyInstance instance, JsonElement settings, StudyAppearance appearance, bool bindAnchor = false)
    {
        Verify(instance);
        if (!Color.TryParse(appearance.Color, out _) || !double.IsFinite(appearance.Width) || appearance.Width is < 0.5 or > 10)
            throw new ArgumentException("Use a valid color and a line width from 0.5 to 10.");
        var descriptor = instance.Saved.Descriptor;
        _catalog[descriptor.TypeId].Definition.Validate(descriptor.Version, settings);
        string? binding = instance.Saved.AnchorInput;
        if (bindAnchor)
        {
            if (_fingerprint?.IsCompletedSuccessfully != true) throw new ArgumentException("Wait for the input to be prepared before selecting an anchor.");
            binding = _fingerprint.Result;
        }
        var calculationChanged = !JsonElement.DeepEquals(descriptor.Settings, settings) || binding != instance.Saved.AnchorInput;
        instance.Saved = new(descriptor with { Settings = settings.Clone() }, appearance, binding);
        if (calculationChanged) Start(instance);
        else { RecreateRenderer(instance); Changed?.Invoke(); }
    }
    public void SetVisible(StudyInstance instance, bool visible)
    {
        Verify(instance);
        instance.Saved = instance.Saved with { Descriptor = instance.Saved.Descriptor with { Visible = visible } };
        Changed?.Invoke();
    }
    public void Move(StudyInstance instance, int delta)
    {
        Verify(instance);
        var index = _instances.IndexOf(instance);
        _instances.RemoveAt(index);
        _instances.Insert(Math.Clamp(index + delta, 0, _instances.Count), instance);
        Changed?.Invoke();
    }
    public void Remove(StudyInstance instance)
    {
        Verify(instance);
        Release(instance);
        _instances.Remove(instance);
        ReplaySettingsChanged();
        instance.Status = StudyStatus.Disposed;
        instance.Message = "Removed.";
        Changed?.Invoke();
    }
    private void DatasetChanged()
    {
        StageDataset();
        if (!_datasetStaged || _disposed) return;
        _datasetStaged = false;
        Changed?.Invoke();
    }

    // Install each member's prepared values before notifying any member of a replay group.
    internal void StageDataset()
    {
        var workspace = (_document as ChartDocument)?.Source;
        var data = _document.Dataset;
        var input = workspace?.Overview ?? data;
        if (_disposed || (ReferenceEquals(_dataset, data) && ReferenceEquals(input, _fingerprintData))) return;
        _dataset = data;
        if (!ReferenceEquals(input, _fingerprintData))
        {
            CancelFingerprint();
            _fingerprintData = input;
            var prepared = workspace?.OverviewFingerprint;
            _fingerprintCancellation = input is null || prepared is not null ? null : new();
            var source = _fingerprintCancellation;
            _fingerprint = prepared is not null ? Task.FromResult(prepared) :
                input is null ? null : Task.Run(() => Fingerprint(input, source!.Token));
        }
        _datasetStaged = true;
        foreach (var instance in _instances) UpdateInput(instance);
    }
    private void Start(StudyInstance instance)
    {
        instance.ReplaySettings = null;
        instance.Definition = null;
        Configure(instance);
        ReplaySettingsChanged();
        UpdateInput(instance, settingsChanged: true);
        Changed?.Invoke();
    }
    private void ReplaySettingsChanged() => (_document as ChartDocument)?.Replay?.ConfigureStudies();

    private const string WrongInput = "Anchor belongs to a different or unverified input. Choose a different loaded bar, or explicitly bind the selected anchor to this dataset, then Apply.";
    private const string WaitingForAnchor = "Waiting for the anchor candle to publish.";
    private const string ReadyMessage = "Ready · accumulation over available data; gaps preserved.";

    private void Publish(StudyInstance instance, object? result, string? error)
    {
        instance.Result = error is null ? result : null;
        instance.Status = error is not null ? StudyStatus.Error : result is null ? StudyStatus.WaitingForData : StudyStatus.Ready;
        instance.Message = error ?? (result is not null ? ReadyMessage :
            instance.ReplaySettings?.AnchorUtcTicks is not null ? WaitingForAnchor : "Waiting for OHLCV bars.");
        RecreateRenderer(instance);
    }

    private void Configure(StudyInstance instance)
    {
        if (!_catalog.TryGetValue(instance.Saved.Descriptor.TypeId, out var registration))
        { instance.Status = StudyStatus.Unsupported; instance.Message = "Unknown study; saved settings retained."; return; }
        try
        {
            registration.Definition.Validate(instance.Saved.Descriptor.Version, instance.Saved.Descriptor.Settings);
            var appearance = instance.Saved.Appearance;
            if (!Color.TryParse(appearance.Color, out _) || !double.IsFinite(appearance.Width) || appearance.Width is < 0.5 or > 10)
                throw new ArgumentException("Unsupported saved appearance; settings retained.");
        }
        catch (Exception e) { instance.Status = StudyStatus.Unsupported; instance.Message = e.Message; return; }
        if ((registration.Definition.RequiredInput & ~StudyInput.Bars) != 0)
        { instance.Status = StudyStatus.Unsupported; instance.Message = $"Required input unavailable: {registration.Definition.RequiredInput}."; return; }
        var descriptor = instance.Saved.Descriptor;
        instance.Definition = registration.Definition;
        instance.ReplaySettings = registration.Definition is VwapDefinition ? descriptor.Settings.Deserialize<VwapSettings>() : null;
    }

    private void UpdateInput(StudyInstance instance, bool settingsChanged = false)
    {
        if (instance.Definition is not { } definition) { Release(instance); return; }
        var overview = _fingerprintData;
        var settings = instance.ReplaySettings;
        var anchor = settings?.AnchorUtcTicks;
        if (anchor.HasValue && instance.Saved.AnchorInput is { } digest &&
            (_document as ChartDocument)?.Source?.MigratedAnchor(digest, anchor.Value) is { } migrated)
            instance.Saved = instance.Saved with { AnchorInput = migrated };

        var saved = instance.Saved;
        string? AnchorError(string? identity) => anchor is not { } ticks ? null :
            saved.AnchorInput != identity ? WrongInput :
            overview?.ContainsStart(ticks) != true ? "Anchor must be an existing loaded bar's UTC start." : null;

        var chart = _document as ChartDocument;
        var frame = chart?.DisplayedReplay;
        var owner = chart?.Replay;
        var prepared = settings is null ? null : frame?.Vwaps.GetValueOrDefault(settings);
        var configuration = settings is not null && frame is not null && (settingsChanged || prepared is null)
            ? owner?.StudyConfiguration ?? Task.CompletedTask : Task.CompletedTask;
        if (prepared is not null && configuration.IsCompletedSuccessfully &&
            (!anchor.HasValue || _fingerprint?.IsCompletedSuccessfully == true))
        {
            if (instance.Cancellation is not null) Release(instance);
            Publish(instance, prepared.Result, AnchorError(anchor.HasValue ? _fingerprint!.Result : null) ?? prepared.Error);
            return;
        }

        Release(instance);
        var data = _dataset;
        if (overview is null || (data is null && !anchor.HasValue))
        { instance.Status = StudyStatus.WaitingForData; instance.Message = "Waiting for OHLCV bars."; return; }
        var cancellation = instance.Cancellation = new();
        var generation = instance.Generation;
        var fingerprint = _fingerprint!;
        instance.Status = StudyStatus.Calculating;
        instance.Message = "Calculating over available data…";
        var operation = CalculateAsync();
        Pending = Task.WhenAll(Pending, operation);
        async Task CalculateAsync()
        {
            object? result = null;
            string? error = null;
            try
            {
                if (frame is not null && settings is not null && prepared is null && owner is not null)
                {
                    // Pick up the worker's prepared series even when the cursor is paused.
                    // If the worker advanced, Refresh stages the entire group's new boundary
                    // and cancels this operation when its candles have been superseded.
                    await configuration.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.ContinueOnCapturedContext);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (chart!.Replay != owner)
                    {
                        UpdateInput(instance);
                        return;
                    }
                    owner.Refresh();
                    cancellation.Token.ThrowIfCancellationRequested();
                    frame = chart.DisplayedReplay;
                    prepared = frame?.Vwaps.GetValueOrDefault(settings);
                }
                result = await Task.Run(async () =>
                {
                    await configuration.ConfigureAwait(false);
                    var identity = await fingerprint.ConfigureAwait(false);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (AnchorError(identity) is { } invalid) throw new ArgumentException(invalid);
                    // An archived opening frame (Stop) can predate the selected settings.
                    if (prepared is null && frame is not null && settings is not null)
                        prepared = ReplayStudies.Calculate(new ReplayVwap(settings), data?.Bars ?? [], 0, cancellation.Token);
                    if (prepared is not null)
                    {
                        error = prepared.Error;
                        return prepared.Result;
                    }
                    if (data is null || (anchor.HasValue && !ReferenceEquals(data, overview) && !data.ContainsStart(anchor.Value)))
                        return null;
                    return definition.Calculate(data, saved.Descriptor.Settings, cancellation.Token);
                }).ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.ContinueOnCapturedContext);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { error = e is OverflowException ? "Numeric limit exceeded; no VWAP values published." : e.Message; }
            finally
            {
                if (ReferenceEquals(instance.Cancellation, cancellation)) instance.Cancellation = null;
                cancellation.Dispose();
            }
            if (_disposed || instance.Generation != generation || !ReferenceEquals(data, _dataset) || !_instances.Contains(instance)) return;
            Publish(instance, result, error);
            Changed?.Invoke();
        }
    }
    private void RecreateRenderer(StudyInstance instance)
    {
        instance.Renderer?.Dispose();
        instance.Renderer = null;
        if (instance.Result is not null && _dataset is not null)
            try { instance.Renderer = _catalog[instance.Saved.Descriptor.TypeId].CreateRenderer(_dataset, instance.Result, instance.Saved.Appearance); }
            catch (Exception e) { instance.Status = StudyStatus.Error; instance.Message = $"Presentation error: {e.Message}"; }
    }
    private static void Release(StudyInstance instance)
    {
        instance.Generation++;
        instance.Cancellation?.Cancel();
        // Worker owns its captured token source until completion; cancel does not invalidate tokens.
        instance.Cancellation = null;
        instance.Renderer?.Dispose();
        instance.Renderer = null;
        instance.Result = null;
    }
    public SavedChartSettings Capture() => new(1, JsonSerializer.SerializeToElement(_instances.Select(i => i.Saved).ToArray()));
    internal static bool HasAnchors(SavedChartSettings settings) =>
        settings is { Version: 1, Value.ValueKind: JsonValueKind.Array } &&
        settings.Value.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object &&
            item.TryGetProperty(nameof(SavedStudy.AnchorInput), out var anchor) && anchor.ValueKind == JsonValueKind.String);

    public void Restore(SavedChartSettings settings)
    {
        Verify();
        if (settings.Version != 1) throw new ArgumentException("Unsupported indicator state version.");
        var saved = settings.Value.Deserialize<SavedStudy[]>() ?? throw new ArgumentException("Missing study list.");
        if (saved.Length > 1000 || saved.Any(s => s is null || s.Descriptor is null || s.Appearance is null
                || s.Descriptor.Id == Guid.Empty || string.IsNullOrWhiteSpace(s.Descriptor.TypeId)
                || s.Descriptor.Settings.ValueKind == JsonValueKind.Undefined)
            || saved.Select(s => s.Descriptor.Id).Distinct().Count() != saved.Length)
            throw new ArgumentException("Invalid study descriptors; saved payload must be retained by the workspace.");
        foreach (var instance in _instances) Release(instance);
        _instances.Clear();
        foreach (var value in saved) { var instance = new StudyInstance(value); _instances.Add(instance); Start(instance); }
        ReplaySettingsChanged();
        Changed?.Invoke();
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _document.DatasetChanged -= DatasetChanged;
        foreach (var instance in _instances) { Release(instance); instance.Status = StudyStatus.Disposed; }
        _dataset = null;
        _fingerprintData = null;
        CancelFingerprint();
        _fingerprint = null;
        Changed?.Invoke();
        Changed = null;
    }
    private void Verify(StudyInstance? instance = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (instance is not null && !_instances.Contains(instance)) throw new ArgumentException("Study does not belong to this chart.");
    }
    private void CancelFingerprint()
    {
        var source = _fingerprintCancellation;
        var task = _fingerprint;
        _fingerprintCancellation = null;
        if (source is null) return;
        source.Cancel();
        if (task is null || task.IsCompleted) source.Dispose();
        else _ = task.ContinueWith(_ => source.Dispose(), TaskScheduler.Default);
    }
    internal static string Fingerprint(BarDataset data, CancellationToken token, InstrumentIdentity? identity = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Preserve the serialized identity used by existing anchors. Axis precision
        // can be enriched independently of the verified input and its bar values.
        identity ??= data.Instrument;
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new InstrumentIdentity(
            identity.Symbol, identity.Venue, identity.Kind, identity.ContractMonth)));
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(data.Source));
        foreach (var bar in data.Bars) { token.ThrowIfCancellationRequested(); hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(bar)); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
