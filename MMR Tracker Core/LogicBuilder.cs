using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Building;

/// <summary>Constructs ordinary pack expressions. No game rules or tracker state live here.</summary>
public static class LogicBuilder
{
    public static LogicExpression True => LogicExpression.True;
    public static LogicExpression False => LogicExpression.False;

    public static LogicExpression All(params LogicExpression[] terms) => All((IEnumerable<LogicExpression>)terms);
    public static LogicExpression All(IEnumerable<LogicExpression> terms)
    {
        var values = terms.SelectMany(x => x is AllExpression nested ? nested.Terms : [x]).ToArray();
        if (values.Any(x => x is ConstantExpression { Value: false })) return False;
        values = values.Where(x => x is not ConstantExpression { Value: true }).ToArray();
        return values.Length switch { 0 => True, 1 => values[0], _ => new AllExpression(values) };
    }

    public static LogicExpression Any(params LogicExpression[] terms) => Any((IEnumerable<LogicExpression>)terms);
    public static LogicExpression Any(IEnumerable<LogicExpression> terms)
    {
        var values = terms.SelectMany(x => x is AnyExpression nested ? nested.Terms : [x]).ToArray();
        if (values.Any(x => x is ConstantExpression { Value: true })) return True;
        values = values.Where(x => x is not ConstantExpression { Value: false }).ToArray();
        return values.Length switch { 0 => False, 1 => values[0], _ => new AnyExpression(values) };
    }

    public static NotExpression Not(LogicExpression term) => new(term);
    public static LogicExpression If(LogicExpression condition, LogicExpression whenTrue, LogicExpression whenFalse) =>
        Any(All(condition, whenTrue), All(Not(condition), whenFalse));
    public static ItemCountExpression Item(string id, int minimum = 1) => new(id, minimum);
    public static LocationItemExpression ItemAtLocation(string itemId, string locationId) => new(locationId, itemId);
    public static CheckedLocationCountExpression CheckedLocations(IEnumerable<string> locationIds, int minimum = 1) =>
        new() { LocationIds = locationIds.ToArray(), Minimum = minimum };
    public static ConfiguredCheckedLocationCountExpression CheckedLocations(IEnumerable<string> locationIds, IntegerExpression minimum) =>
        new() { LocationIds = locationIds.ToArray(), Minimum = minimum };
    public static EntranceDestinationExpression EntranceDestination(string entranceId, string destinationId) => new(entranceId, destinationId);
    public static EntranceAreaExpression AreaAtExit(string areaId, string entranceId) => new(entranceId, areaId);
    public static ConfiguredItemCountExpression Item(string id, IntegerExpression minimum) =>
        new() { ItemId = id, Minimum = minimum };
    public static EventExpression Event(string id, bool required = true) => new(id) { Required = required };
    public static SymbolExpression Symbol(string id) => new(id);
    public static StateReferenceExpression InState(LogicExpression reference, params string[] dimensions) =>
        new() { Reference = reference, Dimensions = dimensions };
    public static StateReferenceExpression InState(LogicExpression reference, bool unrandomizedOnly, params string[] dimensions) =>
        unrandomizedOnly ? new() { Reference = reference, UnrandomizedDimensions = dimensions } : InState(reference, dimensions);

    public static OptionExpression Option(string id, OptionValue value, ValueComparison comparison = ValueComparison.Equals) =>
        new() { OptionId = id, Value = value, Comparison = comparison };
    public static OptionExpression Option(string id, bool value = true) => Option(id, new BooleanOptionValue(value));
    public static OptionExpression Option(string id, string value) => Option(id, new ChoiceOptionValue(value));
    public static OptionExpression Option(string id, long value) => Option(id, new NumberOptionValue(value));
    public static OptionExpression Trick(string id) => Option(id);
    public static OptionExpression SetContains(string id, string value) =>
        Option(id, new ChoiceOptionValue(value), ValueComparison.Contains);
    public static FactExpression Fact(string id, OptionValue value, ValueComparison comparison = ValueComparison.Equals) =>
        new() { FactId = id, Value = value, Comparison = comparison };

    public static StateExpression State(string dimension, string value) =>
        new() { DimensionId = dimension, Values = [value] };
    public static StateExpression StateIn(string dimension, IEnumerable<string> values) =>
        new() { DimensionId = dimension, Comparison = StateComparison.In, Values = values.ToArray() };
    public static StateExpression StateIn(string dimension, params string[] values) => StateIn(dimension, (IEnumerable<string>)values);

    public static ConstantIntegerExpression Number(long value) => new(value);
    public static OptionIntegerExpression OptionNumber(string id) => new(id);
    public static FactIntegerExpression FactNumber(string id) => new(id);
    public static ConditionalIntegerExpression IfNumber(LogicExpression when, IntegerExpression then, IntegerExpression otherwise) =>
        new() { When = when, Then = then, Otherwise = otherwise };
}

/// <summary>Describes path-state operations in a pack; the existing solver executes them.</summary>
public static class StateBuilder
{
    public static StateDimensionDefinition Dimension(string id, string defaultValue, params string[] values) =>
        new() { Id = id, DefaultValue = defaultValue, Values = values };

    public static StateDimensionDefinition UnconstrainedValue(this StateDimensionDefinition dimension, string value) =>
        dimension with { UnconstrainedValue = value };

    public static IReadOnlyDictionary<string, string> Initial(params (string Dimension, string Value)[] values) =>
        values.ToDictionary(x => x.Dimension, x => x.Value, StringComparer.Ordinal);

    public static AreaStateExpansionDefinition Include(string dimension, params string[] values) =>
        new() { DimensionId = dimension, IncludedValues = values };

    /// <summary>Uses the dimension's declared order. Unlisted continuation requirements are true.</summary>
    public static AreaStateExpansionDefinition ExpandForward(string dimension,
        IReadOnlyDictionary<string, LogicExpression>? continueRequirements = null) => new()
        {
            DimensionId = dimension,
            ExpandForward = true,
            ContinueRequirements = continueRequirements ?? new Dictionary<string, LogicExpression>(),
        };

    public static AreaStateExpansionDefinition ContinueWhen(this AreaStateExpansionDefinition expansion,
        string value, LogicExpression requirement) => expansion with
        {
            ContinueRequirements = new Dictionary<string, LogicExpression>(expansion.ContinueRequirements, StringComparer.Ordinal)
                { [value] = requirement },
        };

    public static StateEffectDefinition Assign(string dimension, string value) =>
        new() { DimensionId = dimension, Value = value };
    public static StateTransitionDefinition Transition(string id, LogicExpression requirement,
        params StateEffectDefinition[] effects) =>
        new() { Id = id, Requirement = requirement, StateEffects = effects };

    public static StateTransitionDefinition EnabledWhen(this StateTransitionDefinition transition, LogicExpression value) =>
        transition with { EnabledWhen = value };
}
