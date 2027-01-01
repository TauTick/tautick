using System.Text.Json;
using System.Text.Json.Nodes;

namespace TauTick.Desktop.Workspace;

internal sealed record UnreadableChartReplay(JsonNode? Membership, JsonNode? Setup, bool MissingMembership, bool MissingSetup, JsonNode? Origin)
{
    internal bool HasUnidentifiedMembership => MissingMembership || Membership is not null || Origin is not null;
}
internal sealed record UnreadableChartInput(JsonNode? Reference, JsonNode? ContractYear);

internal sealed record UnreadableReplayGroup(JsonNode Value)
{
    private static string? Text(JsonNode node, string key) =>
        node is JsonObject obj && obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    internal Guid? Id { get; } = Guid.TryParse(Text(Value, "Id"), out var id) ? id : null;
    internal string? Name { get; } = Text(Value, "Name");
}

/// <summary>Keep unreadable replay fields in their original JSON slots while the rest of the layout is usable.</summary>
internal static class WorkspaceReplayJson
{
    internal static WorkspaceState Read(JsonElement root, JsonSerializerOptions options)
    {
        var json = JsonObject.Create(root) ?? throw new JsonException("Empty workspace.");
        int version = root.GetProperty("Version").GetInt32();
        bool requiresReplayFields = version == 3;
        if (version != 1 && (!requiresReplayFields || ChartObjects(json).All(c => c.ContainsKey("ReplayGroup") && c.ContainsKey("Replay"))))
        {
            try
            {
                var complete = root.Deserialize<WorkspaceState>(options) ?? throw new JsonException("Empty workspace.");
                WorkspaceStore.Validate(complete);
                return complete;
            }
            catch (Exception ex) when (InvalidValue(ex) || ex is InvalidDataException) { }
        }

        var groups = new List<UnreadableReplayGroup>();
        if (json["ReplayGroups"] is JsonArray descriptors)
        {
            foreach (var descriptor in descriptors.OfType<JsonNode>().ToArray())
                if (!Readable<ReplayGroupState>(descriptor))
                {
                    descriptors.Remove(descriptor);
                    groups.Add(new(descriptor.DeepClone()));
                }
        }
        else if (json["ReplayGroups"] is { } catalog)
        {
            json.Remove("ReplayGroups");
            json["UnreadableReplayGroups"] = catalog;
        }
        var unreadable = new Dictionary<Guid, UnreadableChartReplay>();
        var inputs = new Dictionary<Guid, UnreadableChartInput>();
        var invalidRanges = new HashSet<Guid>();
        foreach (var chart in ChartObjects(json, legacy: version == 1))
        {
            var id = chart["Id"]?.GetValue<Guid>() ?? throw new JsonException("Missing chart identity.");
            if (TakeUnreadableInput(chart) is { } input) inputs.Add(id, input);
            RemoveUnreadable<long>(chart, nameof(ChartState.PinnedPriceNanos));
            RemoveUnreadable<Charting.ChartWheelMode>(chart, nameof(ChartState.WheelMode));
            if (RemoveUnreadable<Charting.ChartTimeRange>(chart, nameof(ChartState.TimeRange)) is not null)
                invalidRanges.Add(id);
            bool missingMembership = requiresReplayFields && !chart.ContainsKey("ReplayGroup");
            bool missingSetup = requiresReplayFields && !chart.ContainsKey("Replay");
            var membership = RemoveUnreadable<Guid>(chart, "ReplayGroup");
            var setup = RemoveUnreadable<ReplaySetup>(chart, "Replay");
            var origin = RemoveUnreadable<SavedReplayOrigin>(chart, "ReplayOrigin");
            if (missingMembership || missingSetup || membership is not null || setup is not null || origin is not null)
                unreadable.Add(id, new(membership, setup, missingMembership, missingSetup, origin));
        }

        var state = version == 1
            ? WorkspaceStore.Migrate(json.Deserialize<LegacyWorkspaceState>(options) ?? throw new JsonException("Empty workspace."))
            : json.Deserialize<WorkspaceState>(options) ?? throw new JsonException("Empty workspace.");
        WorkspaceStore.Validate(state);
        foreach (var chart in state.Windows.SelectMany(w => w.Tabs).SelectMany(t => t.Charts))
        {
            chart.UnreadableReplay = unreadable.GetValueOrDefault(chart.Id);
            chart.UnreadableInput = inputs.GetValueOrDefault(chart.Id);
            chart.UnreadableTimeRange = invalidRanges.Contains(chart.Id);
        }
        return state with { UnreadableGroups = groups };
    }

    internal static string Write(WorkspaceState state, JsonSerializerOptions options)
    {
        var unreadable = state.Windows.SelectMany(w => w.Tabs).SelectMany(t => t.Charts)
            .Where(c => c.UnreadableReplay is not null || c.UnreadableInput is not null).ToDictionary(c => c.Id);
        bool restoreCatalogSlot = state.UnreadableReplayGroups is not null &&
            state.ReplayGroups is not { Count: > 0 } && state.UnreadableGroups.Count == 0;
        if (unreadable.Count == 0 && state.UnreadableGroups.Count == 0 && !restoreCatalogSlot)
            return JsonSerializer.Serialize(state, options);

        var json = JsonSerializer.SerializeToNode(state, options)!.AsObject();
        if (restoreCatalogSlot)
        {
            json.Remove("UnreadableReplayGroups");
            json["ReplayGroups"] = state.UnreadableReplayGroups!.DeepClone();
        }
        if (state.UnreadableGroups.Count > 0)
        {
            var groups = (json["ReplayGroups"] ??= new JsonArray()).AsArray();
            foreach (var group in state.UnreadableGroups) groups.Add(group.Value.DeepClone());
        }
        foreach (var chart in ChartObjects(json))
        {
            if (!unreadable.TryGetValue(chart["Id"]!.GetValue<Guid>(), out var raw)) continue;
            if (raw.UnreadableInput is { } input)
            {
                chart["Input"] = input.Reference?.DeepClone();
                chart["InputContractYear"] = input.ContractYear?.DeepClone();
            }
            if (raw.UnreadableReplay?.MissingMembership == true) chart.Remove("ReplayGroup");
            else if (raw.UnreadableReplay?.Membership is { } membership) chart["ReplayGroup"] = membership.DeepClone();
            if (raw.UnreadableReplay?.MissingSetup == true) chart.Remove("Replay");
            else if (raw.UnreadableReplay?.Setup is { } setup) chart["Replay"] = setup.DeepClone();
            if (raw.UnreadableReplay?.Origin is { } origin) chart["ReplayOrigin"] = origin.DeepClone();
        }
        return json.ToJsonString(options);
    }

    private static IEnumerable<JsonObject> ChartObjects(JsonObject json, bool legacy = false)
    {
        var tabs = legacy ? Children(json, "Workspaces") : Children(json, "Windows").SelectMany(w => Children(w, "Tabs"));
        return tabs.SelectMany(t => Children(t, "Charts"));
    }

    private static IEnumerable<JsonObject> Children(JsonObject parent, string key) =>
        parent[key] is JsonArray children ? children.OfType<JsonObject>() : [];

    private static UnreadableChartInput? TakeUnreadableInput(JsonObject chart)
    {
        var reference = chart["Input"];
        var year = chart["InputContractYear"];
        if ((reference is null || Readable<CsvInputReference>(reference, r => r.IsValid)) &&
            (year is null || Readable<int>(year))) return null;

        // The reference and its maturity identify one input. Loading either in isolation could accept a different contract.
        chart.Remove("Input");
        chart.Remove("InputContractYear");
        return new(reference?.DeepClone(), year?.DeepClone());
    }

    private static JsonNode? RemoveUnreadable<T>(JsonObject source, string key)
    {
        var value = source[key];
        if (value is null || Readable<T>(value)) return null;
        source.Remove(key);
        return value.DeepClone();
    }

    private static bool Readable<T>(JsonNode value, Func<T, bool>? valid = null)
    {
        try { return value.Deserialize<T>() is { } result && (valid is null || valid(result)); }
        catch (Exception ex) when (InvalidValue(ex)) { return false; }
    }

    private static bool InvalidValue(Exception ex) => ex is JsonException or ArgumentException or FormatException or OverflowException;
}
