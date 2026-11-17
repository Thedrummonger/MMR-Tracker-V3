using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

/// <summary>The latest reachable checks, areas, events, path states, inventory counts, and objective results.</summary>
public sealed record ReachabilityResult
{
    internal CompiledWorld? World { get; init; }
    internal TrackerInstance? Instance { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyCollection<PathState>> LocationStates { get; init; } =
        new Dictionary<string, IReadOnlyCollection<PathState>>();
    public IReadOnlyDictionary<string, IReadOnlyCollection<PathState>> EventStates { get; init; } =
        new Dictionary<string, IReadOnlyCollection<PathState>>();
    public IReadOnlySet<string> InitialEvents { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> ActiveEntrances { get; init; } = new HashSet<string>();
    public IReadOnlyDictionary<string, IReadOnlySet<PathState>> AreaStates { get; init; } =
        new Dictionary<string, IReadOnlySet<PathState>>();
    /// <summary>
    /// The areas from which each location's logic is satisfied. A location can appear
    /// in several areas while sharing one checked state and item assignment.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> ReachableLocationAreas { get; init; } =
        new Dictionary<string, IReadOnlySet<string>>();
    public IReadOnlySet<string> ReachedEvents { get; init; } = new HashSet<string>();
    public IReadOnlyDictionary<string, int> UsableItemCounts { get; init; } =
        new Dictionary<string, int>();
    public IReadOnlySet<string> ReachableEntrances { get; init; } = new HashSet<string>();
    public IReadOnlyList<ObjectiveProgress> Objectives { get; init; } = [];
    public bool HasCompletionObjectives => Objectives.Any(x => x.RequiredForCompletion);
    public bool IsComplete => HasCompletionObjectives &&
        Objectives.Where(x => x.RequiredForCompletion).All(x => x.IsSatisfied);
}

public sealed record ObjectiveProgress(
    string Id,
    string Name,
    bool IsSatisfied,
    bool RequiredForCompletion);

/// <summary>
/// The sole graph reachability implementation. It carries exact, compact pack-defined state
/// through entrances and internal transitions and uses dependency indexes when newly
/// reached events or auto-collected unrandomized items can unlock prior work.
/// </summary>
public sealed class LogicCalculation
{
    public ReachabilityResult CalculateLogic(
        CompiledWorld world,
        TrackerInstance instance,
        ReachabilityResult? previous = null)
    {
        var activeEntrances = instance.ExitPool.Values
            .Where(x => x.Active && x.CheckState == CheckState.Checked).Select(x => x.ID).ToHashSet(StringComparer.Ordinal);
        var reusePreviousResults = previous is not null && ReferenceEquals(world, previous.World) &&
            !world.Dependencies.HasStateReferences && !world.Dependencies.HasTrackingReferences &&
            !instance.PoolModesChanged && activeEntrances.SetEquals(previous.ActiveEntrances) &&
            previous.InitialEvents.All(instance.ManualEvents.Contains);
        CollectItems(reusePreviousResults);
        if (reusePreviousResults && previous!.UsableItemCounts.Any(x => (instance.ItemPool.GetValueOrDefault(x.Key)?.GetTotalUsable() ?? 0) < x.Value))
        {
            reusePreviousResults = false;
            CollectItems(false);
        }
        var ItemPool = instance.ItemPool;
        var events = (reusePreviousResults ? previous!.ReachedEvents.Concat(instance.ManualEvents) : instance.ManualEvents)
            .ToHashSet(StringComparer.Ordinal);
        var locationAreas = reusePreviousResults
            ? previous!.ReachableLocationAreas.ToDictionary(x => x.Key, x => x.Value.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal)
            : new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var reachableEntrances = reusePreviousResults ? previous!.ReachableEntrances.ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
        var areaStates = world.Areas.Keys.ToDictionary(
            x => x,
            x => reusePreviousResults ? new PathStateCollection(previous!.AreaStates[x]) : new PathStateCollection(),
            StringComparer.Ordinal);
        var queue = new Queue<(string AreaId, PathState State)>();
        var pending = new Dictionary<(string AreaId, PathState State), PendingLogicEntries>();
        var locationStates = new Dictionary<string, IReadOnlyCollection<PathState>>(StringComparer.Ordinal);
        var eventStates = new Dictionary<string, IReadOnlyCollection<PathState>>(StringComparer.Ordinal);
        var evaluator = new RuntimeExpressionEvaluator(ItemPool, events, instance, locationStates, eventStates);

        if (reusePreviousResults)
        {
            foreach (var item in ItemPool.Where(x => x.Value.GetTotalUsable() > previous!.UsableItemCounts.GetValueOrDefault(x.Key)))
                RequeueDependents(world.Dependencies.ItemDependents.GetValueOrDefault(item.Key));
            foreach (var id in instance.ManualEvents.Except(previous!.InitialEvents))
                RequeueDependents(world.Dependencies.EventDependents.GetValueOrDefault(id));
        }
        else
        {
            foreach (var area in world.Areas.Values.Where(x => x.IsRoot))
            {
                var initialStates = RuntimeStateOperations.InitialStates(world, area);
                foreach (var state in initialStates) Reach(area.ID, state);
            }
        }

        while (queue.TryDequeue(out var work))
        {
            if (!pending.Remove(work, out var pendingEntries))
            {
                continue;
            }
            if (!areaStates[work.AreaId].Contains(work.State))
            {
                continue;
            }
            var area = world.Areas[work.AreaId];
            foreach (var expansion in area.StateExpansions)
            {
                if (!pendingEntries.Includes(area.ID, expansion.DimensionId, LogicEntryType.StateExpansion))
                {
                    continue;
                }
                var expandedState = RuntimeStateOperations.ExpandAreaState(expansion, work.State, evaluator);
                if (!expandedState.Equals(work.State))
                {
                    Reach(area.ID, expandedState);
                }
            }

            foreach (var worldEvent in area.Events)
            {
                if (!pendingEntries.Includes(area.ID, worldEvent.ID, LogicEntryType.Event))
                {
                    continue;
                }
                if (world.Dependencies.StateTrackedEventIds.Contains(worldEvent.ID))
                {
                    var states = evaluator.Apply(worldEvent.Requirement, work.State);
                    if (AddStates(eventStates, worldEvent.ID, states))
                    {
                        events.Add(worldEvent.ID);
                        RequeueDependents(world.Dependencies.EventDependents.GetValueOrDefault(worldEvent.ID));
                    }
                }
                else if (!events.Contains(worldEvent.ID) && evaluator.Evaluate(worldEvent.Requirement, work.State))
                {
                    events.Add(worldEvent.ID);
                    RequeueDependents(world.Dependencies.EventDependents.GetValueOrDefault(worldEvent.ID));
                }
            }

            foreach (var location in area.Locations)
            {
                if (!pendingEntries.Includes(area.ID, location.ID, LogicEntryType.Location))
                {
                    continue;
                }
                var trackedCheck = instance.GetCheckableLocationByID(location.ID)!;
                var trackedLocation = trackedCheck as LocationObject;
                var sourceItem = trackedLocation?.GetItemAtCheck()?.LogicItem is { IsActivePackItem: true } item ? item.ID : null;
                var preservesState = sourceItem is not null && world.Dependencies.StateTrackedItemIds.Contains(sourceItem);
                if (preservesState)
                {
                    var states = evaluator.Apply(location.Requirement, work.State);
                    if (states.Count == 0) continue;
                    if (AddStates(locationStates, location.ID, states))
                        RequeueDependents(world.Dependencies.ItemDependents.GetValueOrDefault(sourceItem!));
                }
                else if (!evaluator.Evaluate(location.Requirement, work.State))
                {
                    continue;
                }

                if (!locationAreas.TryGetValue(location.ID, out var reachableAreas))
                {
                    reachableAreas = new HashSet<string>(StringComparer.Ordinal);
                    locationAreas[location.ID] = reachableAreas;
                }
                reachableAreas.Add(area.ID);
                trackedCheck.Available = true;
                if (trackedLocation is not null && instance.CollectItem(trackedLocation) is { } collectedItem)
                {
                    evaluator.InventoryChanged();
                    RequeueDependents(world.Dependencies.ItemDependents.GetValueOrDefault(collectedItem.ID));
                }
            }

            var transitionWorkState = work.State;
            foreach (var transition in area.StateTransitions)
            {
                if (!pendingEntries.Includes(area.ID, transition.ID, LogicEntryType.StateTransition))
                {
                    continue;
                }
                if (transition.StateEffects.Count > 0 && transition.StateEffects.All(effect =>
                        effect.Mode == StateEffectMode.Assign &&
                        transitionWorkState.ContainsValue(effect.DimensionId, effect.Value)))
                {
                    continue;
                }
                foreach (var constrainedState in evaluator.Apply(transition.Requirement, transitionWorkState))
                {
                    var reachedState = Reach(area.ID, RuntimeStateOperations.ApplyEffects(constrainedState, transition.StateEffects));
                    if (reachedState.ContainsAllStates(transitionWorkState))
                    {
                        transitionWorkState = reachedState;
                    }
                }
            }

            foreach (var entrance in area.Entrances)
            {
                if (!pendingEntries.Includes(area.ID, entrance.ID, LogicEntryType.Entrance))
                {
                    continue;
                }
                var constrainedStates = evaluator.Apply(entrance.Requirement, work.State).ToArray();
                if (constrainedStates.Length == 0)
                {
                    continue;
                }
                reachableEntrances.Add(entrance.ID);
                var exit = instance.ExitPool[entrance.ID];
                exit.Available = true;
                if (entrance.IsUnbound)
                {
                    continue;
                }
                if (!exit.IsChecked())
                {
                    continue;
                }
                if (entrance.TargetAreaId is not null)
                {
                    foreach (var constrainedState in constrainedStates)
                    {
                        Reach(entrance.TargetAreaId, RuntimeStateOperations.ApplyEffects(constrainedState, entrance.StateEffects));
                    }
                }
            }
        }

        var finalEvaluator = new RuntimeExpressionEvaluator(ItemPool, events, instance, locationStates, eventStates);
        var reachedStates = areaStates.Values.SelectMany(x => x).Distinct().ToArray();
        var objectives = world.Objectives.Select(objective => new ObjectiveProgress(
            objective.ID,
            objective.GetName(),
            reachedStates.Any(state => finalEvaluator.Evaluate(objective.Requirement, state)),
            objective.RequiredForCompletion)).ToArray();

        return new ReachabilityResult
        {
            World = world,
            Instance = instance,
            LocationStates = locationStates,
            EventStates = eventStates,
            InitialEvents = instance.ManualEvents.ToHashSet(StringComparer.Ordinal),
            ActiveEntrances = activeEntrances,
            AreaStates = areaStates.ToDictionary(
                x => x.Key,
                x => x.Value.ToReadOnlySet(),
                StringComparer.Ordinal),
            ReachableLocationAreas = locationAreas.ToDictionary(
                x => x.Key,
                x => (IReadOnlySet<string>)x.Value,
                StringComparer.Ordinal),
            ReachedEvents = events,
            UsableItemCounts = ItemPool.Where(x => x.Value.IsActivePackItem)
                .ToDictionary(x => x.Key, x => x.Value.GetTotalUsable(), StringComparer.Ordinal),
            ReachableEntrances = reachableEntrances,
            Objectives = objectives,
        };

        void CollectItems(bool usePrevious)
        {
            instance.UpdateItems();
            foreach (var location in instance.LocationPool.Values)
            {
                location.Available = usePrevious && previous!.ReachableLocationAreas.ContainsKey(location.ID);
                instance.CollectItem(location);
            }
        }

        PathState Reach(string areaId, PathState state)
        {
            if (areaStates[areaId].TryAdd(state, out var compactedState))
            {
                EnqueueAll(areaId, compactedState);
            }
            return compactedState;
        }

        void EnqueueAll(string areaId, PathState state)
        {
            var work = (areaId, state);
            if (pending.TryGetValue(work, out var current))
            {
                current.All = true;
                current.Entries.Clear();
                return;
            }
            pending[work] = new PendingLogicEntries { All = true };
            queue.Enqueue(work);
        }

        void EnqueueEntries(string areaId, PathState state, IEnumerable<LogicEntryReference> targets)
        {
            var work = (areaId, state);
            if (pending.TryGetValue(work, out var current))
            {
                if (!current.All)
                {
                    current.Entries.UnionWith(targets);
                }
                return;
            }
            pending[work] = new PendingLogicEntries { Entries = targets.ToHashSet() };
            queue.Enqueue(work);
        }

        void RequeueDependents(IReadOnlySet<LogicEntryReference>? targets)
        {
            if (targets is null)
            {
                return;
            }
            foreach (var group in targets.GroupBy(x => x.AreaId, StringComparer.Ordinal))
            {
                foreach (var state in areaStates[group.Key])
                {
                    EnqueueEntries(group.Key, state, group);
                }
            }
        }
    }

    private static bool AddStates(Dictionary<string, IReadOnlyCollection<PathState>> results,
        string id, IEnumerable<PathState> states)
    {
        if (!results.TryGetValue(id, out var existing))
        {
            existing = new PathStateCollection();
            results[id] = existing;
        }
        var reached = (PathStateCollection)existing;
        var changed = false;
        foreach (var state in states) changed |= reached.TryAdd(state, out _);
        return changed;
    }

    private sealed class PendingLogicEntries
    {
        public bool All { get; set; }
        public HashSet<LogicEntryReference> Entries { get; set; } = [];

        public bool Includes(string areaId, string entityId, LogicEntryType type) =>
            All || Entries.Contains(new LogicEntryReference(areaId, entityId, type));
    }
}
