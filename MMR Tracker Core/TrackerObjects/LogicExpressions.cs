using System.Text.Json.Serialization;

namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>
/// A serializable logic expression. Configuration expressions are removed by the
/// compiler; runtime expressions are evaluated by the reachability engine.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ConstantExpression), "constant")]
[JsonDerivedType(typeof(AllExpression), "all")]
[JsonDerivedType(typeof(AnyExpression), "any")]
[JsonDerivedType(typeof(NotExpression), "not")]
[JsonDerivedType(typeof(ItemCountExpression), "item")]
[JsonDerivedType(typeof(LocationItemExpression), "locationItem")]
[JsonDerivedType(typeof(CheckedLocationCountExpression), "checkedLocations")]
[JsonDerivedType(typeof(ConfiguredCheckedLocationCountExpression), "configuredCheckedLocations")]
[JsonDerivedType(typeof(EntranceDestinationExpression), "entranceDestination")]
[JsonDerivedType(typeof(EntranceAreaExpression), "entranceArea")]
[JsonDerivedType(typeof(ConfiguredItemCountExpression), "configuredItem")]
[JsonDerivedType(typeof(ItemGroupCountExpression), "itemGroup")]
[JsonDerivedType(typeof(ItemGroupSumExpression), "itemGroupSum")]
[JsonDerivedType(typeof(ConfiguredItemGroupCountExpression), "configuredItemGroup")]
[JsonDerivedType(typeof(EventExpression), "event")]
[JsonDerivedType(typeof(StateExpression), "state")]
[JsonDerivedType(typeof(StateConstraintExpression), "stateConstraint")]
[JsonDerivedType(typeof(StateReferenceExpression), "stateReference")]
[JsonDerivedType(typeof(OptionExpression), "option")]
[JsonDerivedType(typeof(FactExpression), "fact")]
[JsonDerivedType(typeof(PoolStateExpression), "poolState")]
[JsonDerivedType(typeof(SymbolExpression), "symbol")]
public abstract record LogicExpression
{
    public static readonly LogicExpression True = new ConstantExpression(true);
    public static readonly LogicExpression False = new ConstantExpression(false);
}

public sealed record ConstantExpression(bool Value) : LogicExpression;

/// <summary>All terms must succeed on a compatible path state; an empty list is true.</summary>
public sealed record AllExpression : LogicExpression
{
    public IReadOnlyList<LogicExpression> Terms { get; init; } = [];

    public AllExpression()
    {
    }

    public AllExpression(params LogicExpression[] terms)
    {
        Terms = terms;
    }
}

/// <summary>Any term may provide a successful path state; an empty list is false.</summary>
public sealed record AnyExpression : LogicExpression
{
    public IReadOnlyList<LogicExpression> Terms { get; init; } = [];

    public AnyExpression()
    {
    }

    public AnyExpression(params LogicExpression[] terms)
    {
        Terms = terms;
    }
}

public sealed record NotExpression(LogicExpression Term) : LogicExpression;

/// <summary>Tests usable inventory from local checks, starting copies, and incoming receipts.</summary>
public sealed record ItemCountExpression(string ItemId, int Minimum = 1) : LogicExpression;

/// <summary>Tests the known item assigned to a check, not whether that item has been collected.</summary>
public sealed record LocationItemExpression(string LocationId, string ItemId) : LogicExpression;

/// <summary>Counts explicitly checked locations, not available or marked locations.</summary>
public sealed record CheckedLocationCountExpression : LogicExpression
{
    public IReadOnlyList<string> LocationIds { get; init; } = [];
    public int Minimum { get; init; } = 1;
}

/// <summary>Compiles a numeric setting or fact into a fixed threshold for explicitly checked locations.</summary>
public sealed record ConfiguredCheckedLocationCountExpression : LogicExpression
{
    public IReadOnlyList<string> LocationIds { get; init; } = [];
    public IntegerExpression Minimum { get; init; } = new ConstantIntegerExpression(1);
}

/// <summary>Tests the known receiving entrance identity, not merely its area.</summary>
public sealed record EntranceDestinationExpression(string EntranceId, string DestinationId) : LogicExpression;
/// <summary>Tests the known target area of an exit.</summary>
public sealed record EntranceAreaExpression(string EntranceId, string AreaId) : LogicExpression;

/// <summary>
/// An item threshold selected from the active configuration during compilation.
/// </summary>
public sealed record ConfiguredItemCountExpression : LogicExpression
{
    public string ItemId { get; init; } = string.Empty;
    public IntegerExpression Minimum { get; init; } = new ConstantIntegerExpression(1);
}

public enum ItemGroupCountMode
{
    TotalCopies,
    DistinctItems,
}

/// <summary>Counts total copies or distinct owned identities across a list of items.</summary>
public sealed record ItemGroupCountExpression : LogicExpression
{
    public IReadOnlyList<string> ItemIds { get; init; } = [];
    public int Minimum { get; init; } = 1;
    public ItemGroupCountMode Mode { get; init; } = ItemGroupCountMode.TotalCopies;
}

/// <summary>
/// Adds the contribution from several groups before comparing it with a single
/// threshold. This covers rules which mix counted resources with distinct rewards.
/// </summary>
public sealed record ItemGroupSumExpression : LogicExpression
{
    public IReadOnlyList<ItemCountGroupDefinition> Groups { get; init; } = [];
    public int Minimum { get; init; } = 1;
}

/// <summary>One contribution to a grouped item count; EnabledWhen selects it in a configured group.</summary>
public sealed record ItemCountGroupDefinition
{
    public IReadOnlyList<string> ItemIds { get; init; } = [];
    public ItemGroupCountMode Mode { get; init; } = ItemGroupCountMode.TotalCopies;
    public LogicExpression EnabledWhen { get; init; } = LogicExpression.True;
}

/// <summary>
/// A group rule whose membership and threshold are selected while compiling the
/// active option snapshot. The runtime solver only receives an ItemGroupSumExpression.
/// </summary>
public sealed record ConfiguredItemGroupCountExpression : LogicExpression
{
    public IReadOnlyList<ItemCountGroupDefinition> Groups { get; init; } = [];
    public IntegerExpression Minimum { get; init; } = new ConstantIntegerExpression(1);
}

/// <summary>Tests a reached milestone. Required controls missing-ID diagnostics, not whether the event is needed.</summary>
public sealed record EventExpression(string EventId) : LogicExpression
{
    /// <summary>
    /// When false, an event with no logic entry is treated as unavailable.
    /// This supports source formats whose shared expressions deliberately mention
    /// events that only exist in another module or generated seed layout.
    /// </summary>
    public bool Required { get; init; } = true;
}

/// <summary>Retains the named dimensions when using an item source or event's successful states.</summary>
public sealed record StateReferenceExpression : LogicExpression
{
    public LogicExpression Reference { get; init; } = LogicExpression.True;
    public IReadOnlyList<string> Dimensions { get; init; } = [];
    /// <summary>Additional dimensions retained by unrandomized item sources, but not checked items.</summary>
    public IReadOnlyList<string> UnrandomizedDimensions { get; init; } = [];
}

public enum StateComparison
{
    Equals,
    NotEquals,
    In,
    NotIn,
}

/// <summary>
/// Tests compatible values of a path-state dimension such as age, time slice, form,
/// or a flag. A compact runtime state can contain several independently reachable
/// values for the dimension.
/// </summary>
public sealed record StateExpression : LogicExpression
{
    public string DimensionId { get; init; } = string.Empty;
    public StateComparison Comparison { get; init; } = StateComparison.Equals;
    public IReadOnlyList<string> Values { get; init; } = [];
}

/// <summary>
/// Refines an unknown path-state value and rejects a conflicting value. This is a
/// generic path constraint rather than a game-specific flag implementation.
/// </summary>
public sealed record StateConstraintExpression : LogicExpression
{
    public string DimensionId { get; init; } = string.Empty;
    public string UnknownValue { get; init; } = "unknown";
    public string RequiredValue { get; init; } = string.Empty;
}

public enum ValueComparison
{
    Equals,
    NotEquals,
    Contains,
    NotContains,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    /// <summary>
    /// True only when a set option has deterministically excluded a member. Random
    /// unresolved members return false rather than being mistaken for exclusions.
    /// </summary>
    DefinitelyExcludes,
}

/// <summary>
/// Compile-time test against a normalized requested option.
/// </summary>
public sealed record OptionExpression : LogicExpression
{
    public string OptionId { get; init; } = string.Empty;
    public ValueComparison Comparison { get; init; } = ValueComparison.Equals;
    public OptionValue Value { get; init; } = new BooleanOptionValue(true);
}

/// <summary>
/// Compile-time test against an exact, resolved seed fact.
/// </summary>
public sealed record FactExpression : LogicExpression
{
    public string FactId { get; init; } = string.Empty;
    public ValueComparison Comparison { get; init; } = ValueComparison.Equals;
    public OptionValue Value { get; init; } = new BooleanOptionValue(true);
}

/// <summary>
/// Compile-time test against the pool state owned by the tracker Item Pool editor.
/// This is intentionally not an option: game logic may branch on whether a known
/// check or entrance is randomized, but the setting itself lives in session state.
/// </summary>
public sealed record PoolStateExpression : LogicExpression
{
    public PoolEntityKind EntityKind { get; init; } = PoolEntityKind.Location;
    public IReadOnlyList<string> EntityIds { get; init; } = [];
    public PoolMatchMode Match { get; init; } = PoolMatchMode.Any;
}

public enum PoolEntityKind
{
    Location,
    Entrance,
}

public enum PoolMatchMode
{
    Any,
    All,
}

/// <summary>
/// Reference to a reusable pack expression. Symbols are expanded during compilation.
/// </summary>
public sealed record SymbolExpression(string SymbolId) : LogicExpression;

/// <summary>
/// Compile-time integer expression used for setting-dependent bounds and quantities.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ConstantIntegerExpression), "constant")]
[JsonDerivedType(typeof(OptionIntegerExpression), "option")]
[JsonDerivedType(typeof(FactIntegerExpression), "fact")]
[JsonDerivedType(typeof(AddIntegerExpression), "add")]
[JsonDerivedType(typeof(MinIntegerExpression), "min")]
[JsonDerivedType(typeof(MaxIntegerExpression), "max")]
[JsonDerivedType(typeof(ConditionalIntegerExpression), "conditional")]
public abstract record IntegerExpression;

public sealed record ConstantIntegerExpression(long Value) : IntegerExpression;

public sealed record OptionIntegerExpression(string OptionId) : IntegerExpression;

public sealed record FactIntegerExpression(string FactId) : IntegerExpression;

public sealed record AddIntegerExpression : IntegerExpression
{
    public IReadOnlyList<IntegerExpression> Terms { get; init; } = [];
}

public sealed record MinIntegerExpression : IntegerExpression
{
    public IReadOnlyList<IntegerExpression> Terms { get; init; } = [];
}

public sealed record MaxIntegerExpression : IntegerExpression
{
    public IReadOnlyList<IntegerExpression> Terms { get; init; } = [];
}

/// <summary>Selects one numeric branch at compilation; only the selected branch's value is evaluated.</summary>
public sealed record ConditionalIntegerExpression : IntegerExpression
{
    public LogicExpression When { get; init; } = LogicExpression.True;
    public IntegerExpression Then { get; init; } = new ConstantIntegerExpression(0);
    public IntegerExpression Otherwise { get; init; } = new ConstantIntegerExpression(0);
}
