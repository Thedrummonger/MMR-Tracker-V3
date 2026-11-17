using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

internal sealed class RuntimeExpressionEvaluator(
    IReadOnlyDictionary<string, ItemObject> ItemPool,
    IReadOnlySet<string> events,
    TrackerInstance? instance = null,
    IReadOnlyDictionary<string, IReadOnlyCollection<PathState>>? locationStates = null,
    IReadOnlyDictionary<string, IReadOnlyCollection<PathState>>? eventStates = null)
{
    private readonly Dictionary<LogicExpression, bool> statefulCache =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<LogicExpression, bool> pathIndependentCache =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<LogicExpression, bool> pathIndependence =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Tests whether a requirement can be met in the supplied state. Requirements
    /// joined by AND must hold for the same combination of state values.
    /// </summary>
    public bool Evaluate(LogicExpression expression, PathState state)
    {
        if (ContainsState(expression))
        {
            return EnumerateDesired(expression, state, true).Any();
        }
        if (IsPathIndependent(expression) && pathIndependentCache.TryGetValue(expression, out var cached))
        {
            return cached;
        }

        var result = EvaluateNonState(expression, state);
        if (IsPathIndependent(expression))
        {
            pathIndependentCache[expression] = result;
        }
        return result;
    }

    public void InventoryChanged() => pathIndependentCache.Clear();

    /// <summary>
    /// Returns the successful branch and compatible path state used to satisfy a
    /// requirement, using the same rules as normal logic calculation.
    /// </summary>
    public RequirementExplanation? Explain(LogicExpression expression, PathState state)
    {
        foreach (var compatible in EnumerateDesired(expression, state, true))
        {
            var requirementExplanation = ExplainDesired(expression, compatible, true);
            if (requirementExplanation is not null) return requirementExplanation;
        }
        return null;
    }

    /// <summary>
    /// Applies an entrance or transition requirement and returns the exact compatible
    /// states remaining after the requirement is met.
    /// </summary>
    public IReadOnlyList<PathState> Apply(LogicExpression expression, PathState state) =>
        ContainsState(expression)
            ? ApplyDesired(expression, state, true)
            : Result(Evaluate(expression, state), state);

    private IReadOnlyList<PathState> ApplyDesired(
        LogicExpression expression,
        PathState state,
        bool desired)
    {
        var states = new PathStateCollection();
        foreach (var refined in EnumerateDesired(expression, state, desired))
        {
            if (refined.Equals(state))
            {
                return [state];
            }
            states.TryAdd(refined, out _);
        }
        return states.ToArray();
    }

    private IEnumerable<PathState> EnumerateDesired(
        LogicExpression expression,
        PathState state,
        bool desired)
    {
        switch (expression)
        {
            case AllExpression all when desired:
                return EnumerateSequential(all.Terms, 0, state, true);
            case AllExpression all:
                return EnumerateAlternatives(all.Terms, state, false);
            case AnyExpression any when desired:
                return EnumerateAlternatives(any.Terms, state, true);
            case AnyExpression any:
                return EnumerateSequential(any.Terms, 0, state, false);
            case NotExpression not:
                return EnumerateDesired(not.Term, state, !desired);
            case StateExpression stateExpression:
                return ApplyState(stateExpression, state, desired);
            case StateConstraintExpression constraint:
                return ApplyConstraint(constraint, state, desired);
            case StateReferenceExpression reference:
                return ApplyReference(reference, state, desired);
            default:
                return Result(EvaluateNonState(expression, state) == desired, state);
        }
    }

    private IEnumerable<PathState> ApplyReference(StateReferenceExpression reference, PathState state, bool desired)
    {
        // Split only where a referenced result changes. No item combinations or full state products are generated.
        var parts = new List<PathState> { state };
        var splitStates = new HashSet<(PathState, IReadOnlyList<string>)>();
        if (reference.Reference is EventExpression referencedEvent)
        {
            foreach (var reached in eventStates?.GetValueOrDefault(referencedEvent.EventId) ?? [])
                Split(reached, reference.Dimensions);
        }
        else
        {
            foreach (var source in Sources(reference.Reference))
                foreach (var reached in locationStates?.GetValueOrDefault(source.ID) ?? [])
                    Split(reached, source.GetSourceDimensions(reference));
        }

        void Split(PathState reached, IReadOnlyList<string> dimensions)
        {
            if (dimensions.Count == 0 || !splitStates.Add((reached, dimensions))) return;
            var split = new List<PathState>();
            foreach (var part in parts)
            {
                var overlap = part.Intersect(reached, dimensions);
                if (overlap is null || overlap.Equals(part)) split.Add(part);
                else
                {
                    split.Add(overlap);
                    split.AddRange(part.Except(overlap));
                }
            }
            parts = split;
        }
        foreach (var part in parts)
        {
            var success = reference.Reference switch
            {
                ItemCountExpression item => ReferenceCount(item.ItemId, reference, part) >= item.Minimum,
                ItemGroupCountExpression group => CountGroup(group.ItemIds, group.Mode) >= group.Minimum,
                ItemGroupSumExpression sum => sum.Groups.Sum(x => CountGroup(x.ItemIds, x.Mode)) >= sum.Minimum,
                EventExpression worldEvent => instance?.ManualEvents.Contains(worldEvent.EventId) == true ||
                    Matches(eventStates?.GetValueOrDefault(worldEvent.EventId), reference.Dimensions, part),
                _ => false,
            };
            if (success == desired) yield return part;

            int CountGroup(IEnumerable<string> ids, ItemGroupCountMode mode) => ids.Sum(id =>
                mode == ItemGroupCountMode.DistinctItems ? Math.Min(1, ReferenceCount(id, reference, part)) : ReferenceCount(id, reference, part));
        }
    }

    private IEnumerable<CheckableLocation> Sources(LogicExpression expression)
    {
        IEnumerable<string> ids = expression switch
        {
            ItemCountExpression item => [item.ItemId],
            ItemGroupCountExpression group => group.ItemIds,
            ItemGroupSumExpression sum => sum.Groups.SelectMany(x => x.ItemIds),
            _ => [],
        };
        return ids.Distinct(StringComparer.Ordinal).SelectMany(ItemSources);
    }

    private IReadOnlyList<CheckableLocation> ItemSources(string itemId) => ItemPool.GetValueOrDefault(itemId)?.AquiredLocally ?? [];

    private int ReferenceCount(string itemId, StateReferenceExpression reference, PathState state) =>
        (ItemPool.GetValueOrDefault(itemId)?.GetAmountOutsideLocations() ?? 0) +
        ItemSources(itemId).Count(x => Matches(locationStates?.GetValueOrDefault(x.ID), x.GetSourceDimensions(reference), state));

    private static bool Matches(IEnumerable<PathState>? reached, IReadOnlyList<string> dimensions, PathState state) =>
        dimensions.Count == 0 || reached?.Any(x => state.Intersect(x, dimensions) is not null) == true;

    private IEnumerable<PathState> EnumerateSequential(
        IReadOnlyList<LogicExpression> terms,
        int index,
        PathState state,
        bool desired)
    {
        if (index >= terms.Count)
        {
            yield return state;
            yield break;
        }

        foreach (var refined in EnumerateDesired(terms[index], state, desired))
        {
            foreach (var final in EnumerateSequential(terms, index + 1, refined, desired))
            {
                yield return final;
            }
        }
    }

    private IEnumerable<PathState> EnumerateAlternatives(
        IEnumerable<LogicExpression> terms,
        PathState state,
        bool desired)
    {
        var yielded = new HashSet<PathState>();
        foreach (var term in terms)
        {
            foreach (var refined in EnumerateDesired(term, state, desired))
            {
                if (!yielded.Add(refined))
                {
                    continue;
                }
                yield return refined;
                if (refined.Equals(state))
                {
                    yield break;
                }
            }
        }
    }

    private RequirementExplanation? ExplainDesired(
        LogicExpression expression,
        PathState state,
        bool desired)
    {
        switch (expression)
        {
            case AllExpression all when desired:
                return ExplainSequential(expression, all.Terms, state, true);
            case AllExpression all:
                return ExplainAlternative(expression, all.Terms, state, false);
            case AnyExpression any when desired:
                return ExplainAlternative(expression, any.Terms, state, true);
            case AnyExpression any:
                return ExplainSequential(expression, any.Terms, state, false);
            case NotExpression not:
            {
                var child = ExplainDesired(not.Term, state, !desired);
                return child is null ? null : CombineRequirementExplanations(expression, desired, child.ResultState, [child]);
            }
            default:
            {
                var result = EnumerateDesired(expression, state, desired).FirstOrDefault();
                if (result is null)
                {
                    return null;
                }
                return ExplainSingleRequirement(expression, desired, result);
            }
        }
    }

    private RequirementExplanation? ExplainSequential(
        LogicExpression expression,
        IReadOnlyList<LogicExpression> terms,
        PathState state,
        bool desired)
    {
        return Find(0, state, []);

        RequirementExplanation? Find(int index, PathState current, List<RequirementExplanation> requirementExplanations)
        {
            if (index == terms.Count) return CombineRequirementExplanations(expression, desired, current, requirementExplanations);
            foreach (var compatible in EnumerateDesired(terms[index], current, desired))
            {
                var requirementExplanation = ExplainDesired(terms[index], compatible, desired);
                if (requirementExplanation is null) continue;
                var result = Find(index + 1, requirementExplanation.ResultState, [.. requirementExplanations, requirementExplanation]);
                if (result is not null) return result;
            }
            return null;
        }
    }

    private RequirementExplanation? ExplainAlternative(
        LogicExpression expression,
        IEnumerable<LogicExpression> terms,
        PathState state,
        bool desired)
    {
        foreach (var term in terms)
        {
            var requirementExplanation = ExplainDesired(term, state, desired);
            if (requirementExplanation is not null)
            {
                return CombineRequirementExplanations(expression, desired, requirementExplanation.ResultState, [requirementExplanation]);
            }
        }
        return null;
    }

    private RequirementExplanation ExplainSingleRequirement(
        LogicExpression expression,
        bool desired,
        PathState result)
    {
        var reference = expression as StateReferenceExpression;
        var leaf = reference?.Reference ?? expression;
        var items = desired ? UsedItems(leaf, reference, result) : new Dictionary<string, int>();
        var usedEvents = desired && leaf is EventExpression worldEvent
            ? new HashSet<string>([worldEvent.EventId], StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var usedLocations = new HashSet<string>(StringComparer.Ordinal);
        if (desired)
        {
            if (leaf is CheckedLocationCountExpression locations)
                usedLocations.UnionWith(CheckedLocations(locations).Take(locations.Minimum));
            foreach (var item in items)
            {
                var needed = item.Value - (ItemPool.GetValueOrDefault(item.Key)?.GetAmountOutsideLocations() ?? 0);
                foreach (var source in ItemSources(item.Key))
                {
                    if (needed <= 0) break;
                    var dimensions = reference is null ? [] : source.GetSourceDimensions(reference);
                    if (!Matches(locationStates?.GetValueOrDefault(source.ID), dimensions, result)) continue;
                    usedLocations.Add(source.ID);
                    needed--;
                }
            }
        }
        return new RequirementExplanation
        {
            Expression = expression,
            ExpectedValue = desired,
            ResultState = result,
            UsedItems = items,
            UsedEvents = usedEvents,
            UsedLocations = usedLocations,
        };
    }

    private static RequirementExplanation CombineRequirementExplanations(
        LogicExpression expression,
        bool desired,
        PathState result,
        IReadOnlyList<RequirementExplanation> terms)
    {
        var items = new Dictionary<string, int>(StringComparer.Ordinal);
        var events = new HashSet<string>(StringComparer.Ordinal);
        var locations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var term in terms)
        {
            foreach (var item in term.UsedItems)
                items[item.Key] = Math.Max(items.GetValueOrDefault(item.Key), item.Value);
            events.UnionWith(term.UsedEvents);
            locations.UnionWith(term.UsedLocations);
        }
        return new RequirementExplanation
        {
            Expression = expression,
            ExpectedValue = desired,
            ResultState = result,
            Terms = terms,
            UsedItems = items,
            UsedEvents = events,
            UsedLocations = locations,
        };
    }

    private Dictionary<string, int> UsedItems(LogicExpression expression, StateReferenceExpression? reference, PathState state)
    {
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        switch (expression)
        {
            case ItemCountExpression item:
                used[item.ItemId] = item.Minimum;
                break;
            case ItemGroupCountExpression group:
                AddGroup(group.ItemIds, group.Minimum, group.Mode);
                break;
            case ItemGroupSumExpression sum:
            {
                var remaining = sum.Minimum;
                foreach (var group in sum.Groups)
                {
                    remaining -= AddGroup(group.ItemIds, remaining, group.Mode);
                    if (remaining <= 0) break;
                }
                break;
            }
        }
        return used;

        int AddGroup(IEnumerable<string> itemIds, int needed, ItemGroupCountMode mode)
        {
            var contributed = 0;
            foreach (var itemId in itemIds)
            {
                var available = reference is null ? (ItemPool.GetValueOrDefault(itemId)?.GetTotalUsable() ?? 0) : ReferenceCount(itemId, reference, state);
                var amount = mode == ItemGroupCountMode.DistinctItems
                    ? Math.Min(available, 1)
                    : available;
                amount = Math.Min(amount, Math.Max(0, needed - contributed));
                if (amount <= 0) continue;
                used[itemId] = Math.Max(used.GetValueOrDefault(itemId), amount);
                contributed += amount;
                if (contributed >= needed) break;
            }
            return contributed;
        }
    }

    private bool ContainsState(LogicExpression expression)
    {
        if (statefulCache.TryGetValue(expression, out var result))
        {
            return result;
        }
        result = expression switch
        {
            StateExpression or StateConstraintExpression or StateReferenceExpression => true,
            AllExpression all => all.Terms.Any(ContainsState),
            AnyExpression any => any.Terms.Any(ContainsState),
            NotExpression not => ContainsState(not.Term),
            _ => false,
        };
        statefulCache[expression] = result;
        return result;
    }

    private bool EvaluateNonState(LogicExpression expression, PathState state) => expression switch
    {
        ConstantExpression constant => constant.Value,
        AllExpression all => all.Terms.All(x => Evaluate(x, state)),
        AnyExpression any => any.Terms.Any(x => Evaluate(x, state)),
        NotExpression not => !Evaluate(not.Term, state),
        ItemCountExpression item => ItemPool[item.ItemId].Useable(item.Minimum),
        LocationItemExpression placement => instance?.LocationPool.GetValueOrDefault(placement.LocationId)?.GetKnownItem()?.ID == placement.ItemId,
        CheckedLocationCountExpression locations => CheckedLocations(locations).Count() >= locations.Minimum,
        EntranceDestinationExpression entrance => instance?.ExitPool.GetValueOrDefault(entrance.EntranceId)?.GetKnownDestination()?.Entrance?.ID == entrance.DestinationId,
        EntranceAreaExpression entrance => instance?.ExitPool.GetValueOrDefault(entrance.EntranceId)?.GetKnownArea()?.ID == entrance.AreaId,
        ConfiguredItemCountExpression => throw new InvalidOperationException("A configured item requirement reached the runtime evaluator."),
        ItemGroupCountExpression group => EvaluateGroup(group),
        ItemGroupSumExpression sum => EvaluateGroupSum(sum),
        EventExpression worldEvent => events.Contains(worldEvent.EventId),
        StateExpression or StateConstraintExpression or StateReferenceExpression => throw new InvalidOperationException("A state requirement bypassed path-state refinement."),
        OptionExpression => throw new InvalidOperationException("An option expression reached the runtime evaluator."),
        FactExpression => throw new InvalidOperationException("A resolved-fact expression reached the runtime evaluator."),
        SymbolExpression => throw new InvalidOperationException("An unexpanded symbol reached the runtime evaluator."),
        ConfiguredItemGroupCountExpression => throw new InvalidOperationException("A configured item group reached the runtime evaluator."),
        ConfiguredCheckedLocationCountExpression => throw new InvalidOperationException("A configured checked location count reached the runtime evaluator."),
        _ => false,
    };

    private bool IsPathIndependent(LogicExpression expression)
    {
        if (pathIndependence.TryGetValue(expression, out var result))
        {
            return result;
        }
        result = expression switch
        {
            StateExpression or StateConstraintExpression or StateReferenceExpression or EventExpression => false,
            AllExpression all => all.Terms.All(IsPathIndependent),
            AnyExpression any => any.Terms.All(IsPathIndependent),
            NotExpression not => IsPathIndependent(not.Term),
            _ => true,
        };
        pathIndependence[expression] = result;
        return result;
    }

    private static IReadOnlyList<PathState> ApplyConstraint(
        StateConstraintExpression expression,
        PathState state,
        bool desired)
    {
        if (!desired)
        {
            return Restricted(state.Exclude(
                expression.DimensionId,
                [expression.RequiredValue, expression.UnknownValue]));
        }

        return state.ContainsValue(expression.DimensionId, expression.RequiredValue) ||
               state.ContainsValue(expression.DimensionId, expression.UnknownValue)
            ? [state.SetValue(expression.DimensionId, expression.RequiredValue)]
            : [];
    }

    private static IReadOnlyList<PathState> ApplyState(
        StateExpression expression,
        PathState state,
        bool desired)
    {
        if (!state.Values.ContainsKey(expression.DimensionId))
        {
            return [];
        }

        var positive = expression.Comparison is StateComparison.Equals or StateComparison.In;
        if (expression.Comparison is StateComparison.Equals or StateComparison.NotEquals &&
            expression.Values.Count != 1)
        {
            return [];
        }
        var include = desired == positive;
        return Restricted(include
            ? state.Restrict(expression.DimensionId, expression.Values)
            : state.Exclude(expression.DimensionId, expression.Values));
    }

    private static IReadOnlyList<PathState> Restricted(PathState? state) =>
        state is null ? [] : [state];

    private static IReadOnlyList<PathState> Result(bool value, PathState state) =>
        value ? [state] : [];

    private bool EvaluateGroup(ItemGroupCountExpression expression)
    {
        var amount = expression.Mode switch
        {
            ItemGroupCountMode.TotalCopies => expression.ItemIds.Sum(x => (ItemPool.GetValueOrDefault(x)?.GetTotalUsable() ?? 0)),
            ItemGroupCountMode.DistinctItems => expression.ItemIds.Count(x => (ItemPool.GetValueOrDefault(x)?.GetTotalUsable() ?? 0) > 0),
            _ => 0,
        };
        return amount >= expression.Minimum;
    }

    private IEnumerable<string> CheckedLocations(CheckedLocationCountExpression expression) =>
        expression.LocationIds.Where(id => instance?.LocationPool.GetValueOrDefault(id) is
            { Active: true, CheckState: CheckState.Checked });

    private bool EvaluateGroupSum(ItemGroupSumExpression expression)
    {
        var amount = expression.Groups.Sum(group => group.Mode switch
        {
            ItemGroupCountMode.TotalCopies => group.ItemIds.Sum(x => (ItemPool.GetValueOrDefault(x)?.GetTotalUsable() ?? 0)),
            ItemGroupCountMode.DistinctItems => group.ItemIds.Count(x => (ItemPool.GetValueOrDefault(x)?.GetTotalUsable() ?? 0) > 0),
            _ => 0,
        });
        return amount >= expression.Minimum;
    }
}
