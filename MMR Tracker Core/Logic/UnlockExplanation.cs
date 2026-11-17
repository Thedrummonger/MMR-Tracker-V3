using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

/// <summary>
/// Records how a requirement was satisfied, including the items, events, and source
/// locations it used. For alternative requirements, only the successful branch is kept.
/// </summary>
public sealed record RequirementExplanation
{
    public LogicExpression Expression { get; init; } = LogicExpression.True;
    public bool ExpectedValue { get; init; } = true;
    public PathState ResultState { get; init; } = new(Array.Empty<KeyValuePair<string, string>>());
    public IReadOnlyList<RequirementExplanation> Terms { get; init; } = [];
    public IReadOnlyDictionary<string, int> UsedItems { get; init; } =
        new Dictionary<string, int>();
    public IReadOnlySet<string> UsedEvents { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> UsedLocations { get; init; } = new HashSet<string>();
}

public enum UnlockPathStepType
{
    Entrance,
    StateTransition,
}

/// <summary>An entrance or state change along the path to a check.</summary>
public sealed record UnlockPathStep
{
    public UnlockPathStepType Type { get; init; }
    public string Id { get; init; } = string.Empty;
    public string SourceAreaId { get; init; } = string.Empty;
    public string DestinationAreaId { get; init; } = string.Empty;
    public RequirementExplanation Requirement { get; init; } = new();
}

/// <summary>
/// Explains one way to reach a location, event, entrance, or state transition.
/// </summary>
public sealed record UnlockExplanation
{
    public LogicEntryReference Target { get; init; }
    public RequirementExplanation Requirement { get; init; } = new();
    public IReadOnlyList<UnlockPathStep> Path { get; init; } = [];
    public IReadOnlyList<UnlockExplanation> PrerequisiteExplanations { get; init; } = [];
}

/// <summary>Plain-text presentation shared by console and graphical frontends.</summary>
public static class UnlockExplanationFormatter
{
    public static IReadOnlyList<string> Format(CompiledWorld world, UnlockExplanation explanation)
    {
        var lines = new List<string>();
        var targetArea = world.Areas.GetValueOrDefault(explanation.Target.AreaId);
        lines.Add($"{DisplayTarget(world, explanation.Target)} in {targetArea?.GetName() ?? explanation.Target.AreaId}");

        lines.Add(string.Empty);
        lines.Add("Path:");
        if (explanation.Path.Count == 0)
        {
            lines.Add($"  Start in {targetArea?.GetName() ?? explanation.Target.AreaId}");
        }
        else
        {
            var firstArea = world.Areas.GetValueOrDefault(explanation.Path[0].SourceAreaId);
            lines.Add($"  Start in {firstArea?.GetName() ?? explanation.Path[0].SourceAreaId}");
            foreach (var step in explanation.Path)
            {
                var source = world.Areas.GetValueOrDefault(step.SourceAreaId)?.GetName() ?? step.SourceAreaId;
                var destination = world.Areas.GetValueOrDefault(step.DestinationAreaId)?.GetName() ?? step.DestinationAreaId;
                var name = step.Type == UnlockPathStepType.Entrance
                    ? world.Entrances.GetValueOrDefault(step.Id)?.GetName() ?? step.Id
                    : step.Id;
                lines.Add(step.Type == UnlockPathStepType.Entrance
                    ? $"  {source} -- {name} --> {destination}"
                    : $"  {source}: {name} (state transition)");
                AddRequirement(lines, world, step.Requirement, "    Requires: ");
            }
        }

        lines.Add(string.Empty);
        lines.Add("Check requirement:");
        AddRequirement(lines, world, explanation.Requirement, "  ");

        var related = RelatedExplanations().ToArray();
        var requirementExplanations = related
            .SelectMany(x => x.Path.Select(step => step.Requirement).Append(x.Requirement))
            .ToArray();
        var items = new Dictionary<string, int>(StringComparer.Ordinal);
        var events = new HashSet<string>(StringComparer.Ordinal);
        foreach (var requirementExplanation in requirementExplanations)
        {
            foreach (var item in requirementExplanation.UsedItems)
                items[item.Key] = Math.Max(items.GetValueOrDefault(item.Key), item.Value);
            events.UnionWith(requirementExplanation.UsedEvents);
        }
        if (items.Count > 0)
        {
            var usedLocations = requirementExplanations.SelectMany(x => x.UsedLocations).ToHashSet(StringComparer.Ordinal);
            lines.Add(string.Empty);
            lines.Add("Items used:");
            foreach (var item in items.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                var trackedItem = world.Items.GetValueOrDefault(item.Key);
                var sources = (trackedItem?.AquiredLocally ?? [])
                    .Where(location => usedLocations.Contains(location.ID))
                    .Select(location => location.GetName()).ToArray();
                var sourceText = sources.Length == 0 ? string.Empty : $" — Source: {string.Join(", ", sources)}";
                lines.Add($"  {trackedItem?.GetName() ?? item.Key} x{item.Value}{sourceText}");
            }
        }
        if (events.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Events used:");
            foreach (var eventId in events.OrderBy(x => x, StringComparer.Ordinal))
                lines.Add($"  {eventId}");
        }
        return lines;

        IEnumerable<UnlockExplanation> RelatedExplanations()
        {
            var pending = new Stack<UnlockExplanation>();
            var seen = new HashSet<(LogicEntryReference, PathState)>();
            pending.Push(explanation);
            while (pending.TryPop(out var current))
            {
                if (!seen.Add((current.Target, current.Requirement.ResultState))) continue;
                yield return current;
                foreach (var prerequisite in current.PrerequisiteExplanations)
                    pending.Push(prerequisite);
            }
        }
    }

    private static void AddRequirement(
        ICollection<string> lines,
        CompiledWorld world,
        RequirementExplanation requirementExplanation,
        string prefix)
    {
        var descriptions = DescribeLeaves(world, requirementExplanation).Distinct(StringComparer.Ordinal).ToArray();
        if (descriptions.Length == 0)
        {
            lines.Add(prefix + "None");
            return;
        }
        foreach (var description in descriptions)
            lines.Add(prefix + description);
    }

    private static IEnumerable<string> DescribeLeaves(CompiledWorld world, RequirementExplanation requirementExplanation)
    {
        if (requirementExplanation.Terms.Count > 0)
        {
            foreach (var term in requirementExplanation.Terms)
                foreach (var description in DescribeLeaves(world, term))
                    yield return description;
            yield break;
        }

        var not = requirementExplanation.ExpectedValue ? string.Empty : "NOT ";
        switch (requirementExplanation.Expression)
        {
            case StateReferenceExpression reference:
                foreach (var description in DescribeLeaves(world, requirementExplanation with { Expression = reference.Reference }))
                    yield return description;
                if (reference.Dimensions.Count > 0)
                    yield return $"Compatible state: {string.Join(", ", reference.Dimensions.Select(id => $"{id}={string.Join("/", requirementExplanation.ResultState.GetValues(id))}"))}";
                if (reference.UnrandomizedDimensions.Count > 0)
                    yield return $"Unrandomized source state: {string.Join(", ", reference.UnrandomizedDimensions.Select(id => $"{id}={string.Join("/", requirementExplanation.ResultState.GetValues(id))}"))}";
                foreach (var source in requirementExplanation.UsedLocations)
                    yield return $"Source: {world.LocationLogicEntries[source][0].GetName()}";
                yield break;
            case ConstantExpression:
                yield break;
            case ItemCountExpression item:
                yield return $"{not}{world.Items.GetValueOrDefault(item.ItemId)?.GetName() ?? item.ItemId} x{item.Minimum}";
                break;
            case LocationItemExpression placement:
                yield return $"{not}{world.LocationLogicEntries[placement.LocationId][0].GetName()} contains {world.Items[placement.ItemId].GetName()}";
                break;
            case CheckedLocationCountExpression locations:
                yield return $"{not}At least {locations.Minimum} checked locations";
                foreach (var id in requirementExplanation.UsedLocations)
                    yield return $"Checked: {world.LocationLogicEntries[id][0].GetName()}";
                break;
            case EntranceDestinationExpression entrance:
                yield return $"{not}{world.Entrances[entrance.EntranceId].GetName()} leads to {world.Entrances[entrance.DestinationId].OriginalTargetArea?.GetName() ?? world.Entrances[entrance.DestinationId].GetName()}";
                break;
            case EntranceAreaExpression entrance:
                yield return $"{not}{world.Entrances[entrance.EntranceId].GetName()} leads to {world.Areas[entrance.AreaId].GetName()}";
                break;
            case ItemGroupCountExpression group:
                yield return $"{not}{group.Minimum} from item group ({string.Join(", ", group.ItemIds)})";
                break;
            case ItemGroupSumExpression sum:
                yield return $"{not}{sum.Minimum} from combined item groups";
                break;
            case EventExpression worldEvent:
                yield return $"{not}event {worldEvent.EventId}";
                break;
            case StateExpression state:
                yield return $"{not}{state.DimensionId} {state.Comparison} {string.Join("/", state.Values)}";
                break;
            case StateConstraintExpression constraint:
                yield return $"{not}{constraint.DimensionId} = {constraint.RequiredValue}";
                break;
            default:
                yield return $"{not}{requirementExplanation.Expression}";
                break;
        }
    }

    private static string DisplayTarget(CompiledWorld world, LogicEntryReference target) => target.Type switch
    {
        LogicEntryType.Location => world.LocationLogicEntries.GetValueOrDefault(target.EntityId)?
            .FirstOrDefault()?.GetName() ?? target.EntityId,
        LogicEntryType.Entrance => world.Entrances.GetValueOrDefault(target.EntityId)?.GetName() ?? target.EntityId,
        _ => target.EntityId,
    };
}
