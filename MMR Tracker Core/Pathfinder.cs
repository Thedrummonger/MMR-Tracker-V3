using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core;

/// <summary>
/// Controls a route query without introducing any game-specific concepts into the
/// graph runtime. An optional entrance allow-list lets a client hide topology that
/// the player has not discovered yet.
/// </summary>
public sealed record WorldPathfinderOptions
{
    public bool IncludeRedundantPaths { get; init; }
    public int MaximumPaths { get; init; } = 20;
    public int MaximumExploredStates { get; init; } = 100_000;
    public TimeSpan MaximumSearchTime { get; init; } = TimeSpan.FromSeconds(2);
    public IReadOnlySet<CompiledEntrance>? AllowedEntrances { get; init; }
}

public sealed class WorldPathStep
{
    internal WorldPathStep(CompiledEntrance entrance)
    {
        Entrance = entrance;
    }

    public EntranceRandoArea SourceArea => Entrance.Area;
    public CompiledEntrance Entrance { get; }
    public EntranceRandoArea DestinationArea => Entrance.TargetArea!;
}

public sealed class WorldPath
{
    internal WorldPath(EntranceRandoArea startArea, EntranceRandoArea destinationArea, IReadOnlyList<WorldPathStep> steps)
    {
        StartArea = startArea;
        DestinationArea = destinationArea;
        Steps = steps;
    }

    public EntranceRandoArea StartArea { get; }
    public EntranceRandoArea DestinationArea { get; }
    public IReadOnlyList<WorldPathStep> Steps { get; }
}

public sealed record WorldPathfinderResult
{
    public IReadOnlyList<WorldPath> Paths { get; init; } = [];
    public bool SearchLimitReached { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Finds routes through the same compiled entrances, requirements, state
/// transitions, and path states used by <see cref="LogicCalculation"/>.
/// </summary>
public sealed class Pathfinder
{
    public WorldPathfinderResult FindPaths(
        CompiledWorld world,
        ReachabilityResult reachability,
        string startAreaId,
        string destinationAreaId,
        WorldPathfinderOptions? options = null)
    {
        options ??= new WorldPathfinderOptions();
        if (!world.Areas.ContainsKey(startAreaId))
        {
            return Error($"The active world has no area '{startAreaId}'.");
        }
        if (!ReferenceEquals(world, reachability.World))
        {
            return Error("The supplied reachability result belongs to a different compiled world.");
        }
        if (!world.Areas.ContainsKey(destinationAreaId))
        {
            return Error($"The active world has no area '{destinationAreaId}'.");
        }
        return FindPaths(
            world,
            reachability,
            world.Areas[startAreaId],
            world.Areas[destinationAreaId],
            options);

        WorldPathfinderResult Error(string message) => new() { ErrorMessage = message };
    }

    public WorldPathfinderResult FindPaths(
        CompiledWorld world,
        ReachabilityResult reachability,
        EntranceRandoArea startArea,
        EntranceRandoArea destinationArea,
        WorldPathfinderOptions? options = null)
    {
        options ??= new WorldPathfinderOptions();
        if (!world.Areas.TryGetValue(startArea.ID, out var currentStart))
        {
            return Error($"The active world has no area '{startArea.ID}'.");
        }
        if (!world.Areas.TryGetValue(destinationArea.ID, out var currentDestination))
        {
            return Error($"The active world has no area '{destinationArea.ID}'.");
        }
        if (!ReferenceEquals(world, reachability.World))
        {
            return Error("The supplied reachability result belongs to a different compiled world.");
        }
        startArea = currentStart;
        destinationArea = currentDestination;
        var startAreaId = startArea.ID;
        var destinationAreaId = destinationArea.ID;
        if (!reachability.AreaStates.TryGetValue(startAreaId, out var startStates) || startStates.Count == 0)
        {
            return Error($"'{world.Areas[startAreaId].GetName()}' is not currently reachable.");
        }

        var maximumPaths = Math.Max(1, options.MaximumPaths);
        var maximumExploredStates = Math.Max(1, options.MaximumExploredStates);
        var allowedEntranceIds = options.AllowedEntrances?
            .Select(x => x.ID)
            .ToHashSet(StringComparer.Ordinal);
        var evaluator = new RuntimeExpressionEvaluator(
            reachability.Instance!.ItemPool,
            reachability.ReachedEvents,
            reachability.Instance,
            reachability.LocationStates,
            reachability.EventStates);
        // Each key is queued once; equal-depth routes only add predecessors.
        var records = new Dictionary<SearchKey, SearchRecord>();
        var queue = new PriorityQueue<SearchKey, (int EstimatedTotal, int Depth)>();
        var destinationKeys = new List<SearchKey>();
        var minimumRemainingDepth = BuildMinimumRemainingDepths();
        int? shortestDepth = null;
        var exploredStates = 0;
        var searchLimitReached = false;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        foreach (var state in startStates)
        {
            var key = new SearchKey(startAreaId, state);
            if (!records.TryAdd(key, new SearchRecord(startArea, state, 0)))
            {
                continue;
            }
            if (minimumRemainingDepth.TryGetValue(startAreaId, out var remainingDepth))
            {
                queue.Enqueue(key, (remainingDepth, 0));
            }
        }

        while (queue.TryDequeue(out var currentKey, out var priority))
        {
            var current = records[currentKey];
            if (!options.IncludeRedundantPaths && shortestDepth is not null &&
                priority.EstimatedTotal > shortestDepth)
            {
                break;
            }

            if (ReferenceEquals(current.Area, destinationArea))
            {
                shortestDepth ??= current.Depth;
                destinationKeys.Add(currentKey);
                continue;
            }

            if (exploredStates >= maximumExploredStates ||
                (options.MaximumSearchTime > TimeSpan.Zero && stopwatch.Elapsed >= options.MaximumSearchTime))
            {
                searchLimitReached = true;
                break;
            }
            exploredStates++;

            var area = current.Area;
            foreach (var departureState in GetTransitionClosure(area, current.State))
            {
                foreach (var entrance in area.Entrances)
                {
                    if (entrance.IsUnbound || entrance.TargetArea is null ||
                        (allowedEntranceIds is not null && !allowedEntranceIds.Contains(entrance.ID)))
                    {
                        continue;
                    }

                    foreach (var constrainedState in evaluator.Apply(entrance.Requirement, departureState))
                    {
                        var nextState = RuntimeStateOperations.ApplyEffects(constrainedState, entrance.StateEffects);
                        var nextKey = new SearchKey(entrance.TargetArea.ID, nextState);
                        if (!minimumRemainingDepth.TryGetValue(entrance.TargetArea.ID, out var remainingDepth))
                        {
                            continue;
                        }
                        var nextDepth = current.Depth + 1;
                        if (records.TryGetValue(nextKey, out var existing))
                        {
                            if (existing.Depth == nextDepth)
                            {
                                var predecessor = new SearchPredecessor(currentKey, entrance);
                                if (!existing.Predecessors.Contains(predecessor))
                                {
                                    existing.Predecessors.Add(predecessor);
                                }
                            }
                            continue;
                        }
                        var next = new SearchRecord(
                            entrance.TargetArea,
                            nextState,
                            nextDepth);
                        next.Predecessors.Add(new SearchPredecessor(currentKey, entrance));
                        records.Add(nextKey, next);
                        queue.Enqueue(nextKey, (nextDepth + remainingDepth, nextDepth));
                    }
                }
            }
        }

        var routes = BuildRoutes();

        return new WorldPathfinderResult
        {
            Paths = routes,
            SearchLimitReached = searchLimitReached,
        };

        IReadOnlyList<WorldPath> BuildRoutes()
        {
            var routes = new List<WorldPath>();
            var reversedEntrances = new List<CompiledEntrance>();
            foreach (var destinationKey in destinationKeys)
            {
                AddRoutes(destinationKey);
                if (routes.Count >= maximumPaths)
                {
                    break;
                }
            }
            return routes;

            void AddRoutes(SearchKey key)
            {
                if (routes.Count >= maximumPaths)
                {
                    return;
                }
                var record = records[key];
                if (record.Depth == 0)
                {
                    var steps = reversedEntrances
                        .AsEnumerable()
                        .Reverse()
                        .Select(x => new WorldPathStep(x))
                        .ToArray();
                    routes.Add(new WorldPath(startArea, destinationArea, steps));
                    return;
                }
                foreach (var predecessor in record.Predecessors)
                {
                    reversedEntrances.Add(predecessor.Entrance);
                    AddRoutes(predecessor.Key);
                    reversedEntrances.RemoveAt(reversedEntrances.Count - 1);
                    if (routes.Count >= maximumPaths)
                    {
                        return;
                    }
                }
            }
        }

        Dictionary<string, int> BuildMinimumRemainingDepths()
        {
            var incoming = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var area in world.Areas.Values)
            {
                foreach (var entrance in area.Entrances)
                {
                    if (entrance.IsUnbound || entrance.TargetArea is null ||
                        (allowedEntranceIds is not null && !allowedEntranceIds.Contains(entrance.ID)))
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

            var depths = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [destinationAreaId] = 0,
            };
            var pending = new Queue<string>();
            pending.Enqueue(destinationAreaId);
            while (pending.TryDequeue(out var areaId))
            {
                if (!incoming.TryGetValue(areaId, out var sources))
                {
                    continue;
                }
                foreach (var source in sources)
                {
                    if (depths.TryAdd(source, depths[areaId] + 1))
                    {
                        pending.Enqueue(source);
                    }
                }
            }
            return depths;
        }

        IReadOnlyList<PathState> GetTransitionClosure(EntranceRandoArea area, PathState initialState)
        {
            var found = new PathStateCollection([initialState]);
            var pending = new Queue<PathState>();
            pending.Enqueue(initialState);
            while (pending.TryDequeue(out var state))
            {
                if (!found.Contains(state))
                {
                    continue;
                }
                var expandedState = state;
                foreach (var expansion in area.StateExpansions)
                {
                    expandedState = RuntimeStateOperations.ExpandAreaState(
                        expansion,
                        expandedState,
                        evaluator);
                }
                if (!expandedState.Equals(state) && found.TryAdd(expandedState, out var compactedExpansion))
                {
                    pending.Enqueue(compactedExpansion);
                }
                foreach (var transition in area.StateTransitions)
                {
                    foreach (var constrainedState in evaluator.Apply(transition.Requirement, state))
                    {
                        var next = RuntimeStateOperations.ApplyEffects(constrainedState, transition.StateEffects);
                        if (found.TryAdd(next, out var compactedState))
                        {
                            pending.Enqueue(compactedState);
                        }
                    }
                }
            }

            return found.ToArray();
        }

        WorldPathfinderResult Error(string message) => new() { ErrorMessage = message };
    }

    private readonly record struct SearchKey(string AreaId, PathState State);

    private sealed class SearchRecord(EntranceRandoArea area, PathState state, int depth)
    {
        public EntranceRandoArea Area { get; } = area;
        public PathState State { get; } = state;
        public int Depth { get; } = depth;
        public List<SearchPredecessor> Predecessors { get; } = [];
    }

    private readonly record struct SearchPredecessor(SearchKey Key, CompiledEntrance Entrance);
}
