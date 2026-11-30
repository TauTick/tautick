using Avalonia.Threading;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

internal enum RangePick { None, First, Last, AdjustStart, AdjustEnd }

public sealed partial class ChartDocument
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private ChartReplay? worker;
    internal RangePick Picking { get; private set; }
    internal RecordedInterval? Selection { get; private set; }
    internal ReplayFrame? Frame { get; private set; }

    internal void BeginPick(RangePick mode)
    {
        if (IsClosed || Session.Source?.Day is null) return;
        Overview();
        Picking = mode;
        Changed?.Invoke();
    }

    internal void Pick(Bar bar)
    {
        if (Picking == RangePick.None || Session.Source?.Day is not { } day) return;
        var first = bar.StartUtc;
        var last = first;
        if (Picking == RangePick.AdjustStart) last = Selection!.EndUtc - FiveMinuteBars.Width;
        else if (Picking is RangePick.Last or RangePick.AdjustEnd) first = Selection!.StartUtc;
        if (first > last) (first, last) = (last, first);
        Selection = day.SelectRange(first, last + FiveMinuteBars.Width);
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
            worker = new ChartReplay(Session.Source!, input.Path, range);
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
