using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

internal static class DependencyIndexBuilder
{
    public static LogicDependencyIndex Build(IEnumerable<EntranceRandoArea> areas, IEnumerable<CompiledObjective> objectives)
    {
        var itemDependents = new Dictionary<string, HashSet<LogicEntryReference>>(StringComparer.Ordinal);
        var eventDependents = new Dictionary<string, HashSet<LogicEntryReference>>(StringComparer.Ordinal);
        var stateTrackedItemIds = new HashSet<string>(StringComparer.Ordinal);
        var stateTrackedEventIds = new HashSet<string>(StringComparer.Ordinal);
        var hasTrackingReferences = false;

        foreach (var area in areas)
        {
            foreach (var location in area.Locations)
            {
                Add(location.Requirement, new LogicEntryReference(area.ID, location.ID, LogicEntryType.Location));
            }

            foreach (var worldEvent in area.Events)
            {
                Add(worldEvent.Requirement, new LogicEntryReference(area.ID, worldEvent.ID, LogicEntryType.Event));
            }

            foreach (var entrance in area.Entrances)
            {
                Add(entrance.Requirement, new LogicEntryReference(area.ID, entrance.ID, LogicEntryType.Entrance));
            }

            foreach (var transition in area.StateTransitions)
            {
                Add(transition.Requirement, new LogicEntryReference(area.ID, transition.ID, LogicEntryType.StateTransition));
            }

            foreach (var expansion in area.StateExpansions)
            {
                var target = new LogicEntryReference(area.ID, expansion.DimensionId, LogicEntryType.StateExpansion);
                foreach (var requirement in expansion.ContinueRequirements.Values)
                {
                    Add(requirement, target);
                }
            }
        }

        foreach (var objective in objectives)
            Add(objective.Requirement, null);

        return new LogicDependencyIndex
        {
            ItemDependents = ToReadOnlyIndex(itemDependents),
            EventDependents = ToReadOnlyIndex(eventDependents),
            StateTrackedItemIds = stateTrackedItemIds,
            StateTrackedEventIds = stateTrackedEventIds,
            HasTrackingReferences = hasTrackingReferences,
        };

        void Add(LogicExpression expression, LogicEntryReference? target, bool preserveState = false)
        {
            switch (expression)
            {
                case LocationItemExpression or EntranceDestinationExpression or EntranceAreaExpression:
                    hasTrackingReferences = true;
                    break;
                case CheckedLocationCountExpression:
                    if (target.HasValue) hasTrackingReferences = true;
                    break;
                case ItemCountExpression item:
                    AddItem(item.ItemId);
                    break;
                case ItemGroupCountExpression group:
                    foreach (var itemId in group.ItemIds)
                    {
                        AddItem(itemId);
                    }
                    break;
                case ItemGroupSumExpression sum:
                    foreach (var itemId in sum.Groups.SelectMany(x => x.ItemIds).Distinct(StringComparer.Ordinal))
                    {
                        AddItem(itemId);
                    }
                    break;
                case EventExpression worldEvent:
                    if (target.HasValue) AddDependency(eventDependents, worldEvent.EventId, target.Value);
                    if (preserveState) stateTrackedEventIds.Add(worldEvent.EventId);
                    break;
                case StateReferenceExpression reference:
                    Add(reference.Reference, target, true);
                    break;
                case AllExpression all:
                    foreach (var term in all.Terms)
                    {
                        Add(term, target, preserveState);
                    }
                    break;
                case AnyExpression any:
                    foreach (var term in any.Terms)
                    {
                        Add(term, target, preserveState);
                    }
                    break;
                case NotExpression not:
                    Add(not.Term, target, preserveState);
                    break;
            }

            void AddItem(string id)
            {
                if (target.HasValue) AddDependency(itemDependents, id, target.Value);
                if (preserveState) stateTrackedItemIds.Add(id);
            }
        }
    }

    private static void AddDependency(
        Dictionary<string, HashSet<LogicEntryReference>> index,
        string id,
        LogicEntryReference target)
    {
        if (!index.TryGetValue(id, out var targets))
        {
            targets = [];
            index[id] = targets;
        }

        targets.Add(target);
    }

    private static IReadOnlyDictionary<string, IReadOnlySet<LogicEntryReference>> ToReadOnlyIndex(
        Dictionary<string, HashSet<LogicEntryReference>> source) =>
        source.ToDictionary(
            x => x.Key,
            x => (IReadOnlySet<LogicEntryReference>)x.Value,
            StringComparer.Ordinal);
}
