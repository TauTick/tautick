using Avalonia.Threading;
using System.Collections.Immutable;
using System.Text.Json.Serialization;
using TauTick.MarketData;
using TauTick.Studies;

namespace TauTick.Desktop.Workspace;

/// <summary>Workspace replay lifetime, independent of visual hosts and focused charts.</summary>
internal sealed partial class ReplayOwner : IDisposable
{
    private readonly HashSet<ChartDocument> members = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly TimeProvider time;
    private ChartReplay? worker, pending;
    private Action? followUp;
    private bool delivering, followUpPosted;
    private IReadOnlyDictionary<ChartTimeframe, ReplayFrame>? stoppedFrames;
    private int generation;
    // Starting a range read supersedes other picks, but keeps any running replay alive.
    internal int RangeRequestVersion { get; private set; }
    internal int StartRangeRequest() => ++RangeRequestVersion;
    private ReplaySetup? recovery;
    private RecordedInterval? unverifiedRange;
    private Dictionary<ChartDocument, ReplaySetup?>? memberRecovery;
    private string? preparationError;
    internal string? RestoreError => recovery is null ? null : preparationError;
    private readonly Dictionary<ChartDocument, ChartReplay> departures = [];
    internal const string DepartureNotice = "Preparing independent paused replay…";
    internal bool IsPreparingDeparture(ChartDocument chart) => departures.ContainsKey(chart);
    internal Guid? GroupId { get; set; }
    internal bool SameRecordingOnly { get; set; }
    internal string Name { get; set; } = "Independent";
    internal RecordedInterval? Selection { get; private set; }
    internal WorkspaceSource Source { get; }
    private CsvInputReference Input { get; }
    internal IReadOnlyCollection<ChartDocument> Members => members;
    internal bool Preparing => pending is not null;
    internal bool Stepping { get; private set; }
    // The setup is already visible to members while the workspace collects their verified paths.
    private bool AwaitingRestore => recovery is not null && pending is null && preparationError is null;
    internal bool TransportAvailable => !IsDisposed && !AwaitingRestore && followUp is null;
    internal bool Busy => AwaitingRestore || Preparing || Stepping || followUp is not null;
    private PlaybackState? PresentedState => members.FirstOrDefault()?.Frame?.State;
    private IReadOnlyDictionary<ChartTimeframe, ReplayFrame>? Opening => worker?.PreparedAll ?? stoppedFrames;
    internal bool CanSeek => TransportAvailable && Selection is not null;
    internal bool CanPlay => CanSeek && !Preparing && PresentedState != PlaybackState.Playing;
    internal bool CanPause => TransportAvailable && PresentedState == PlaybackState.Playing;
    internal bool CanStop => CanSeek && PresentedState != PlaybackState.Stopped && Opening is not null;
    internal bool CanStep => CanSeek && !Busy && (worker?.CanStep ?? Selection!.BeforeRecord < Selection.ThroughRecord);
    private bool HasRangePick => members.Any(m => m.Picking != RangePick.None);
    internal bool CanOverview => TransportAvailable && (PresentedState is not null || RestoreError is not null || HasRangePick);
    internal bool IsDisposed { get; private set; }
    internal event Action<ReplayOwner>? Disposing;
    internal ReplayOwner(ChartDocument chart, ReplaySetup? saved = null, TimeProvider? time = null)
    {
        Source = chart.Source!;
        Input = chart.Session.InputReference!;
        recovery = saved;
        this.time = time ?? TimeProvider.System;
        timer.Tick += (_, _) => Refresh();
    }
    internal void Attach(ChartDocument chart)
    {
        if (chart.Replay == this) return;
        var previous = chart.Replay;
        previous?.RemoveMember(chart);
        members.Add(chart);
        chart.Replay = this;
        ConfigureStudies();
        ConfigurePrices();
        if (AwaitingRestore && GroupId.HasValue)
            (memberRecovery ??= [])[chart] = chart.UnresolvedReplay;
        chart.ClearReplayReference();
        try
        {
            Refresh();
            if (chart.Replay == this) chart.ReplayGroupsChanged();
        }
        finally
        {
            // Removing the old group from the catalog notifies charts synchronously.
            if (previous?.members.Count == 0) previous.Dispose();
            else previous?.NotifyRemainingTransport();
        }
    }
    internal void Detach(ChartDocument chart)
    {
        RemoveMember(chart);
        chart.Replay = null;
        if (members.Count == 0) Dispose();
        else NotifyRemainingTransport();
    }
    private void RemoveMember(ChartDocument chart)
    {
        memberRecovery?.Remove(chart);
        if (departures.Remove(chart, out var departure)) departure.Dispose();
        members.Remove(chart);
        ConfigureStudies();
        ConfigurePrices();
    }

    private static ImmutableDictionary<ChartTimeframe, ImmutableHashSet<VwapSettings>> StudySettings(IEnumerable<ChartDocument> charts) =>
        charts.Where(c => c.Source is not null).GroupBy(c => c.Source!.Timeframe)
            .ToImmutableDictionary(g => g.Key, g => g.SelectMany(c => c.ReplayStudySettings).ToImmutableHashSet());

    internal Task StudyConfiguration => worker?.StudyConfiguration ?? Task.CompletedTask;
    internal ReplayWork? Work => worker?.Work;
    internal Task PriceConfiguration => worker?.PriceConfiguration ?? Task.CompletedTask;

    private static ImmutableHashSet<long> Prices(IEnumerable<ChartDocument> charts) =>
        charts.Select(c => c.PinnedPriceNanos).OfType<long>().ToImmutableHashSet();

    internal void ConfigurePrices()
    {
        var prices = Prices(members);
        worker?.ConfigurePrices(prices);
        pending?.ConfigurePrices(prices);
        foreach (var (member, departure) in departures) departure.ConfigurePrices(Prices([member]));
        if (stoppedFrames is not null && pending is null && worker is null) ConfigureStoppedPrices(prices);
    }

    internal void ConfigureStudies()
    {
        if (worker is not null || pending is not null)
        {
            var settings = StudySettings(members);
            worker?.ConfigureStudies(settings);
            pending?.ConfigureStudies(settings);
        }
        foreach (var (member, departure) in departures) departure.ConfigureStudies(StudySettings([member]));
    }
    private void NotifyRemainingTransport()
    {
        foreach (var member in members.ToArray()) member.NotifyTransportAvailability();
    }
    internal string? Compatibility(ChartDocument chart, bool creatingRecordingGroup = false)
    {
        var mismatch = InputMismatch(chart, SameRecordingOnly || creatingRecordingGroup);
        if (mismatch is not null) return mismatch;
        if (GroupId.HasValue && members.Count == 0) return "This replay group is no longer available.";
        if (Busy || chart.Replay?.Busy == true) return "Wait for the replay command to finish before changing membership.";
        if (preparationError is not null || worker?.Snapshot().State == PlaybackState.Failed)
            return "The destination replay failed. Recover its position or return it to Overview before joining.";
        return null;
    }
    internal string? InputMismatch(ChartDocument chart, bool sameRecordingOnly)
    {
        if (IsDisposed) return "This replay group is no longer available.";
        if (chart.Source?.Day is not { } day) return "Replay groups require an MBO recording.";
        if (day.Revision != Source.Day!.Revision || chart.Session.InputReference is not { } input || !Input.MatchesReplay(input))
            return "The recording revision differs from this group.";
        if ((chart.Source.ReplayContractMismatch(sameRecordingOnly) ?? Source.ReplayContractMismatch(sameRecordingOnly)) is { } reason)
            return reason;
        if (chart.Source.Instrument != Source.Instrument || day.InstrumentId != Source.Day.InstrumentId ||
            chart.Source.Source.Provider != Source.Source.Provider || chart.Source.Source.Dataset != Source.Source.Dataset)
            return "The selected source instrument or contract differs from this group.";
        return null;
    }
    internal void SetSelection(RecordedInterval? range, ChartDocument? initiator = null,
        RangePick pick = RangePick.None, RecordedInterval? previous = null, Action? afterSelection = null)
    {
        Submit(() =>
        {
            if (initiator is not null && initiator.Replay != this) return;
            bool readinessChanged = RestoreError is not null || HasRangePick || pick != RangePick.None;
            ResetReplay();
            Selection = range;
            Refresh(updatePick: member => member == initiator
                ? member.SetRangePick(pick, previous) : member.SetRangePick(RangePick.None), readinessChanged: readinessChanged);
            if (initiator?.Replay == this) afterSelection?.Invoke();
        });
    }
    internal void Overview() => SetSelection(Selection);
    private void ResetReplay()
    {
        RetireWorkers();
        FinishRecovery();
        preparationError = null;
        stoppedFrames = null;
    }
    private void FinishRecovery()
    {
        recovery = null;
        memberRecovery = null;
    }
    internal void Refresh(bool deliveringStep = false, Func<ChartDocument, bool>? updatePick = null, bool readinessChanged = false)
    {
        var frames = worker?.SnapshotAll() ?? stoppedFrames;
        timer.IsEnabled = !Preparing && !Stepping && preparationError is null && frames?.Values.First().State == PlaybackState.Playing;
        // Install the whole group boundary before a chart or study can observe it.
        var changes = new List<(ChartDocument Member, bool DatasetChanged)>(members.Count);
        foreach (var member in members)
        {
            var frame = Stepping && !deliveringStep && !Preparing && preparationError is null && member.Frame is { } previous
                ? previous with { State = PlaybackState.Stepping, Error = null }
                : frames?.GetValueOrDefault(member.Source!.Timeframe);
            if (frame is null && recovery is { } saved) frame = saved.PendingFrame();
            if (Preparing || preparationError is not null && (Selection is not null || frame is not null))
            {
                // A new replay can keep the Overview visible while the worker verifies its first frame.
                // Restores already carry a pending frame and must wait for their saved boundary.
                frame ??= ReplayFrame.PreparingAt(Selection!.StartUtc) with { ShowOverview = true };
                frame = frame with { State = Preparing ? PlaybackState.Preparing : PlaybackState.Failed, Error = preparationError,
                    Prices = ImmutableDictionary<long, ReplayPriceHistory>.Empty, PriceError = null };
            }
            bool pickChanged = updatePick?.Invoke(member) == true;
            if (member.ApplyReplay(Selection, frame, out bool datasetChanged) || pickChanged || readinessChanged)
                changes.Add((member, datasetChanged));
        }
        if (changes.Count > 0) Deliver(() =>
        {
            foreach (var (member, datasetChanged) in changes)
                if (datasetChanged && member.Replay == this) member.StageReplayStudies();
            foreach (var (member, datasetChanged) in changes)
                if (member.Replay == this) member.NotifyReplay(datasetChanged);
        });
    }
    private void UseWorker(ChartReplay candidate)
    {
        worker?.Dispose();
        worker = candidate;
        worker.FrameAvailable += FrameAvailable;
    }
    private void FrameAvailable(ChartReplay sender) => Dispatcher.UIThread.Post(() =>
    {
        if (worker == sender && !Preparing && preparationError is null) Refresh();
    });
    private void NotifyTransportChanged()
    {
        foreach (var member in members.ToArray()) member.ReplayGroupsChanged();
    }
    // Chart and study subscribers can issue another transport command synchronously.
    // One command may wait until all members have observed the current boundary.
    private void Submit(Action command)
    {
        if (!TransportAvailable) return;
        RangeRequestVersion++;
        if (Stepping || delivering)
        {
            followUp = command;
            NotifyRemainingTransport();
        }
        else Deliver(command);
    }
    private void Deliver(Action action)
    {
        if (delivering) { action(); return; }
        delivering = true;
        try { action(); }
        finally
        {
            delivering = false;
            if (!Stepping && followUp is not null && !followUpPosted)
            {
                followUpPosted = true;
                Dispatcher.UIThread.Post(RunFollowUp);
            }
        }
    }
    private void RunFollowUp()
    {
        followUpPosted = false;
        if (delivering || Stepping || IsDisposed || followUp is not { } next) return;
        followUp = null;
        Deliver(() => { next(); NotifyTransportChanged(); });
    }
    internal void Pause()
    {
        if (CanPause && worker?.Pause() == true) Submit(() => Refresh());
    }
    internal void Play()
    {
        if (CanPlay) Submit(() =>
        {
            preparationError = null;
            if (worker?.Snapshot().State == PlaybackState.Paused && !worker.Completion.IsCompleted) worker.Resume();
            else _ = Prepare(true);
            Refresh();
        });
    }
    internal void Step()
    {
        // Freeze continuous playback at acceptance, even when a subscriber delays delivery.
        if (CanStep && worker?.TryPauseForStep() != false) Submit(() => _ = StepOnce());
    }
    private async Task StepOnce()
    {
        Stepping = true;
        try
        {
            preparationError = null;
            if (worker is null && !await PrepareCore(false)) return;
            if (worker?.RequestStep() is { } completion)
            {
                Refresh(updatePick: member => member.SetRangePick(RangePick.None));
                await completion.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.ContinueOnCapturedContext);
            }
            if (!IsDisposed) Refresh(deliveringStep: true);
        }
        finally
        {
            Stepping = false;
            if (!IsDisposed) Deliver(NotifyTransportChanged);
        }
    }
    internal void Stop()
    {
        if (CanStop && Opening is { } opening) Submit(() =>
        {
            ResetReplay();
            stoppedFrames = opening;
            Refresh(updatePick: member => member.SetRangePick(RangePick.None));
            ConfigurePrices();
        });
    }
    internal void Seek(DateTimeOffset clock)
    {
        if (CanSeek && Selection is { } range && clock >= range.StartUtc && clock <= range.EndUtc)
            Submit(() => _ = Prepare(false, clock));
    }
    internal void SeekPriceRow(ChartDocument member, long price, Guid generationId, PriceHistoryRow row)
    {
        bool Current() => CanSeek && !Preparing && member.Replay == this && member.PinnedPriceNanos == price &&
            member.Frame?.Generation == generationId && member.PriceHistory is not null &&
            row.Cursor.Record <= member.Frame.Cursor?.Record;
        if (Current()) Submit(() =>
        {
            if (Current()) _ = Prepare(false, row.PlaybackClock, row.Cursor.Record);
        });
    }
    internal Task<bool> Prepare(bool play, DateTimeOffset? clock = null, long? record = null,
        ReplaySetup? restoring = null) => Stepping ? Task.FromResult(false) : PrepareCore(play, clock, record, restoring);
    private async Task<bool> PrepareCore(bool play, DateTimeOffset? clock = null, long? record = null,
        ReplaySetup? restoring = null)
    {
        if (IsDisposed || Selection is null) return false;
        RangeRequestVersion++;
        worker?.Pause();
        CancelStoppedPrices();
        int version = ++generation;
        CancelDepartures();
        pending?.Dispose();
        preparationError = null;
        var paths = members.Select(member => member.Session.InputReference!.Path).Distinct().ToArray();
        // Canceling a replacement pick can bring back the saved Overview range.
        bool verifyRange = Selection == unverifiedRange;
        var source = verifyRange ? members.First().Source! : Source;
        var candidate = pending = new ChartReplay(source, paths, Selection, time, autoPlay: false, seek: clock, exactRecord: record,
            studies: StudySettings(members), prices: Prices(members), verifyRange: verifyRange);
        Refresh(updatePick: member => member.SetRangePick(RangePick.None));
        try
        {
            await candidate.Ready;
            if (IsDisposed || generation != version) { candidate.Dispose(); return false; }
            if (restoring is not null && candidate.Snapshot().Cursor != restoring.Cursor)
                throw new InvalidDataException("Saved cursor metadata differs from the verified recording; setup retained.");
            FinishRecovery();
            unverifiedRange = null;
            pending = null;
            stoppedFrames = null;
            UseWorker(candidate);
            if (play) candidate.Resume();
            Refresh();
            return true;
        }
        catch (Exception ex)
        {
            candidate.Dispose();
            if (IsDisposed || generation != version) return false;
            pending = null;
            preparationError = ex is InvalidDataException ? ex.Message : candidate.Snapshot().Error ?? "Replay preparation was canceled.";
            Refresh();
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
    internal ReplayGroupState CaptureGroup() => new(GroupId!.Value, Name,
        members.FirstOrDefault()?.Session.InputReference ?? Input, Source.Instrument, Capture()) { SameRecordingOnly = SameRecordingOnly };
    internal ReplaySetup? CaptureMember(ChartDocument member, ReplaySetup shared) =>
        memberRecovery is not null && memberRecovery.TryGetValue(member, out var saved) ? saved : shared;
    internal async Task Restore()
    {
        if (IsDisposed || !AwaitingRestore || recovery is not { } setup) return;
        try
        {
            // A conflicting copy must not be discarded until the group interval
            // is verified. Its member may already have loaded the same clock.
            var day = members.Select(m => m.Source!.Day!).FirstOrDefault(d => d.HasBoundaries) ?? Source.Day!;
            bool conflicting = memberRecovery?.Values.Any(copy => copy is not null && !copy.SameSavedSetup(setup)) == true;
            if ((setup.Replaying || conflicting) && setup.Selection is not null && !day.HasBoundaries)
            {
                using var stop = new CancellationTokenSource();
                void Cancel(ReplayOwner _) => stop.Cancel();
                Disposing += Cancel;
                try { await Task.Run(() => day.PrepareBoundaries(stop.Token), stop.Token); }
                finally { Disposing -= Cancel; }
                if (IsDisposed) return;
            }
            // An Overview needs the UTC highlight only. Never use saved record numbers
            // for transport until the worker has checked them against the event clock.
            if (!setup.RequiresReplayBoundary && setup.Selection is not null && !day.HasBoundaries)
                Selection = unverifiedRange = setup.OverviewRange(day);
            else Selection = setup.VerifySelection(day);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            preparationError = ex is InvalidDataException ? ex.Message : "Could not read saved replay boundaries. Check the recording.";
            Refresh(readinessChanged: true);
            return;
        }
        if (setup.Replaying)
            await Prepare(false, setup.Clock, setup.Cursor?.Record ?? Selection!.BeforeRecord, restoring: setup);
        else { FinishRecovery(); Refresh(readinessChanged: true); }
    }
    internal async Task Leave(ChartDocument chart)
    {
        if (!members.Contains(chart) || Busy) { chart.ReplayNotice("Wait for the replay command to finish before leaving."); return; }
        var setup = CaptureMember(chart, Capture());
        var independent = new ReplayOwner(chart, time: time);
        if (recovery is not null && setup?.SameSavedSetup(recovery) == true)
        {
            // Only the group's verified interval can enable transport. Keep the failed setup for recovery.
            independent.Selection = Selection;
            independent.recovery = recovery;
            independent.preparationError = preparationError;
            independent.Attach(chart);
            return;
        }
        // A differing recovery copy was verified on the departing member's
        // timeline. The group's own timeline may have failed to load.
        try
        {
            independent.Selection = recovery is null ? Selection : setup?.VerifySelection(chart.Source!.Day!);
            independent.unverifiedRange = unverifiedRange;
        }
        catch (InvalidDataException ex) { independent.Dispose(); chart.ReplayNotice(ex.Message); return; }
        // Prepare without changing membership or pausing remaining members.
        if (setup is { Replaying: true } && independent.Selection is { } range)
        {
            var candidate = new ChartReplay(chart.Source!, [chart.Session.InputReference!.Path], range, time,
                autoPlay: false, seek: setup.Clock, exactRecord: setup.Cursor?.Record ?? range.BeforeRecord,
                studies: StudySettings([chart]), prices: Prices([chart]));
            if (departures.Remove(chart, out var prior)) prior.Dispose();
            departures.Add(chart, candidate);
            int version = generation;
            chart.ReplayNotice(null);
            bool IsCurrentDeparture() => !IsDisposed && !chart.IsClosed && chart.Replay == this
                && generation == version && departures.TryGetValue(chart, out var current) && ReferenceEquals(current, candidate);
            try
            {
                // Publish on the next owner turn even when a short input is already ready.
                await candidate.Ready.ConfigureAwait(ConfigureAwaitOptions.ForceYielding |
                    ConfigureAwaitOptions.ContinueOnCapturedContext);
                if (!IsCurrentDeparture()) { candidate.Dispose(); independent.Dispose(); return; }
                if (candidate.Snapshot().Cursor != setup.Cursor)
                    throw new InvalidDataException("The saved member cursor differs from the verified recording.");
                // Transfer the prepared worker rather than reconstructing it again.
                departures.Remove(chart);
                independent.UseWorker(candidate);
                independent.Attach(chart);
            }
            catch (Exception)
            {
                bool current = IsCurrentDeparture();
                candidate.Dispose(); independent.Dispose();
                if (current && chart.Notice == DepartureNotice)
                    chart.ReplayNotice("Could not prepare independent replay; membership retained.");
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
        IsDisposed = true;
        followUp = null;
        Disposing?.Invoke(this);
        Disposing = null;
        RetireWorkers();
    }
    private void CancelDepartures()
    {
        foreach (var departure in departures.Values) departure.Dispose();
        departures.Clear();
    }
    private void RetireWorkers()
    {
        CancelStoppedPrices();
        CancelDepartures();
        generation++;
        timer.Stop();
        pending?.Dispose();
        worker?.Dispose();
        pending = worker = null;
    }
}
internal sealed record ReplaySetup(RecordedInterval? Selection, [property: JsonRequired] bool Replaying,
    [property: JsonRequired] ReplayPosition? Cursor, DateTimeOffset? Clock)
{
    internal bool RequiresReplayBoundary => Replaying || Cursor.HasValue || Clock.HasValue;
    // DateTimeOffset equality compares instants. A saved replay also requires the original UTC offsets.
    internal bool SameSavedSetup(ReplaySetup other) => this == other && Clock?.Offset == other.Clock?.Offset &&
        Selection?.StartUtc.Offset == other.Selection?.StartUtc.Offset && Selection?.EndUtc.Offset == other.Selection?.EndUtc.Offset;
    internal bool SameBoundary(ReplaySetup other) => Replaying == other.Replaying &&
        Selection?.StartUtc == other.Selection?.StartUtc && Selection?.EndUtc == other.Selection?.EndUtc &&
        Cursor == other.Cursor && Clock == other.Clock;
    internal ReplayFrame PendingFrame() => ReplayFrame.PreparingAt(Selection?.StartUtc ?? Clock ?? DateTimeOffset.UnixEpoch);
    internal RecordedInterval OverviewRange(RecordingTimeline day)
    {
        if (RequiresReplayBoundary || Selection is not { } saved ||
            !string.Equals(saved.Revision, day.Revision, StringComparison.OrdinalIgnoreCase) ||
            saved.InstrumentId != day.InstrumentId || !day.IsAlignedRange(saved.StartUtc, saved.EndUtc) ||
            saved.BeforeRecord < 0 || saved.ThroughRecord < saved.BeforeRecord)
            throw new InvalidDataException("Invalid saved replay interval or position; saved setup retained for recovery.");
        return saved with { Revision = day.Revision };
    }

    internal RecordedInterval? VerifySelection(RecordingTimeline day)
    {
        if (!Replaying && RequiresReplayBoundary)
            throw new InvalidDataException("Saved Overview contains a replay position. Return to Overview to discard the saved position.");
        if (Replaying && (Selection is null || Clock is null))
            throw new InvalidDataException("Saved replay is missing its interval or clock; setup retained for recovery.");
        if (Selection is not { } saved) return null;
        const string invalid = "Invalid saved replay interval or position; saved setup retained for recovery.";
        if (!day.HasBoundaries) throw new InvalidDataException("Saved replay boundaries are unavailable; setup retained for recovery.");
        RecordedInterval expected;
        try { expected = day.SelectRange(saved.StartUtc, saved.EndUtc); }
        catch (ArgumentOutOfRangeException ex) { throw new InvalidDataException(invalid, ex); }
        if (!string.Equals(saved.Revision, expected.Revision, StringComparison.OrdinalIgnoreCase) ||
            saved with { Revision = expected.Revision } != expected ||
            Clock is { } clock && (clock.Offset != TimeSpan.Zero || clock < saved.StartUtc || clock > saved.EndUtc) ||
            Replaying && ((Cursor?.Record ?? 0) < saved.BeforeRecord || (Cursor?.Record ?? 0) > saved.ThroughRecord ||
                Cursor is { Record: <= 0 }))
            throw new InvalidDataException(invalid);
        return expected;
    }
}
internal sealed record ReplayGroupState(Guid Id, string Name, CsvInputReference Input, InstrumentIdentity Instrument, ReplaySetup Setup)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SameRecordingOnly { get; init; }
}
