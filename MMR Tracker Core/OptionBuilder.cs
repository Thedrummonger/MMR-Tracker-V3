using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Building;

/// <summary>Fluent construction of the ordinary option records; no Build step is needed.</summary>
public static class OptionBuilder
{
    public static NumberOptionDefinition Number(string id, string name) => new() { Id = id, Name = name };
    public static BooleanOptionDefinition Boolean(string id, string name) => new() { Id = id, Name = name };
    public static TrickDefinition Trick(string id, string name) => new() { Id = id, Name = name };
    public static ChoiceOptionDefinition Choice(string id, string name, string defaultValue,
        IReadOnlyList<ChoiceDefinition> choices) => new() { Id = id, Name = name, Default = defaultValue, Choices = choices };
    public static ChoiceOptionDefinition Choice(string id, string name, string defaultValue, params ChoiceDefinition[] choices) =>
        Choice(id, name, defaultValue, (IReadOnlyList<ChoiceDefinition>)choices);
    public static SetOptionDefinition Set(string id, string name, IReadOnlyList<ChoiceDefinition> choices) =>
        new() { Id = id, Name = name, Choices = choices };
    public static SetOptionDefinition Set(string id, string name, params ChoiceDefinition[] choices) =>
        Set(id, name, (IReadOnlyList<ChoiceDefinition>)choices);
    public static ChoiceDefinition Value(string value, string name) => new() { Value = value, Name = name };

    // Each call returns a record copy. Common fields preserve the concrete option
    // type, so e.g. Category("Logic").Minimum(0) works in either order.
    public static T Description<T>(this T option, string? value) where T : OptionDefinition => option with { Description = value };
    public static T Category<T>(this T option, string? value) where T : OptionDefinition => option with { Category = value };
    public static T Order<T>(this T option, int value) where T : OptionDefinition => option with { Order = value };
    public static T ActiveWhen<T>(this T option, LogicExpression value) where T : OptionDefinition => option with { ActiveWhen = value };

    public static NumberOptionDefinition Default(this NumberOptionDefinition option, long value) => option with { Default = value };
    public static NumberOptionDefinition Minimum(this NumberOptionDefinition option, long value) => option with { Minimum = value };
    public static NumberOptionDefinition Maximum(this NumberOptionDefinition option, long value) => option with { Maximum = value };
    public static NumberOptionDefinition MinimumExpression(this NumberOptionDefinition option, IntegerExpression? value) => option with { MinimumExpression = value };
    public static NumberOptionDefinition MaximumExpression(this NumberOptionDefinition option, IntegerExpression? value) => option with { MaximumExpression = value };
    public static BooleanOptionDefinition Default(this BooleanOptionDefinition option, bool value) => option with { Default = value };
    public static TrickDefinition Default(this TrickDefinition trick, bool value) => trick with { Default = value };
    public static ChoiceOptionDefinition Default(this ChoiceOptionDefinition option, string value) => option with { Default = value };
    public static SetOptionDefinition Default(this SetOptionDefinition option, SetOptionValue value) => option with { Default = value };

    public static ChoiceDefinition Description(this ChoiceDefinition choice, string? value) => choice with { Description = value };
    public static ChoiceDefinition ActiveWhen(this ChoiceDefinition choice, LogicExpression value) => choice with { ActiveWhen = value };
}

/// <summary>Defaults and editors for seed facts.</summary>
public static class FactBuilder
{
    public static ResolvedFactDefinition Number(string id, string name) =>
        new() { Id = id, Name = name, ValueKind = ResolvedFactValueKind.Number };
    public static ResolvedFactDefinition Boolean(string id, string name) =>
        new() { Id = id, Name = name, ValueKind = ResolvedFactValueKind.Boolean };
    public static ResolvedFactDefinition Choice(string id, string name, IReadOnlyList<ChoiceDefinition> choices) =>
        new() { Id = id, Name = name, ValueKind = ResolvedFactValueKind.Choice, Choices = choices };

    public static ResolvedFactDefinition Description(this ResolvedFactDefinition fact, string? value) => fact with { Description = value };
    public static ResolvedFactDefinition Category(this ResolvedFactDefinition fact, string? value) => fact with { Category = value };
    public static ResolvedFactDefinition Order(this ResolvedFactDefinition fact, int value) => fact with { Order = value };
    public static ResolvedFactDefinition Default(this ResolvedFactDefinition fact, long value) => fact with { Default = new NumberOptionValue(value) };
    public static ResolvedFactDefinition Default(this ResolvedFactDefinition fact, bool value) => fact with { Default = new BooleanOptionValue(value) };
    public static ResolvedFactDefinition Default(this ResolvedFactDefinition fact, string value) => fact with { Default = new ChoiceOptionValue(value) };
    public static ResolvedFactDefinition Minimum(this ResolvedFactDefinition fact, long value) => fact with { Minimum = value };
    public static ResolvedFactDefinition Maximum(this ResolvedFactDefinition fact, long value) => fact with { Maximum = value };
}
