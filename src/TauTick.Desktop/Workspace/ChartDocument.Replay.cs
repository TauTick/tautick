using Avalonia.Threading;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

internal enum RangePick { None, First, Last, AdjustStart, AdjustEnd }

public sealed partial class ChartDocument
{
    internal ReplayOwner? Replay { get; set; }
    internal WorkspaceController? Workspace { get; set; }
    internal Guid? UnresolvedGroup { get; set; }
    internal ReplaySetup? UnresolvedReplay { get; set; }
    private ReplayOwner Owner()
    {
        if (Replay is null) { var owner = new ReplayOwner(this); owner.Attach(this); }
        return Replay!;
    }
    internal void ReceiveReplay(RecordedInterval? selection, ReplayFrame? frame)
    {
        Selection = selection;
        Publish(frame);
        Changed?.Invoke();
    }
    internal void ReplayGroupsChanged() => Changed?.Invoke();
    internal void ReplayNotice(string? message) { Notice = message; Changed?.Invoke(); }
    internal void CreateReplayGroup() => Workspace?.CreateReplayGroup(this);
    internal void JoinReplayGroup(ReplayOwner group)
    {
        var reason = group.Compatibility(this);
        if (reason is not null) { ReplayNotice(reason); return; }
        FinishRangePick();
        group.Attach(this); UnresolvedGroup = null; UnresolvedReplay = null; ReplayNotice(null);
    }
    internal void LeaveReplayGroup() { if (Replay?.GroupId is not null) _ = Replay.Leave(this); }
    internal void FinishRangePick() { Picking = RangePick.None; previousSelection = null; }
    internal void StepReplay() { if (Source?.Day is not null && Selection is not null) Owner().Step(); }
    internal void SeekReplay(DateTimeOffset clock) { if (Source?.Day is not null && Selection is not null) Owner().Seek(clock); }
    private RecordedInterval? previousSelection;
    internal RangePick Picking { get; private set; }
    internal RecordedInterval? Selection { get; private set; }
    internal ReplayFrame? Frame { get; private set; }

    internal void BeginPick(RangePick mode)
    {
        if (IsClosed || Source?.Day is null) return;
        var previous = Picking == RangePick.None ? Selection : previousSelection;
        Overview();
        previousSelection = previous;
        Picking = mode;
        Changed?.Invoke();
    }

    internal void Pick(Bar bar)
    {
        if (Picking == RangePick.None || Source?.Day is not { } day) return;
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
        var previous = previousSelection;
        Owner().SetSelection(selected);
        Picking = nextPick;
        previousSelection = nextPick == RangePick.None ? null : previous;
        Changed?.Invoke();
    }

    internal void Play()
    {
        if (IsClosed || Selection is null || Session.InputReference is null) return;
        Picking = RangePick.None;
        Owner().Play();
    }
    internal void Pause() => Replay?.Pause();
    internal void Stop() => Replay?.Stop();
    internal void Overview()
    {
        Replay?.Overview();
        FinishRangePick();
        Publish(null);
        Changed?.Invoke();
    }

    private void Publish(ReplayFrame? frame)
    {
        if (Equals(Frame, frame)) return;
        var previous = Dataset;
        Frame = frame;
        if (!ReferenceEquals(previous, Dataset)) DatasetChanged?.Invoke();
        Changed?.Invoke();
    }

    private void RetireReplay() => Replay?.Detach(this);
}
