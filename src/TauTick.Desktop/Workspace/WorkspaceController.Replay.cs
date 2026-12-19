using TauTick.UI;
using System.Text.Json.Nodes;

namespace TauTick.Desktop.Workspace;

internal sealed partial class WorkspaceController
{
    private readonly List<ReplayOwner> replayGroups = [];
    private readonly List<ReplayGroupState> unresolvedGroups = [];
    private IReadOnlyList<UnreadableReplayGroup> unreadableGroups = [];
    private JsonNode? unreadableGroupCatalog;
    internal IReadOnlyList<ReplayOwner> ReplayGroups => replayGroups.Where(g => !g.IsDisposed).ToArray();
    internal IReadOnlyList<ReplayGroupChoice> ReplayChoices { get; private set; } = [];
    internal void CreateReplayGroup(ChartDocument chart, bool sameRecordingOnly = false)
    {
        if (!chart.CanChangeMembership) return;
        if (chart.Source?.Day is null || chart.Session.InputReference is null) { chart.ReplayNotice("Replay groups require an MBO recording."); return; }
        if (chart.Replay?.GroupId is not null) return;
        if (chart.Replay?.Busy == true) { chart.ReplayNotice("Wait for the replay command to finish before creating a group."); return; }
        var owner = chart.Replay ?? new ReplayOwner(chart);
        var reason = owner.Compatibility(chart, creatingRecordingGroup: sameRecordingOnly);
        if (reason is not null)
        {
            if (chart.Replay is null) owner.Dispose();
            chart.ReplayNotice(reason);
            return;
        }
        var names = ReplayGroups.Select(g => g.Name).Concat(ReferencedUnresolvedGroups().Select(g => g.Name))
            .Concat(ReferencedUnreadableGroups().Select(g => g.Name)).ToHashSet(StringComparer.Ordinal);
        int number = 1;
        while (names.Contains($"Replay {number}")) number++;
        owner.GroupId = Guid.NewGuid(); owner.Name = $"Replay {number}";
        owner.SameRecordingOnly = sameRecordingOnly;
        chart.ClearReplayReference();
        RegisterGroup(owner, chart);
        chart.ReplayNotice(null);
    }
    private void RegisterGroup(ReplayOwner owner, ChartDocument first)
    {
        bool previouslySaved = unresolvedGroups.RemoveAll(saved => saved.Id == owner.GroupId) > 0;
        replayGroups.Add(owner);
        owner.Disposing += group =>
        {
            if (HasUnresolvedMember(group.GroupId, previouslySaved))
                unresolvedGroups.Add(group.CaptureGroup());
            replayGroups.Remove(group);
            UpdateReplayChoices();
            NotifyReplayGroupsChanged();
        };
        // Make the group discoverable before its first member can notify a subscriber.
        UpdateReplayChoices();
        if (first.Replay == owner) owner.Pause();
        else owner.Attach(first);
        NotifyReplayGroupsChanged();
    }
    private void UpdateReplayChoices()
    {
        var groups = ReplayGroups;
        static string DisplayName(ReplayOwner group) => group.SameRecordingOnly ? $"{group.Name} · same recording" : group.Name;
        var names = groups.Select(DisplayName).ToHashSet(StringComparer.Ordinal);
        var labels = new HashSet<string>(StringComparer.Ordinal) { "Independent" };
        var choices = new List<ReplayGroupChoice>();
        foreach (var group in groups)
        {
            var name = DisplayName(group);
            var label = name;
            if (!labels.Add(label))
            {
                var suffix = 2;
                do { label = $"{name} ({suffix++})"; }
                while (names.Contains(label) || !labels.Add(label));
            }
            choices.Add(new(group.GroupId, label));
        }
        ReplayChoices = choices;
    }
    private void NotifyReplayGroupsChanged()
    {
        foreach (var chart in Charts.OfType<ChartDocument>().Where(c => !c.IsClosed)) chart.ReplayGroupsChanged();
    }
    // A missing or unreadable ID cannot identify which saved descriptor belongs to the chart.
    private bool HasUnresolvedMember(Guid? groupId, bool includeUnidentifiedMembership = true) => Charts.OfType<ChartDocument>().Any(c => !c.IsClosed &&
        (includeUnidentifiedMembership && c.HasUnidentifiedMembership || c.UnresolvedGroup is { } id && (groupId is null || groupId == id)));
    private IEnumerable<ReplayGroupState> ReferencedUnresolvedGroups() => unresolvedGroups.Where(g => HasUnresolvedMember(g.Id));
    private IEnumerable<UnreadableReplayGroup> ReferencedUnreadableGroups() => unreadableGroups.Where(g => HasUnresolvedMember(g.Id));
    private async Task RestoreReplayGroups(WorkspaceState state, List<(ChartDocument Document, ChartState State)> charts,
        Dictionary<ChartDocument, string> unavailable)
    {
        replayGroups.RemoveAll(g => g.IsDisposed);
        var saved = state.ReplayGroups ?? [];
        foreach (var group in saved)
        {
            if (group is null) { Notice = "An empty saved replay group could not be restored."; continue; }
            // Attaching one member can synchronously close or regroup another.
            var members = charts.Select(c => c.Document)
                .Where(c => !c.IsClosed && c.Replay is null && c.UnresolvedGroup == group.Id);
            if (group.Id == Guid.Empty || saved.Count(g => g?.Id == group.Id) != 1 || unreadableGroups.Any(raw => raw.Id == group.Id) ||
                string.IsNullOrWhiteSpace(group.Name) || group.Input is null || group.Instrument is null || group.Setup is null)
            {
                foreach (var chart in members) unavailable[chart] = "The saved group descriptor is invalid.";
                continue;
            }
            ReplayOwner? owner = null;
            foreach (var chart in members)
            {
                if (chart.UnreadableReplay is not null) continue;
                if (owner?.IsDisposed == true) owner = null;
                var error = SavedInputMismatch(chart, group) ?? unavailable.GetValueOrDefault(chart) ?? owner?.InputMismatch(chart, group.SameRecordingOnly);
                if (error is not null) { unavailable[chart] = error; continue; }
                owner ??= new ReplayOwner(chart, group.Setup) { GroupId = group.Id, Name = group.Name, SameRecordingOnly = group.SameRecordingOnly };
                if (owner.Members.Count == 0) RegisterGroup(owner, chart);
                else owner.Attach(chart);
            }
            if (owner is null || owner.IsDisposed) continue;
            if (owner.Members.Count == 0) { owner.Dispose(); continue; }
            await owner.Restore();
        }
        foreach (var (chart, _) in charts.Where(c => !c.Document.IsClosed))
        {
            if (chart.Replay is not null) continue;
            if (chart.UnreadableReplay is not null)
            {
                chart.RestoreUnavailable(chart.UnreadableReplay.MissingMembership
                    ? "The chart is missing its saved replay membership. Its setup and possible groups are retained."
                    : chart.UnreadableReplay.MissingSetup
                        ? "The chart is missing its saved replay setup. Clear saved replay to return to Overview."
                        : "The saved replay membership or setup could not be read. Its original value is retained.");
                continue;
            }
            if (chart.UnresolvedGroup.HasValue || chart.HasUnidentifiedMembership && unavailable.ContainsKey(chart))
            {
                var reason = unavailable.GetValueOrDefault(chart) ?? (unreadableGroupCatalog is not null
                    ? "The saved group collection could not be read."
                    : unreadableGroups.Any(g => g.Id is null || g.Id == chart.UnresolvedGroup)
                        ? "The saved group descriptor could not be read." : "The group descriptor is missing.");
                chart.RestoreUnavailable($"Saved replay group is unavailable. {reason} Its reference is retained.",
                    incompatibleMembership: chart.Source is not null && unavailable.ContainsKey(chart));
                continue;
            }
            if (chart.UnresolvedReplay is { } setup)
            {
                if (chart.Source?.Day is null) { chart.RestoreUnavailable("The saved replay recording is unavailable; setup retained."); continue; }
                var owner = new ReplayOwner(chart, setup); owner.Attach(chart);
                await owner.Restore();
            }
        }
    }

    private static string? SavedInputMismatch(ChartDocument chart, ReplayGroupState group)
    {
        if (chart.UnreadableInput is not null) return ChartDocument.InputRecoveryNotice;
        if (chart.Session.InputReference is not { } input || chart.Source is not { } source)
            return "The chart's input could not be verified.";
        if (source.Day is not { } day) return source.IsMultiDay ? "Replay requires a single MBO recording." : "A CSV chart cannot replay MBO events.";
        if (SavedReferenceMismatch(input, group.Input) is { } mismatch) return mismatch;
        if (day.InstrumentId != group.Input.InstrumentId || source.Instrument != group.Instrument)
            return "The source instrument or contract differs from the saved group.";
        return source.ReplayContractMismatch(group.SameRecordingOnly);
    }

    private static string? SavedReferenceMismatch(CsvInputReference chart, CsvInputReference group)
    {
        if (!chart.MatchesContent(group)) return "The recording revision differs from the saved group.";
        if (chart.InstrumentId.HasValue && chart.InstrumentId != group.InstrumentId ||
            chart.Symbol is not null && group.Symbol is not null && chart.Symbol != group.Symbol)
            return "The source instrument or contract differs from the saved group.";
        return null;
    }

    private static ChartState ResolveSavedMembership(ChartState chart, IReadOnlyDictionary<Guid, ReplayGroupState> groups,
        out string? error)
    {
        error = null;
        if (chart.ReplayOrigin is { } origin && (origin.GroupId == Guid.Empty || origin.GroupId != chart.ReplayGroup))
        {
            error = "The chart's saved replay setup conflicts with its referenced group.";
            return chart with { UnverifiedGroup = true };
        }
        if (chart.ReplayGroup is not { } id) return chart;
        var group = groups.GetValueOrDefault(id);
        if (group?.Input is null || chart.Input is null || SavedReferenceMismatch(chart.Input, group.Input) is not null)
            return chart with { UnverifiedGroup = true };
        if (chart.ReplayOrigin is not null || chart.UnreadableReplay is not null || chart.Replay is not { } member || group.Setup is null)
            return chart;

        // Older layouts have no explicit origin. Preserve an agreeing membership even while its file is missing.
        if (member.SameBoundary(group.Setup)) return chart with { ReplayOrigin = new(id) };
        if (groups.Values.Any(other => other.Id != id && other.Instrument == group.Instrument && other.Input is not null &&
            group.Input.MatchesContent(other.Input) && group.Input.InstrumentId == other.Input.InstrumentId &&
            other.Setup is { } setup && member.SameBoundary(setup)))
        {
            error = "The chart's saved replay setup conflicts with the referenced group.";
            return chart with { UnverifiedGroup = true };
        }
        return chart;
    }
}
