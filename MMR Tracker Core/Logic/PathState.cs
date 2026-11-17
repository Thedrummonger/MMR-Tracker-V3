using MMR_Tracker_Core.TrackerObjects;
using System.Collections.Immutable;

namespace MMR_Tracker_Core.Logic;

/// <summary>
/// The possible values of each state dimension along a path, such as age or time.
/// Every combination of the stored values is valid for this path.
/// </summary>
public sealed class PathState : IEquatable<PathState>
{
    private readonly ImmutableSortedDictionary<string, ImmutableSortedSet<string>> _values;
    private readonly string _signature;

    /// <summary>
    /// The possible values for every pack-defined dimension. Multiple values are a
    /// compact representation, not an approximation: states are only combined when
    /// all other dimensions are identical.
    /// </summary>
    public IReadOnlyDictionary<string, ImmutableSortedSet<string>> Values => _values;

    public PathState(IEnumerable<KeyValuePair<string, string>> values)
        : this(values.Select(x => new KeyValuePair<string, IEnumerable<string>>(x.Key, [x.Value])))
    {
    }

    private PathState(IEnumerable<KeyValuePair<string, IEnumerable<string>>> values)
    {
        _values = values.ToImmutableSortedDictionary(
            x => x.Key,
            x => x.Value.ToImmutableSortedSet(StringComparer.Ordinal),
            StringComparer.Ordinal);
        if (_values.Any(x => x.Value.Count == 0))
        {
            throw new ArgumentException("A path-state dimension must contain at least one value.", nameof(values));
        }

        _signature = string.Join('\u001f', _values.Select(x =>
            $"{x.Key}\u001e{string.Join('\u001d', x.Value)}"));
    }

    internal static PathState FromPossibleValues(
        IEnumerable<KeyValuePair<string, IEnumerable<string>>> values) => new(values);

    /// <summary>
    /// Gets the exact value of a dimension, or null when the state compactly
    /// represents more than one value.
    /// </summary>
    public string? GetValue(string dimensionId) =>
        _values.TryGetValue(dimensionId, out var values) && values.Count == 1
            ? values.Single()
            : null;

    public IReadOnlySet<string> GetValues(string dimensionId) =>
        _values.TryGetValue(dimensionId, out var values)
            ? values
            : ImmutableSortedSet<string>.Empty;

    public bool ContainsValue(string dimensionId, string value) =>
        _values.TryGetValue(dimensionId, out var values) && values.Contains(value);

    public PathState SetValue(string dimensionId, string value)
    {
        if (StringComparer.Ordinal.Equals(GetValue(dimensionId), value))
        {
            return this;
        }
        return WithValues(dimensionId, [value]);
    }

    public PathState SetValues(string dimensionId, IEnumerable<string> values)
    {
        var normalized = values.ToImmutableSortedSet(StringComparer.Ordinal);
        if (normalized.Count == 0)
        {
            throw new ArgumentException("A path-state dimension must contain at least one value.", nameof(values));
        }
        if (_values.TryGetValue(dimensionId, out var current) && current.SetEquals(normalized))
        {
            return this;
        }
        return WithValues(dimensionId, normalized);
    }

    public PathState? Restrict(string dimensionId, IEnumerable<string> allowedValues)
    {
        if (!_values.TryGetValue(dimensionId, out var current))
        {
            return null;
        }
        var restricted = current.Intersect(allowedValues, StringComparer.Ordinal).ToArray();
        if (restricted.Length == 0)
        {
            return null;
        }
        return restricted.Length == current.Count ? this : WithValues(dimensionId, restricted);
    }

    public PathState? Exclude(string dimensionId, IEnumerable<string> excludedValues)
    {
        if (!_values.TryGetValue(dimensionId, out var current))
        {
            return null;
        }
        var excluded = excludedValues.ToHashSet(StringComparer.Ordinal);
        var restricted = current.Where(x => !excluded.Contains(x)).ToArray();
        if (restricted.Length == 0)
        {
            return null;
        }
        return restricted.Length == current.Count ? this : WithValues(dimensionId, restricted);
    }

    internal PathState? Intersect(PathState other, IEnumerable<string> dimensions)
    {
        PathState? result = this;
        foreach (var dimension in dimensions)
        {
            result = result.Restrict(dimension, other.GetValues(dimension));
            if (result is null) return null;
        }
        return result;
    }

    // Removes the contained states without listing every individual combination of values.
    internal IEnumerable<PathState> Except(PathState contained)
    {
        var remaining = this;
        foreach (var pair in contained.Values)
        {
            var outside = remaining.Exclude(pair.Key, pair.Value);
            if (outside is not null) yield return outside;
            remaining = remaining.Restrict(pair.Key, pair.Value)!;
        }
    }

    /// <summary>
    /// Tests whether this state includes every combination of values in <paramref name="other"/>.
    /// </summary>
    internal bool ContainsAllStates(PathState other)
    {
        if (_values.Count != other._values.Count)
        {
            return false;
        }
        foreach (var pair in _values)
        {
            if (!other._values.TryGetValue(pair.Key, out var otherValues) ||
                !otherValues.IsSubsetOf(pair.Value))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Combines states that differ in only one dimension, without adding combinations
    /// of values that neither state allowed.
    /// </summary>
    internal bool TryMerge(PathState other, out PathState merged)
    {
        merged = this;
        if (_values.Count != other._values.Count)
        {
            return false;
        }

        string? differingDimension = null;
        foreach (var pair in _values)
        {
            if (!other._values.TryGetValue(pair.Key, out var otherValues))
            {
                return false;
            }
            if (pair.Value.SetEquals(otherValues))
            {
                continue;
            }
            if (differingDimension is not null)
            {
                return false;
            }
            differingDimension = pair.Key;
        }
        if (differingDimension is null)
        {
            return false;
        }

        merged = WithValues(
            differingDimension,
            _values[differingDimension].Union(other._values[differingDimension]));
        return true;
    }

    private PathState WithValues(string dimensionId, IEnumerable<string> values)
    {
        var replacement = _values.Select(x => new KeyValuePair<string, IEnumerable<string>>(
            x.Key,
            StringComparer.Ordinal.Equals(x.Key, dimensionId) ? values : x.Value));
        return new PathState(replacement);
    }

    public bool Equals(PathState? other) => other is not null && _signature == other._signature;
    public override bool Equals(object? obj) => obj is PathState other && Equals(other);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_signature);
    public override string ToString() => _signature;
}

/// <summary>
/// Stores possible path states, merging compatible states and removing those already covered.
/// </summary>
internal sealed class PathStateCollection : IReadOnlyCollection<PathState>
{
    private readonly HashSet<PathState> _states;

    public PathStateCollection()
    {
        _states = [];
    }

    public PathStateCollection(IEnumerable<PathState> states)
        : this()
    {
        foreach (var state in states)
        {
            TryAdd(state, out _);
        }
    }

    public int Count => _states.Count;
    public bool Contains(PathState state) => _states.Contains(state);

    public bool TryAdd(PathState candidate, out PathState compactedState)
    {
        compactedState = candidate;
        if (_states.TryGetValue(candidate, out var exactState))
        {
            compactedState = exactState;
            return false;
        }
        var containingState = _states.FirstOrDefault(x => x.ContainsAllStates(candidate));
        if (containingState is not null)
        {
            compactedState = containingState;
            return false;
        }

        RemoveCoveredStates(candidate);
        while (true)
        {
            PathState? adjacent = null;
            PathState? merged = null;
            foreach (var existing in _states)
            {
                if (candidate.TryMerge(existing, out var combined))
                {
                    adjacent = existing;
                    merged = combined;
                    break;
                }
            }
            if (adjacent is null)
            {
                break;
            }

            _states.Remove(adjacent);
            candidate = merged!;
            RemoveCoveredStates(candidate);
        }

        compactedState = candidate;
        return _states.Add(candidate);
    }

    public IReadOnlySet<PathState> ToReadOnlySet() => _states.ToHashSet();
    public IEnumerator<PathState> GetEnumerator() => _states.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    private void RemoveCoveredStates(PathState candidate)
    {
        foreach (var redundant in _states.Where(candidate.ContainsAllStates).ToArray())
        {
            _states.Remove(redundant);
        }
    }
}

internal static class RuntimeStateOperations
{
    public static IEnumerable<PathState> InitialStates(CompiledWorld World, EntranceRandoArea Area) =>
        Area.InitialStates.Count == 0 ? [CreateState(World)] : Area.InitialStates.Select(State => CreateState(World, State));

    private static PathState CreateState(CompiledWorld World, IReadOnlyDictionary<string, string>? Overrides = null)
    {
        var Values = World.StateDimensions.Values.ToDictionary(Dimension => Dimension.Id,
            Dimension => InitialValues(Dimension, Dimension.DefaultValue), StringComparer.Ordinal);
        if (Overrides is not null)
            foreach (var Entry in Overrides) Values[Entry.Key] = InitialValues(World.StateDimensions[Entry.Key], Entry.Value);
        return PathState.FromPossibleValues(Values);
    }

    private static IEnumerable<string> InitialValues(StateDimensionDefinition Dimension, string Value) =>
        Dimension.UnconstrainedValue is not null && Value == Dimension.UnconstrainedValue
            ? Dimension.Values.Where(Value => Value != Dimension.UnconstrainedValue) : [Value];

    public static PathState ExpandAreaState(
        CompiledAreaStateExpansion expansion,
        PathState state,
        RuntimeExpressionEvaluator evaluator)
    {
        var values = state.GetValues(expansion.DimensionId).ToHashSet(StringComparer.Ordinal);
        if (values.Count == 0) return state;
        values.UnionWith(expansion.IncludedValues);
        if (!expansion.ExpandForward) return state.SetValues(expansion.DimensionId, values);

        var canContinue = false;
        foreach (var value in expansion.OrderedValues)
        {
            if (values.Contains(value))
            {
                canContinue = true;
                continue;
            }
            if (!canContinue) continue;

            var requirement = expansion.ContinueRequirements.GetValueOrDefault(value)
                ?? LogicExpression.True;
            if (!evaluator.Evaluate(requirement, state.SetValues(expansion.DimensionId, values)))
            {
                canContinue = false;
                continue;
            }
            values.Add(value);
        }
        return state.SetValues(expansion.DimensionId, values);
    }

    public static PathState ApplyEffects(
        PathState state,
        IEnumerable<StateEffectDefinition> effects)
    {
        foreach (var effect in effects)
        {
            if (effect.Mode == StateEffectMode.Assign)
            {
                state = state.SetValue(effect.DimensionId, effect.Value);
            }
        }
        return state;
    }
}
