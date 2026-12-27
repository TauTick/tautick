using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

public sealed partial class ChartDocument
{
    private readonly Func<RecordingTimeline, string, CancellationToken, Task<FootprintSeries>> prepareFootprints;
    private CancellationTokenSource? detailLifetime;
    private readonly Dictionary<ChartTimeframe, Task<FootprintSeries>> projections = [];
    internal bool CanLoadFootprints => Source?.Day is not null && CanChangeTimeframe && CurrentDetail is null;
    internal bool LoadingFootprints => CurrentDetail is { IsCompleted: false };
    private Task<FootprintSeries>? CurrentDetail => Source is { } source ? projections.GetValueOrDefault(source.Timeframe) : null;

    internal FootprintSeries? Footprints => DisplayedReplay is { } frame ? frame.Footprints
        : CurrentDetail is { IsCompletedSuccessfully: true } ready ? ready.Result : null;

    internal bool WaitingForReplayFootprints =>
        Frame is { ShowOverview: true, State: PlaybackState.Preparing } && CurrentDetail is null;

    internal string? FootprintError => DisplayedReplay is null && CurrentDetail?.Exception is { } failure
        ? failure.GetBaseException() is InvalidDataException invalid ? invalid.Message : "Could not read footprint detail."
        : null;

    internal bool CanChangeTimeframe => !IsClosed && Frame is (null or { ShowOverview: true, State: PlaybackState.Failed }) &&
        !Session.IsBusy && !IsRestoring &&
        Source is { Day: not null } or { IsMultiDay: true } && Replay?.TransportAvailable != false;

    internal void SetTimeframe(ChartTimeframe timeframe)
    {
        VerifyAccess();
        if (!CanChangeTimeframe || !Enum.IsDefined(timeframe) || timeframe == Source!.Timeframe) return;
        if (Picking != RangePick.None && Replay is { } owner)
            owner.SetSelection(previousSelection, this, afterSelection: ChangeTimeframe);
        else ChangeTimeframe();

        void ChangeTimeframe()
        {
            SetRangePick(RangePick.None);
            TimeframePreference = timeframe;
            // A fitted overview tracks the whole selection, including partial edge candles.
            if (_range != Extent) _requestedRange ??= _range;
            Source = Session.Source!.WithTimeframe(timeframe);
            _range = Source.ConstrainTimeRange(_requestedRange);
            _studies?.StageDataset();
            DatasetChanged?.Invoke();
            Changed?.Invoke();
        }
    }

    internal void RequestFootprints()
    {
        VerifyAccess();
        if (!CanLoadFootprints || Replay?.Preparing == true ||
            Source?.Day is not { } day || Session.InputReference is not { } input) return;
        var lifetime = detailLifetime ??= new CancellationTokenSource();
        var token = lifetime.Token;
        if (!projections.TryGetValue(ChartTimeframe.M1, out var minutes))
        {
            minutes = Task.Run(() => prepareFootprints(day, input.Path, token), token);
            projections.Add(ChartTimeframe.M1, minutes);
            _ = Observe(minutes);
        }
        var timeframe = Source.Timeframe;
        if (timeframe != ChartTimeframe.M1)
        {
            var task = Task.Run(async () =>
                (await minutes.ConfigureAwait(false)).Rollup(timeframe, token), token);
            projections.Add(timeframe, task);
            _ = Observe(task);
        }
        Changed?.Invoke();

        async Task Observe(Task<FootprintSeries> task)
        {
            try { await task; }
            catch (Exception) { /* CurrentDetail exposes the error for this recording. */ }
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(lifetime, detailLifetime) && ReferenceEquals(task, CurrentDetail) && DisplayedReplay is null)
                    Changed?.Invoke();
            });
        }
    }

    private static async Task<FootprintSeries> ReadFootprintsAsync(RecordingTimeline day, string path, CancellationToken token)
    {
        await using var snapshot = CsvInputSnapshot.CreateTemporaryFile();
        await CsvInputSnapshot.CopyVerifiedRecordingAsync(path, day.Revision, snapshot, token).ConfigureAwait(false);
        var reader = new DatabentoMboReader(snapshot, day.Symbol, cancellation: token, instrumentId: day.InstrumentId);
        return day.PrepareFootprints(reader, day.Revision, token);
    }

    private void RetireFootprints()
    {
        detailLifetime?.Cancel();
        detailLifetime?.Dispose();
        detailLifetime = null;
        projections.Clear();
    }
}
