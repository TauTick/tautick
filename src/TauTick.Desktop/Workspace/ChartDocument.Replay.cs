using Avalonia.Threading;
using TauTick.MarketData;
using TauTick.Studies;

namespace TauTick.Desktop.Workspace;

internal enum RangePick { None, First, Last, AdjustStart, AdjustEnd }

public sealed partial class ChartDocument
{
    internal ReplayOwner? Replay { get; set; }
    internal IEnumerable<VwapSettings> ReplayStudySettings => _studies?.ReplaySettings ?? [];
    internal WorkspaceController? Workspace { get; set; }
    internal Guid? UnresolvedGroup { get; set; }
    internal ReplaySetup? UnresolvedReplay { get; set; }
    internal UnreadableChartReplay? UnreadableReplay { get; private set; }
    private SavedReplayOrigin? savedReplayOrigin;
    private bool unverifiedGroup;
    internal bool HasUnidentifiedMembership => UnreadableReplay is { HasUnidentifiedMembership: true } || unverifiedGroup;
    private bool HasSavedReplay => UnresolvedGroup.HasValue || UnresolvedReplay is not null || UnreadableReplay is not null || unverifiedGroup;
    private ReplayFrame? PendingRestoreFrame() => UnresolvedReplay is { RequiresReplayBoundary: true } saved ? saved.PendingFrame() :
        UnresolvedGroup.HasValue || UnreadableReplay is not null || unverifiedGroup ? ReplayFrame.PreparingAt(DateTimeOffset.UnixEpoch) : null;
    private string? unavailableReplayNotice;
    internal bool AwaitingReplayRestore => Replay is null && unavailableReplayNotice is null && HasSavedReplay;
    internal bool CanClearSavedReplay => !IsClosed && !IsRestoring && Replay is null && unavailableReplayNotice is not null;
    private ReplayOwner Owner()
    {
        if (Replay is null) { var owner = new ReplayOwner(this); owner.Attach(this); }
        return Replay!;
    }
    private void ReceiveReplay(RecordedInterval? selection, ReplayFrame? frame)
    {
        if (ApplyReplay(selection, frame, out bool datasetChanged)) NotifyReplay(datasetChanged);
    }
    internal bool ApplyReplay(RecordedInterval? selection, ReplayFrame? frame, out bool datasetChanged)
    {
        datasetChanged = false;
        if (frame?.Dataset is { } shared && Source is { } member && shared.Source.SourceName != member.Source.SourceName)
        {
            var current = Frame?.Dataset;
            var dataset = current is not null && current.Source == member.Source && ReferenceEquals(current.Bars, shared.Bars)
                ? current : shared.WithSourceName(member.Source.SourceName);
            frame = frame with { Dataset = dataset };
        }
        if (selection == Selection && Equals(Frame, frame)) return false;
        var previous = Dataset;
        Selection = selection;
        Frame = frame;
        datasetChanged = !ReferenceEquals(previous, Dataset);
        return true;
    }
    internal void StageReplayStudies() => _studies?.StageDataset();
    internal void NotifyReplay(bool datasetChanged)
    {
        if (datasetChanged)
        {
            StageReplayStudies();
            DatasetChanged?.Invoke();
        }
        Changed?.Invoke();
    }
    internal void ReplayGroupsChanged() => Changed?.Invoke();
    internal event Action? TransportAvailabilityChanged;
    internal void NotifyTransportAvailability() => TransportAvailabilityChanged?.Invoke();
    internal void ReplayNotice(string? message) { Notice = message; Changed?.Invoke(); }
    internal void RestoreUnavailable(string message, bool incompatibleMembership = false)
    {
        unverifiedGroup |= incompatibleMembership;
        Notice = unavailableReplayNotice = message;
        bool datasetChanged = false;
        if (PendingRestoreFrame() is { } pending)
            ApplyReplay(null, pending with { State = PlaybackState.Failed, Error = message }, out datasetChanged);
        NotifyReplay(datasetChanged);
    }
    internal void ClearReplayReference()
    {
        UnresolvedGroup = null;
        UnresolvedReplay = null;
        UnreadableReplay = null;
        savedReplayOrigin = null;
        unverifiedGroup = false;
        if (Notice == unavailableReplayNotice) Notice = null;
        unavailableReplayNotice = null;
    }
    internal void ClearSavedReplay()
    {
        if (!CanClearSavedReplay) return;
        ClearReplayReference();
        SetRangePick(RangePick.None);
        ApplyReplay(null, null, out bool datasetChanged);
        NotifyReplay(datasetChanged);
    }
    internal void CreateReplayGroup() => Workspace?.CreateReplayGroup(this);
    internal void JoinReplayGroup(ReplayOwner group)
    {
        if (!CanChangeMembership || Replay == group) return;
        var reason = group.Compatibility(this);
        if (reason is not null) { ReplayNotice(reason); return; }
        SetRangePick(RangePick.None);
        group.Attach(this);
        ReplayNotice(null);
    }
    internal void LeaveReplayGroup() { if (CanChangeMembership && Replay is { GroupId: not null, Busy: false } group) _ = group.Leave(this); }
    internal void FinishRangePick()
    {
        if (SetRangePick(RangePick.None)) Changed?.Invoke();
    }
    internal bool SetRangePick(RangePick mode, RecordedInterval? previous = null)
    {
        bool changed = Picking != mode;
        Picking = mode;
        previousSelection = previous;
        return changed;
    }
    internal void StepReplay() { if (Source?.Day is not null && Selection is not null) Owner().Step(); }
    internal void SeekReplay(DateTimeOffset clock) { if (Source?.Day is not null && Selection is not null) Owner().Seek(clock); }
    private RecordedInterval? previousSelection;
    internal RangePick Picking { get; private set; }
    internal RecordedInterval? Selection { get; private set; }
    internal ReplayFrame? Frame { get; private set; }
    internal ReplayFrame? DisplayedReplay => Frame is { ShowOverview: false } frame ? frame : null;
    private CancellationTokenSource? pendingRange;
    private string? rangeError;
    internal bool CanPick => pendingRange is null && !IsClosed && !IsRestoring && !AwaitingReplayRestore && Source?.Day is not null &&
        Replay is not ({ Stepping: true } or { TransportAvailable: false });

    internal async Task BeginPick(RangePick mode)
    {
        if (!CanPick || (mode is RangePick.AdjustStart or RangePick.AdjustEnd && Selection is null)) return;
        rangeError = null;
        if (Source?.Day is { HasBoundaries: false } day)
        {
            var source = Source;
            var ownerBefore = Replay;
            var version = ownerBefore?.StartRangeRequest();
            bool CurrentRequest() => !IsClosed && ReferenceEquals(Source, source) && ownerBefore == Replay &&
                version == Replay?.RangeRequestVersion;
            using var pending = pendingRange = new CancellationTokenSource();
            Changed?.Invoke();
            try { await Task.Run(() => day.PrepareBoundaries(pending.Token), pending.Token); }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (CurrentRequest())
                    rangeError = ex is InvalidDataException ? ex.Message : "Could not read replay boundaries. Check the recording and try again.";
                return;
            }
            finally
            {
                if (pendingRange == pending) { pendingRange = null; Changed?.Invoke(); }
            }
            if (!CurrentRequest() || !CanPick) return;
        }
        var previous = Picking == RangePick.None ? Selection : previousSelection;
        if (Replay is { } owner) owner.SetSelection(Selection, this, mode, previous);
        else
        {
            Overview();
            if (SetRangePick(mode, previous)) Changed?.Invoke();
        }
    }

    internal void Pick(Bar bar)
    {
        if (!CanPick || Picking == RangePick.None || Source?.Day is not { } day) return;
        var first = bar.StartUtc;
        var end = bar.EndUtc;
        if (Picking == RangePick.AdjustStart && first < Selection!.EndUtc) end = Selection.EndUtc;
        else if (Picking == RangePick.AdjustStart)
        {
            var anchor = Selection!.EndUtc;
            first = anchor.UtcTicks % bar.Interval.Ticks == 0 ? anchor - bar.Interval : anchor;
        }
        else if (Picking is RangePick.Last or RangePick.AdjustEnd)
        {
            if (end > Selection!.StartUtc) first = Selection.StartUtc;
            else if (Picking == RangePick.Last) end = Selection.EndUtc;
            else end = Selection.StartUtc.UtcTicks % bar.Interval.Ticks == 0
                ? Selection.StartUtc + bar.Interval : Selection.StartUtc;
        }
        var selected = day.SelectRange(first, end);
        var nextPick = Picking == RangePick.First ? RangePick.Last : RangePick.None;
        Owner().SetSelection(selected, this, nextPick, nextPick == RangePick.None ? null : previousSelection);
    }

    internal void Play()
    {
        if (IsClosed || Session.InputReference is null || Replay is not { CanPlay: true } owner) return;
        owner.Play();
    }
    internal void Pause() => Replay?.Pause();
    internal void Stop() => Replay?.Stop();
    internal void Overview()
    {
        if (AwaitingReplayRestore) return;
        if (Replay is { } owner) owner.Overview();
        else
        {
            FinishRangePick();
            if (Frame is null) return;
            ClearReplayReference();
            ReceiveReplay(null, null);
        }
    }

    private void RetireReplay() => Replay?.Detach(this);
}
