namespace TauTick.Desktop.Workspace;

internal sealed partial class WorkspaceController
{
    private readonly List<ReplayOwner> replayGroups = [];
    private readonly List<ReplayGroupState> unresolvedGroups = [];
    internal IReadOnlyList<ReplayOwner> ReplayGroups => replayGroups.Where(g => !g.IsDisposed).ToArray();
    internal void CreateReplayGroup(ChartDocument chart)
    {
        if (chart.Source?.Day is null || chart.Session.InputReference is null) { chart.ReplayNotice("Replay groups require an MBO recording."); return; }
        if (chart.Replay?.GroupId is not null) return;
        if (chart.Replay?.Preparing == true) { chart.ReplayNotice("Wait for replay preparation before creating a group."); return; }
        var owner = chart.Replay ?? new ReplayOwner(chart);
        var reason = owner.Compatibility(chart);
        if (reason is not null) { chart.ReplayNotice(reason); return; }
        owner.Pause();
        var names = ReplayGroups.Select(g => g.Name).Concat(unresolvedGroups.Select(g => g.Name)).ToHashSet(StringComparer.Ordinal);
        int number = 1;
        while (names.Contains($"Replay {number}")) number++;
        owner.GroupId = Guid.NewGuid(); owner.Name = $"Replay {number}";
        chart.UnresolvedGroup = null; chart.UnresolvedReplay = null;
        if (chart.Replay is null) owner.Attach(chart);
        RegisterGroup(owner);
        chart.ReplayNotice(null);
    }
    private void RegisterGroup(ReplayOwner owner)
    {
        replayGroups.Add(owner);
        owner.Disposed += group => { replayGroups.Remove(group); NotifyReplayGroupsChanged(); };
        NotifyReplayGroupsChanged();
    }
    private void NotifyReplayGroupsChanged()
    {
        foreach (var chart in Charts.OfType<ChartDocument>().Where(c => !c.IsClosed)) chart.ReplayGroupsChanged();
    }
    private List<ReplayGroupState> CaptureReplayGroups() => ReplayGroups.Select(g =>
        new ReplayGroupState(g.GroupId!.Value, g.Name, g.Members.First().Session.InputReference!, g.Source.Instrument, g.Capture()))
        .Concat(unresolvedGroups).ToList();

    private async Task RestoreReplayGroups(WorkspaceState state, List<(ChartDocument Document, ChartState State)> charts)
    {
        replayGroups.RemoveAll(g => g.IsDisposed);
        unresolvedGroups.Clear();
        var saved = state.ReplayGroups ?? [];
        foreach (var group in saved)
        {
            if (group is null) { Notice = "An empty saved replay group could not be restored."; continue; }
            var members = charts.Where(c => c.State.ReplayGroup == group.Id && !c.Document.IsClosed).Select(c => c.Document).ToArray();
            if (group.Id == Guid.Empty || saved.Count(g => g?.Id == group.Id) != 1 || string.IsNullOrWhiteSpace(group.Name) || group.Input is null || group.Instrument is null || group.Setup is null)
            {
                unresolvedGroups.Add(group);
                foreach (var chart in members) chart.ReplayNotice("Invalid saved replay group; reference retained for recovery.");
                continue;
            }
            var first = members.FirstOrDefault(c => c.Source?.Day is not null &&
                c.Session.InputReference is { } input && input.Sha256 == group.Input.Sha256 && input.Length == group.Input.Length
                && input.Symbol == group.Input.Symbol && input.InstrumentId == group.Input.InstrumentId
                && c.Source.Day.InstrumentId == group.Input.InstrumentId && c.Source.Instrument == group.Instrument);
            if (first is null) { unresolvedGroups.Add(group); continue; }
            var owner = new ReplayOwner(first) { GroupId = group.Id, Name = group.Name };
            foreach (var chart in members)
            {
                var error = owner.Compatibility(chart);
                if (error is not null) { chart.ReplayNotice(error + " Saved membership retained for recovery."); continue; }
                owner.Attach(chart); chart.UnresolvedGroup = null; chart.UnresolvedReplay = null;
            }
            if (owner.Members.Count == 0) { owner.Dispose(); unresolvedGroups.Add(group); continue; }
            RegisterGroup(owner);
            await owner.Restore(group.Setup);
        }
        foreach (var (chart, descriptor) in charts.Where(c => !c.Document.IsClosed))
        {
            if (chart.Replay is not null) continue;
            if (descriptor.ReplayGroup.HasValue) { chart.ReplayNotice("Saved replay group is unavailable; its reference is retained."); continue; }
            if (descriptor.Replay is { } setup && chart.Source?.Day is not null)
            {
                var owner = new ReplayOwner(chart); owner.Attach(chart);
                await owner.Restore(setup); chart.UnresolvedReplay = null;
            }
        }
    }
}
