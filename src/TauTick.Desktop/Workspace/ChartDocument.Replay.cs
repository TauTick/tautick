using Avalonia.Threading;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

internal enum RangePick { None, First, Last, AdjustStart, AdjustEnd }

public sealed partial class ChartDocument
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private ChartReplay? worker;
    private RecordedInterval? previousSelection;
    internal RangePick Picking { get; private set; }
    internal RecordedInterval? Selection { get; private set; }
    internal ReplayFrame? Frame { get; private set; }

    internal void BeginPick(RangePick mode)
    {
        if (IsClosed || Source?.Day is null) return;
        if (Picking == RangePick.None) previousSelection = Selection;
        Overview();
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
        Selection = day.SelectRange(first, end);
        Picking = Picking == RangePick.First ? RangePick.Last : RangePick.None;
        Changed?.Invoke();
    }

    internal void Play()
    {
        if (IsClosed || Selection is not { } range || Session.InputReference is not { } input) return;
        Picking = RangePick.None;
        if (worker is not null && Frame?.State == PlaybackState.Paused)
            worker.Resume();
        else
        {
            RetireReplay();
            worker = new ChartReplay(Source!, input.Path, range);
            refresh.Tick += RefreshReplay;
            refresh.Start();
        }
        RefreshReplay(null, EventArgs.Empty);
    }

    internal void Pause()
    {
        worker?.Pause();
        RefreshReplay(null, EventArgs.Empty);
    }

    internal void Stop()
    {
        if (worker is null) return;
        var prepared = worker.Prepared;
        if (prepared is null) { Overview(); return; }
        RetireReplay();
        Publish(prepared);
    }

    internal void Overview()
    {
        RetireReplay();
        Picking = RangePick.None;
        if (Frame is null) Changed?.Invoke();
        else Publish(null);
    }

    private void RefreshReplay(object? sender, EventArgs e)
    {
        if (worker is null) return;
        var frame = worker.Snapshot();
        Publish(frame);
        if (frame.State is PlaybackState.Ended or PlaybackState.Failed) refresh.Stop();
    }

    private void Publish(ReplayFrame? frame)
    {
        if (Equals(Frame, frame)) return;
        var previous = Dataset;
        Frame = frame;
        if (!ReferenceEquals(previous, Dataset)) DatasetChanged?.Invoke();
        Changed?.Invoke();
    }

    private void RetireReplay()
    {
        refresh.Stop();
        refresh.Tick -= RefreshReplay;
        worker?.Dispose();
        worker = null;
    }
}
