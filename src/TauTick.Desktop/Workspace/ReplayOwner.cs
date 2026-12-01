using Avalonia.Threading;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

/// <summary>Workspace replay lifetime, independent of visual hosts and focused charts.</summary>
internal sealed class ReplayOwner : IDisposable
{
    private readonly HashSet<ChartDocument> members = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private ChartReplay? worker, pending;
    private IReadOnlyDictionary<ChartTimeframe, ReplayFrame>? stoppedFrames;
    private int generation;
    private ReplaySetup? recovery;
    private readonly Dictionary<ChartDocument, ChartReplay> departures = [];
    internal Guid? GroupId { get; set; }
    internal string Name { get; set; } = "Independent";
    internal RecordedInterval? Selection { get; private set; }
    internal WorkspaceSource Source { get; }
    internal string Path { get; }
    internal IReadOnlyCollection<ChartDocument> Members => members;
    internal bool Preparing => pending is not null;
    internal bool IsDisposed { get; private set; }
    internal event Action<ReplayOwner>? Disposed;
    internal ReplayOwner(ChartDocument chart)
    {
        Source = chart.Source!; Path = chart.Session.InputReference!.Path;
        timer.Tick += (_, _) => Refresh();
    }
    internal void Attach(ChartDocument chart)
    {
        if (chart.Replay == this) return;
        chart.Replay?.Detach(chart);
        members.Add(chart); chart.Replay = this;
        Refresh();
    }
    internal void Detach(ChartDocument chart)
    {
        if (departures.Remove(chart, out var departure)) departure.Dispose();
        members.Remove(chart); chart.Replay = null;
        if (members.Count == 0) Dispose();
    }
    internal string? Compatibility(ChartDocument chart)
    {
        if (IsDisposed) return "This replay group is no longer available.";
        if (chart.Source?.Day is not { } day) return "Replay groups require an MBO recording.";
        if (day.Revision != Source.Day!.Revision) return "The recording revision differs from this group.";
        if (chart.Source.Instrument.ContractMonth is null || Source.Instrument.ContractMonth is null)
            return "Resolve the contract month before joining a replay group.";
        if (chart.Source.Instrument != Source.Instrument || day.InstrumentId != Source.Day.InstrumentId ||
            chart.Source.Source.Provider != Source.Source.Provider || chart.Source.Source.Dataset != Source.Source.Dataset)
            return "The selected source instrument or contract differs from this group.";
        if (Preparing) return "The group is preparing; wait for its completed position before joining.";
        return null;
    }
    internal void SetSelection(RecordedInterval? range) { recovery = null; Overview(); Selection = range; Refresh(); }
    internal void Overview()
    {
        recovery = null;
        foreach (var departure in departures.Values) departure.Dispose();
        departures.Clear();
        generation++; pending?.Dispose(); pending = null; worker?.Dispose(); worker = null; stoppedFrames = null; timer.Stop();
        foreach (var member in members.ToArray())
        {
            member.FinishRangePick();
            member.ReceiveReplay(Selection, null);
        }
    }
    internal void Refresh()
    {
        var frames = worker?.SnapshotAll() ?? stoppedFrames;
        foreach (var member in members.ToArray())
        {
            var frame = frames?.GetValueOrDefault(member.Source!.Timeframe);
            if (Preparing) frame = (frame ?? member.Frame ?? new ReplayFrame(PlaybackState.Preparing,
                Selection!.StartUtc, null, DepthStatus.MissingInitialization, null, null, null)) with { State = PlaybackState.Preparing };
            member.ReceiveReplay(Selection, frame);
        }
    }
    internal void Pause() { worker?.Pause(); Refresh(); }
    internal void Play()
    {
        if (Preparing || Selection is null) return;
        if (worker?.Snapshot().State is PlaybackState.Paused or PlaybackState.Stopped && !worker.Completion.IsCompleted) { timer.Start(); worker.Resume(); }
        else _ = Prepare(true);
        Refresh();
    }
    internal void Step()
    {
        foreach (var member in members) member.FinishRangePick();
        if (Preparing || Selection is null) return;
        if (worker is null) _ = PrepareThenStep();
        else { timer.Start(); worker.Step(); Refresh(); }
    }
    private async Task PrepareThenStep() { if (await Prepare(false)) { worker?.Step(); Refresh(); } }
    internal void Stop()
    {
        if (Selection is null) return;
        var opening = worker?.PreparedAll;
        if (opening is null) { _ = Prepare(false, Selection.StartUtc, Selection.BeforeRecord, stopped: true); return; }
        Overview(); stoppedFrames = opening; Refresh();
    }
    internal void Seek(DateTimeOffset clock) { if (Selection is { } range && clock >= range.StartUtc && clock <= range.EndUtc) _ = Prepare(false, clock); }
    internal async Task<bool> Prepare(bool play, DateTimeOffset? clock = null, long? record = null, bool stopped = false)
    {
        if (IsDisposed || Selection is null) return false;
        foreach (var member in members) member.FinishRangePick();
        Pause();
        int version = ++generation;
        pending?.Dispose();
        var candidate = pending = new ChartReplay(Source, Path, Selection, autoPlay: false, seek: clock, exactRecord: record);
        Refresh();
        try
        {
            await candidate.Ready;
            if (IsDisposed || generation != version) { candidate.Dispose(); return false; }
            recovery = null;
            pending = null; worker?.Dispose(); worker = candidate; stoppedFrames = null;
            if (stopped) worker.MarkStopped();
            if (play) worker.Resume();
            timer.Start(); Refresh();

            return true;
        }
        catch (Exception)
        {
            candidate.Dispose();
            if (IsDisposed || generation != version) return false;
            pending = null;
            foreach (var member in members) member.ReceiveReplay(Selection,
                (member.Frame ?? candidate.Snapshot()) with { State = PlaybackState.Failed, Error = candidate.Snapshot().Error ?? "Replay preparation was canceled." });
            timer.Stop();
            return false;
        }
    }
    internal ReplaySetup Capture()
    {
        // One owner snapshot is shared by all members and carries both event ordering and quiet-period time.
        if (recovery is not null) return recovery;
        var frame = worker?.Snapshot() ?? stoppedFrames?.Values.First();
        return new(Selection, frame is not null, frame?.Cursor, frame?.Clock);
    }
    internal async Task Restore(ReplaySetup setup)
    {
        recovery = setup;
        Selection = setup.Selection;
        if (Selection is { } saved)
        {
            try
            {
                var expected = Source.Day!.SelectRange(saved.StartUtc, saved.EndUtc);
                if (saved != expected || setup.Clock is { } clock && (clock.Offset != TimeSpan.Zero || clock < saved.StartUtc || clock > saved.EndUtc))
                    throw new InvalidDataException();
            }
            catch (Exception)
            {
                foreach (var member in members) member.ReplayNotice("Invalid saved replay interval or position; saved setup retained for recovery.");
                return;
            }
        }
        if (setup.Replaying && Selection is not null)
        {
            if (await Prepare(false, setup.Clock, setup.Cursor?.Record ?? Selection.BeforeRecord)
                && worker!.Snapshot().Cursor != setup.Cursor)
            {
                recovery = setup;
                worker.Dispose(); worker = null; timer.Stop();
                foreach (var member in members) member.ReceiveReplay(Selection, member.Frame! with
                    { State = PlaybackState.Failed, Error = "Saved cursor metadata differs from the verified recording; setup retained." });
            }
        }
        else Refresh();
    }
    internal async Task Leave(ChartDocument chart)
    {
        if (!members.Contains(chart) || Preparing) { chart.ReplayNotice("Wait for replay preparation before leaving."); return; }
        var setup = Capture();
        var independent = new ReplayOwner(chart) { Selection = Selection };
        // Prepare without changing membership or pausing remaining members.
        if (setup.Replaying)
        {
            var candidate = new ChartReplay(chart.Source!, chart.Session.InputReference!.Path, Selection!,
                autoPlay: false, seek: setup.Clock, exactRecord: setup.Cursor?.Record ?? Selection!.BeforeRecord);
            if (departures.Remove(chart, out var prior)) prior.Dispose();
            departures.Add(chart, candidate);
            chart.ReplayNotice("Preparing independent paused replay…");
            int version = generation;
            bool IsCurrentDeparture() => !IsDisposed && !chart.IsClosed && chart.Replay == this
                && generation == version && departures.TryGetValue(chart, out var current) && ReferenceEquals(current, candidate);
            try
            {
                await candidate.Ready;
                if (!IsCurrentDeparture()) { candidate.Dispose(); independent.Dispose(); return; }
                // Transfer the prepared worker rather than reconstructing it again.
                departures.Remove(chart);
                independent.worker = candidate;
                independent.Attach(chart);
                independent.timer.Start(); independent.Refresh();
                chart.ReplayNotice(null);
            }
            catch (Exception)
            {
                bool current = IsCurrentDeparture();
                candidate.Dispose(); independent.Dispose();
                if (current) chart.ReplayNotice("Could not prepare independent replay; membership retained.");
            }
            finally
            {
                if (departures.TryGetValue(chart, out var current) && ReferenceEquals(current, candidate))
                    departures.Remove(chart);
            }
        }
        else independent.Attach(chart);
    }
    public void Dispose()
    {
        if (IsDisposed) return;
        foreach (var departure in departures.Values) departure.Dispose();
        departures.Clear();
        IsDisposed = true; generation++; timer.Stop(); pending?.Dispose(); worker?.Dispose(); pending = worker = null;
        Disposed?.Invoke(this); Disposed = null;
    }
}
internal sealed record ReplaySetup(RecordedInterval? Selection, bool Replaying, ReplayPosition? Cursor, DateTimeOffset? Clock);
internal sealed record ReplayGroupState(Guid Id, string Name, CsvInputReference Input, InstrumentIdentity Instrument, ReplaySetup Setup);
