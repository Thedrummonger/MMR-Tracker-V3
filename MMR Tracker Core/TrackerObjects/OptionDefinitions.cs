using System.Text.Json.Serialization;

namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>A typed setting or seed-fact value, separate from the field's editor definition.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(BooleanOptionValue), "boolean")]
[JsonDerivedType(typeof(NumberOptionValue), "number")]
[JsonDerivedType(typeof(ChoiceOptionValue), "choice")]
[JsonDerivedType(typeof(SetOptionValue), "set")]
public abstract record OptionValue
{
    [JsonIgnore]
    public OptionValue EmptyValue => this switch
    {
        NumberOptionValue => new NumberOptionValue(0),
        ChoiceOptionValue => new ChoiceOptionValue(string.Empty),
        SetOptionValue => new SetOptionValue(),
        _ => new BooleanOptionValue(false),
    };
}

public sealed record BooleanOptionValue(bool Value) : OptionValue;

public sealed record NumberOptionValue(long Value) : OptionValue;

public sealed record ChoiceOptionValue(string Value) : OptionValue;

public enum SetSelectionMode
{
    None,
    All,
    Specific,
    Random,
    RandomMixed,
}

/// <summary>
/// Preserves the difference between a specifically selected set and a request for a
/// randomized set. Set and Unset constrain RandomMixed without pretending it is resolved.
/// </summary>
public sealed record SetOptionValue : OptionValue
{
    public SetSelectionMode Mode { get; init; }
    public IReadOnlyList<string> Values { get; init; } = [];
    public IReadOnlyList<string> Set { get; init; } = [];
    public IReadOnlyList<string> Unset { get; init; } = [];

    public SetOptionValue WithChoice(string Choice, bool? Selected, IEnumerable<string> AllChoices)
    {
        var Selection = (Mode == SetSelectionMode.All ? AllChoices : Values).ToHashSet(StringComparer.Ordinal);
        if (Selected ?? !Selection.Contains(Choice)) Selection.Add(Choice);
        else Selection.Remove(Choice);
        return new SetOptionValue
        {
            Mode = Selection.Count == 0 ? SetSelectionMode.None : SetSelectionMode.Specific,
            Values = Selection.Order(StringComparer.Ordinal).ToArray(),
        };
    }

    public SetOptionValue WithRandomChoice(string Choice, bool? Included) => this with
    {
        Set = Set.Where(x => x != Choice).Concat(Included == true ? [Choice] : []).ToArray(),
        Unset = Unset.Where(x => x != Choice).Concat(Included == false ? [Choice] : []).ToArray(),
    };
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(BooleanOptionDefinition), "boolean")]
[JsonDerivedType(typeof(NumberOptionDefinition), "number")]
[JsonDerivedType(typeof(ChoiceOptionDefinition), "choice")]
[JsonDerivedType(typeof(SetOptionDefinition), "set")]
public abstract record OptionDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? Category { get; init; }
    public int Order { get; init; }
    public LogicExpression ActiveWhen { get; init; } = LogicExpression.True;
    [JsonIgnore]
    public abstract OptionValue DefaultValue { get; }
}

public sealed record BooleanOptionDefinition : OptionDefinition
{
    public bool Default { get; init; }
    [JsonIgnore]
    public override OptionValue DefaultValue => new BooleanOptionValue(Default);
}

/// <summary>A boolean technique toggle, listed in the dedicated trick editor rather than general options.</summary>
public sealed record TrickDefinition : OptionDefinition
{
    public bool Default { get; init; }
    [JsonIgnore]
    public override OptionValue DefaultValue => new BooleanOptionValue(Default);
}

public sealed record NumberOptionDefinition : OptionDefinition
{
    public long Default { get; init; }
    public long Minimum { get; init; } = long.MinValue;
    public long Maximum { get; init; } = long.MaxValue;
    public IntegerExpression? MinimumExpression { get; init; }
    public IntegerExpression? MaximumExpression { get; init; }
    [JsonIgnore]
    public override OptionValue DefaultValue => new NumberOptionValue(Default);
}

/// <summary>One named value in a choice or set option.</summary>
public sealed record ChoiceDefinition
{
    public string Value { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public LogicExpression ActiveWhen { get; init; } = LogicExpression.True;
}

public sealed record ChoiceOptionDefinition : OptionDefinition
{
    public string Default { get; init; } = string.Empty;
    public IReadOnlyList<ChoiceDefinition> Choices { get; init; } = [];
    [JsonIgnore]
    public override OptionValue DefaultValue => new ChoiceOptionValue(Default);
}

public sealed record SetOptionDefinition : OptionDefinition
{
    public SetOptionValue Default { get; init; } = new();
    public IReadOnlyList<ChoiceDefinition> Choices { get; init; } = [];
    [JsonIgnore]
    public override OptionValue DefaultValue => Default;
}

/// <summary>
/// A declarative normalization rule. Rules are repeatedly applied until the option
/// snapshot reaches a fixed point, matching systems whose valid settings depend on
/// other settings.
/// </summary>
public sealed record OptionNormalizationRule
{
    public string Id { get; init; } = string.Empty;
    public LogicExpression When { get; init; } = LogicExpression.True;
    public IReadOnlyDictionary<string, OptionValue> Assign { get; init; } =
        new Dictionary<string, OptionValue>();
}

/// <summary>Requested option and trick values keyed by ID; compilation fills defaults and normalizes them.</summary>
public sealed record LogicConfiguration
{
    public IReadOnlyDictionary<string, OptionValue> Values { get; init; } =
        new Dictionary<string, OptionValue>();
}

public enum FactProvenance
{
    Deterministic,
    SpoilerLog,
    NetworkSlotData,
    Manual,
}

/// <summary>An exact seed value and its origin, such as a price supplied by a spoiler or slot data.</summary>
public sealed record ResolvedFact
{
    public OptionValue Value { get; init; } = new BooleanOptionValue(false);
    public FactProvenance Provenance { get; init; } = FactProvenance.Manual;
}

/// <summary>
/// Seed values and placements supplied by the pack, an import, or the user.
/// </summary>
public sealed record ResolvedSeedFacts
{
    /// <summary>Exact named values used while compiling requirements, such as generated prices.</summary>
    public IReadOnlyDictionary<string, ResolvedFact> Values { get; init; } =
        new Dictionary<string, ResolvedFact>();

    public OptionValue GetValue(string Id, OptionValue EmptyValue) => Values.GetValueOrDefault(Id)?.Value ?? EmptyValue;

    public ResolvedSeedFacts WithDefaults(IEnumerable<ResolvedFactDefinition> Definitions)
    {
        var Values = this.Values.ToDictionary();
        foreach (var Definition in Definitions)
            Values[Definition.Id] = Values.TryGetValue(Definition.Id, out var Fact)
                ? Fact with { Value = Fact.Value ?? Definition.EmptyValue }
                : new ResolvedFact { Value = Definition.DefaultValue, Provenance = FactProvenance.Deterministic };
        return this with { Values = Values };
    }
    /// <summary>Source exit ID to target area ID; applied through the native entrance system.</summary>
    public IReadOnlyDictionary<string, string> EntranceBindings { get; init; } =
        new Dictionary<string, string>();
    /// <summary>
    /// Optional identity of the destination entrance used by each binding. The graph
    /// only needs <see cref="EntranceBindings"/>' target area, but trackers retain
    /// this value so distinct ways of entering the same region remain distinguishable.
    /// </summary>
    public IReadOnlyDictionary<string, string> EntranceDestinationIds { get; init; } =
        new Dictionary<string, string>();
    /// <summary>Imported rewards and recipients, attached to location objects when the instance is built.</summary>
    [JsonPropertyName("locationItems")]
    public IReadOnlyDictionary<string, LocationPlacementReference> LocationPlacements { get; init; } =
        new Dictionary<string, LocationPlacementReference>();
    /// <summary>Hint text supplied by a spoiler or another seed-data adapter.</summary>
    public IReadOnlyDictionary<string, string> HintTexts { get; init; } =
        new Dictionary<string, string>();
    /// <summary>
    /// Hint ID to location/item claims. Checking a hint can mark matching known placements.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> HintedLocationItems { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>();
}

public enum ResolvedFactValueKind
{
    Boolean,
    Number,
    Choice,
}

/// <summary>
/// A seed field's initial value and editor description. Imports and edits replace its value.
/// </summary>
public sealed record ResolvedFactDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    /// <summary>Optional label in check rows. Null uses Name; empty hides the summary while keeping the editor.</summary>
    public string? SummaryName { get; init; }
    public string? Description { get; init; }
    public string? Category { get; init; }
    public int Order { get; init; }
    public ResolvedFactValueKind ValueKind { get; init; }
    public OptionValue? Default { get; init; }
    [JsonIgnore]
    public OptionValue EmptyValue => ValueKind switch
    {
        ResolvedFactValueKind.Number => new NumberOptionValue(0),
        ResolvedFactValueKind.Choice => new ChoiceOptionValue(string.Empty),
        _ => new BooleanOptionValue(false),
    };
    [JsonIgnore]
    public OptionValue DefaultValue => Default ?? EmptyValue;
    public long Minimum { get; init; } = long.MinValue;
    public long Maximum { get; init; } = long.MaxValue;
    public IReadOnlyList<ChoiceDefinition> Choices { get; init; } = [];

    public string FormatValue(OptionValue? Value) => (Value ?? EmptyValue) switch
    {
        BooleanOptionValue Boolean => Boolean.Value ? "True" : "False",
        NumberOptionValue Number => Number.Value.ToString(),
        ChoiceOptionValue Choice => Choices.FirstOrDefault(x => x.Value == Choice.Value)?.Name ?? Choice.Value,
        _ => string.Empty,
    };

    public string? GetValueError(OptionValue Value)
    {
        if (Value == EmptyValue) return null;
        if (ValueKind == ResolvedFactValueKind.Number && Value is NumberOptionValue Number)
            return Number.Value >= Minimum && Number.Value <= Maximum
                ? null : $"{Name} must be between {Minimum} and {Maximum}.";
        if (ValueKind == ResolvedFactValueKind.Boolean && Value is BooleanOptionValue) return null;
        if (ValueKind == ResolvedFactValueKind.Choice && Value is ChoiceOptionValue Choice &&
            Choices.Any(x => x.Value == Choice.Value)) return null;
        return $"The supplied value is not valid for seed fact '{Id}'.";
    }
}
