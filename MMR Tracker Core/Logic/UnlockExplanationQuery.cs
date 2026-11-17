using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

/// <summary>
/// Finds the path and requirements that unlocked a check. Runs only when requested,
/// not during normal logic updates.
/// </summary>
public sealed class UnlockExplanationQuery
{
    private const int MaximumExploredStates = 100_000;

    public IReadOnlyList<UnlockExplanation> ExplainLocation(
        CompiledWorld world,
        ReachabilityResult reachability,
        string locationId)
    {
        if (!reachability.ReachableLocationAreas.TryGetValue(locationId, out var reachableAreas))
        {
            return [];
        }

        var prerequisiteCache = new Dictionary<string, UnlockExplanation?>(StringComparer.Ordinal);
        return (world.LocationLogicEntries.GetValueOrDefault(locationId) ?? [])
            .Where(x => reachableAreas.Contains(x.Area.ID))
            .Select(x => ExplainTarget(
                world,
                reachability,
                new LogicEntryReference(x.Area.ID, x.ID, LogicEntryType.Location),
                x.Area,
                x.Requirement,
                prerequisiteCache,
                new Dictionary<string, UnlockPrerequisite>(StringComparer.Ordinal)))
            .Where(x => x is not null)
            .Cast<UnlockExplanation>()
            .OrderBy(x => x.Target.AreaId, StringComparer.Ordinal)
            .ToArray();
    }

    public UnlockExplanation? ExplainEntrance(
        CompiledWorld world,
        ReachabilityResult reachability,
        string entranceId)
    {
        if (!reachability.ReachableEntrances.Contains(entranceId) ||
            !world.Entrances.TryGetValue(entranceId, out var entrance))
        {
            return null;
        }
        return ExplainTarget(
            world,
            reachability,
            new LogicEntryReference(entrance.Area.ID, entrance.ID, LogicEntryType.Entrance),
            entrance.Area,
            entrance.Requirement,
            new Dictionary<string, UnlockExplanation?>(StringComparer.Ordinal),
            new Dictionary<string, UnlockPrerequisite>(StringComparer.Ordinal));
    }

    private UnlockExplanation? ExplainTarget(
        CompiledWorld world,
        ReachabilityResult reachability,
        LogicEntryReference target,
        EntranceRandoArea targetArea,
        LogicExpression requirement,
        Dictionary<string, UnlockExplanation?> prerequisiteCache,
        Dictionary<string, UnlockPrerequisite> resolvingPrerequisites,
        UnlockPrerequisite? constraint = null)
    {
        if (constraint?.State is not null)
        {
            requirement = new AllExpression([requirement, .. constraint.Dimensions.Select(id =>
                new StateExpression { DimensionId = id, Comparison = StateComparison.In, Values = constraint.State.GetValues(id).ToArray() })]);
        }
        var unreachablePrerequisites = new Dictionary<string, UnlockPrerequisite>(StringComparer.Ordinal);
        while (true)
        {
            var unlockPath = FindUnlockPath(world, reachability, targetArea, requirement,
                resolvingPrerequisites.Values.Concat(unreachablePrerequisites.Values).ToArray());
            if (unlockPath is null) return null;
            var prerequisites = new List<UnlockExplanation>();
            UnlockPrerequisite? failedPrerequisite = null;
            foreach (var requiredSource in unlockPath.Value.Path.Select(x => x.Requirement).Append(unlockPath.Value.Requirement)
                         .SelectMany(requirementExplanation => GetPrerequisites(requirementExplanation, reachability.Instance!)).DistinctBy(x => x.Key))
            {
                if (requiredSource.IsEvent && reachability.InitialEvents.Contains(requiredSource.Id)) continue;
                var prerequisite = ExplainPrerequisite(requiredSource);
                if (prerequisite is null)
                {
                    failedPrerequisite = requiredSource;
                    break;
                }
                prerequisites.Add(prerequisite);
            }
            if (failedPrerequisite is null) return new UnlockExplanation
            {
                Target = target, Requirement = unlockPath.Value.Requirement,
                Path = unlockPath.Value.Path, PrerequisiteExplanations = prerequisites,
            };
            if (!unreachablePrerequisites.TryAdd(failedPrerequisite.Key, failedPrerequisite)) return null;
        }

        UnlockExplanation? ExplainPrerequisite(UnlockPrerequisite requiredSource)
        {
            var useCache = !world.Dependencies.HasStateReferences;
            if (useCache && prerequisiteCache.TryGetValue(requiredSource.Key, out var cached)) return cached;
            if (!resolvingPrerequisites.TryAdd(requiredSource.Key, requiredSource)) return null;
            IEnumerable<CompiledLogicEntry> logicEntries = requiredSource.IsEvent
                ? world.Areas.Values.SelectMany(x => x.Events).Where(x => x.ID == requiredSource.Id)
                : world.LocationLogicEntries.GetValueOrDefault(requiredSource.Id) ?? [];
            UnlockExplanation? result = null;
            foreach (var logicEntry in logicEntries)
            {
                result = ExplainTarget(world, reachability,
                    new LogicEntryReference(logicEntry.Area.ID, requiredSource.Id, requiredSource.IsEvent ? LogicEntryType.Event : LogicEntryType.Location),
                    logicEntry.Area, logicEntry.Requirement, prerequisiteCache, resolvingPrerequisites, requiredSource);
                if (result is not null) break;
            }
            resolvingPrerequisites.Remove(requiredSource.Key);
            if (useCache && result is not null) prerequisiteCache[requiredSource.Key] = result;
            return result;
        }
    }

    private sealed record UnlockPrerequisite(bool IsEvent, string Id, PathState? State, IReadOnlyList<string> Dimensions)
    {
        public string Key => $"{IsEvent}:{Id}:{string.Join(';', Dimensions.Select(id => $"{id}={string.Join(',', State!.GetValues(id))}"))}";
    }

    private static IEnumerable<UnlockPrerequisite> GetPrerequisites(RequirementExplanation requirementExplanation, TrackerInstance instance)
    {
        if (requirementExplanation.Terms.Count > 0)
        {
            foreach (var child in requirementExplanation.Terms)
                foreach (var requiredSource in GetPrerequisites(child, instance)) yield return requiredSource;
            yield break;
        }
        var reference = requirementExplanation.Expression as StateReferenceExpression;
        foreach (var id in requirementExplanation.UsedEvents)
            yield return new UnlockPrerequisite(true, id, reference is null ? null : requirementExplanation.ResultState, reference?.Dimensions ?? []);
        if (reference is null) yield break;
        foreach (var id in requirementExplanation.UsedLocations)
        {
            var dimensions = instance.LocationPool[id].GetSourceDimensions(reference);
            if (dimensions.Count > 0) yield return new UnlockPrerequisite(false, id, requirementExplanation.ResultState, dimensions);
        }
    }

    private static (IReadOnlyList<UnlockPathStep> Path, RequirementExplanation Requirement)? FindUnlockPath(
        CompiledWorld world,
        ReachabilityResult reachability,
        EntranceRandoArea targetArea,
        LogicExpression targetRequirement,
        IReadOnlyList<UnlockPrerequisite> excludedPrerequisites)
    {
        var evaluator = new RuntimeExpressionEvaluator(
            reachability.Instance!.ItemPool,
            reachability.ReachedEvents.Except(excludedPrerequisites.Where(x => x.IsEvent && x.State is null).Select(x => x.Id)).ToHashSet(StringComparer.Ordinal),
            reachability.Instance,
            FilterStates(reachability.LocationStates, false),
            FilterStates(reachability.EventStates, true));
        var remainingDepth = MinimumRemainingDepths();
        var queue = new PriorityQueue<SearchNode, (int EstimatedDepth, int Depth)>();
        var bestDepth = new Dictionary<SearchKey, int>();

        foreach (var area in world.Areas.Values.Where(x => x.IsRoot))
        {
            if (!remainingDepth.TryGetValue(area.ID, out var distance)) continue;
            var states = RuntimeStateOperations.InitialStates(world, area);
            foreach (var state in states)
            {
                Enqueue(new SearchNode(area, state, [], 0), distance);
            }
        }

        var explored = 0;
        while (queue.TryDequeue(out var current, out _))
        {
            if (++explored > MaximumExploredStates)
            {
                return null;
            }
            var key = new SearchKey(current.Area.ID, current.State);
            if (bestDepth.GetValueOrDefault(key, int.MaxValue) != current.Depth)
            {
                continue;
            }

            foreach (var local in FindStatesWithinArea(current))
            {
                if (ReferenceEquals(local.Area, targetArea))
                {
                    var targetExplanation = evaluator.Explain(targetRequirement, local.State);
                    if (targetExplanation is not null)
                    {
                        return (local.Path, targetExplanation);
                    }
                }

                foreach (var entrance in local.Area.Entrances)
                {
                    if (entrance.IsUnbound || entrance.TargetArea is null ||
                        !reachability.Instance!.ExitPool[entrance.ID].IsChecked() ||
                        !remainingDepth.TryGetValue(entrance.TargetArea.ID, out var distance))
                    {
                        continue;
                    }
                    var requirementExplanation = evaluator.Explain(entrance.Requirement, local.State);
                    if (requirementExplanation is null)
                    {
                        continue;
                    }
                    var nextState = RuntimeStateOperations.ApplyEffects(requirementExplanation.ResultState, entrance.StateEffects);
                    var step = new UnlockPathStep
                    {
                        Type = UnlockPathStepType.Entrance,
                        Id = entrance.ID,
                        SourceAreaId = local.Area.ID,
                        DestinationAreaId = entrance.TargetArea.ID,
                        Requirement = requirementExplanation,
                    };
                    Enqueue(new SearchNode(
                        entrance.TargetArea,
                        nextState,
                        [.. local.Path, step],
                        local.Depth + 1), distance);
                }
            }
        }
        return null;

        IReadOnlyDictionary<string, IReadOnlyCollection<PathState>> FilterStates(
            IReadOnlyDictionary<string, IReadOnlyCollection<PathState>> source, bool isEvent)
        {
            return source.ToDictionary(x => x.Key, x => Filter(x.Key, x.Value), StringComparer.Ordinal);

            IReadOnlyCollection<PathState> Filter(string id, IReadOnlyCollection<PathState> states)
            {
                foreach (var requiredSource in excludedPrerequisites.Where(x => x.IsEvent == isEvent && x.Id == id))
                {
                    if (requiredSource.State is null) return [];
                    states = states.SelectMany(state =>
                    {
                        var overlap = state.Intersect(requiredSource.State, requiredSource.Dimensions);
                        return overlap is null ? [state] : state.Except(overlap);
                    }).ToArray();
                }
                return states;
            }
        }

        IEnumerable<SearchNode> FindStatesWithinArea(SearchNode initial)
        {
            var pending = new Queue<SearchNode>();
            var seen = new HashSet<PathState>();
            pending.Enqueue(initial);
            while (pending.TryDequeue(out var current))
            {
                if (!seen.Add(current.State)) continue;

                var expanded = current.State;
                foreach (var expansion in current.Area.StateExpansions)
                {
                    expanded = RuntimeStateOperations.ExpandAreaState(expansion, expanded, evaluator);
                }
                if (!expanded.Equals(current.State))
                {
                    pending.Enqueue(current with { State = expanded });
                }

                yield return current;
                foreach (var transition in current.Area.StateTransitions)
                {
                    var requirementExplanation = evaluator.Explain(transition.Requirement, current.State);
                    if (requirementExplanation is null) continue;
                    var nextState = RuntimeStateOperations.ApplyEffects(requirementExplanation.ResultState, transition.StateEffects);
                    if (nextState.Equals(current.State)) continue;
                    var step = new UnlockPathStep
                    {
                        Type = UnlockPathStepType.StateTransition,
                        Id = transition.ID,
                        SourceAreaId = current.Area.ID,
                        DestinationAreaId = current.Area.ID,
                        Requirement = requirementExplanation,
                    };
                    pending.Enqueue(current with
                    {
                        State = nextState,
                        Path = [.. current.Path, step],
                    });
                }
            }
        }

        void Enqueue(SearchNode node, int distance)
        {
            var key = new SearchKey(node.Area.ID, node.State);
            if (bestDepth.TryGetValue(key, out var existing) && existing <= node.Depth)
            {
                return;
            }
            bestDepth[key] = node.Depth;
            queue.Enqueue(node, (node.Depth + distance, node.Depth));
        }

        Dictionary<string, int> MinimumRemainingDepths()
        {
            var incoming = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var area in world.Areas.Values)
            {
                foreach (var entrance in area.Entrances)
                {
                    if (entrance.IsUnbound || entrance.TargetArea is null ||
                        !reachability.Instance!.ExitPool[entrance.ID].IsChecked())
                    {
                        continue;
                    }
                    if (!incoming.TryGetValue(entrance.TargetArea.ID, out var sources))
                    {
                        incoming[entrance.TargetArea.ID] = sources = [];
                    }
                    sources.Add(area.ID);
                }
            }
            var result = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [targetArea.ID] = 0,
            };
            var pending = new Queue<string>();
            pending.Enqueue(targetArea.ID);
            while (pending.TryDequeue(out var areaId))
            {
                if (!incoming.TryGetValue(areaId, out var sources)) continue;
                foreach (var source in sources)
                {
                    if (result.TryAdd(source, result[areaId] + 1)) pending.Enqueue(source);
                }
            }
            return result;
        }
    }

    private readonly record struct SearchKey(string AreaId, PathState State);
    private sealed record SearchNode(
        EntranceRandoArea Area,
        PathState State,
        IReadOnlyList<UnlockPathStep> Path,
        int Depth);
}
