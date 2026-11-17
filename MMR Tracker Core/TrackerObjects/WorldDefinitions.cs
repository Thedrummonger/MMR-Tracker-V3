using System.Text.Json.Serialization;

namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>
/// The uncompiled game rules and defaults. Exporters create this pack; seed importers
/// supply the settings and placements for a particular playthrough separately.
/// </summary>
public sealed record LogicPackDefinition
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string Id { get; init; } = string.Empty;
    public string GameId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    /// <summary>Presentation order for area headings; does not change graph traversal.</summary>
    public IReadOnlyList<string> AreaOrder { get; init; } = [];
    /// <summary>The fragment included before any selected variants or overlays.</summary>
    public WorldFragmentDefinition BaseWorld { get; init; } = new();
    public IReadOnlyList<WorldVariantGroupDefinition> VariantGroups { get; init; } = [];
    public IReadOnlyList<WorldOverlayDefinition> Overlays { get; init; } = [];
    public IReadOnlyList<StateDimensionDefinition> StateDimensions { get; init; } = [];
    public IReadOnlyList<OptionDefinition> Options { get; init; } = [];
    public IReadOnlyList<TrickDefinition> Tricks { get; init; } = [];
    public IReadOnlyList<TrackerPresetDefinition> Presets { get; init; } = [];
    /// <summary>Initial seed values and their editor descriptions.</summary>
    public IReadOnlyList<ResolvedFactDefinition> ResolvedFactDefinitions { get; init; } = [];
    public IReadOnlyList<OptionNormalizationRule> OptionNormalizationRules { get; init; } = [];
    public IReadOnlyList<ObjectiveDefinition> Objectives { get; init; } = [];
    /// <summary>Named expressions expanded wherever a SymbolExpression refers to them.</summary>
    public IReadOnlyDictionary<string, LogicExpression> Symbols { get; init; } =
        new Dictionary<string, LogicExpression>();
    public IReadOnlyList<WorldTransformRule> TransformRules { get; init; } = [];
    public TrackerDefaultState DefaultTrackerState { get; init; } = new();
}

/// <summary>A named set of logic settings, facts, pool modes, and starting items applied together.</summary>
public sealed record TrackerPresetDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public LogicConfiguration Configuration { get; init; } = new();
    public IReadOnlyDictionary<string, OptionValue> Facts { get; init; } = new Dictionary<string, OptionValue>();
    public TrackerDefaultState TrackerState { get; init; } = new();
}

/// <summary>
/// The default tracker state supplied by a game pack. Pool membership and starting
/// inventory are tracker state, not logic options. Per-entity entries override the
/// corresponding game-wide defaults and are persisted independently in a session.
/// </summary>
public sealed record TrackerDefaultState
{
    public RandomizedState DefaultLocationPoolMode { get; init; } = RandomizedState.Randomized;
    public RandomizedState DefaultEntrancePoolMode { get; init; } = RandomizedState.Unrandomized;
    public IReadOnlyDictionary<string, RandomizedState> LocationPoolModes { get; init; } =
        new Dictionary<string, RandomizedState>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, RandomizedState> EntrancePoolModes { get; init; } =
        new Dictionary<string, RandomizedState>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, int> StartingItems { get; init; } =
        new Dictionary<string, int>(StringComparer.Ordinal);
}

/// <summary>Declares one item identity; collected counts and sources belong to the runtime ItemObject.</summary>
public sealed record ItemDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool ValidStartingItem { get; init; } = true;
    /// <summary>Maximum locally owned copies assignable in the item picker; -1 means unlimited.</summary>
    public int MaxAmountInWorld { get; init; } = -1;
    public HashSet<string> Tags { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> NetworkIds { get; init; } = new(StringComparer.Ordinal);
    public LogicExpression EnabledWhen { get; init; } = LogicExpression.True;
}

public enum LocationDefinitionKind
{
    Item,
    Hint,
}

/// <summary>An access rule and the seed facts offered alongside it in the tracker.</summary>
public abstract record LogicEntryDefinition
{
    public string Id { get; init; } = string.Empty;
    public LogicExpression Requirement { get; init; } = LogicExpression.True;
    public LogicExpression EnabledWhen { get; init; } = LogicExpression.True;
    /// <summary>Editor links to ResolvedFactDefinitions; these do not add requirements.</summary>
    public IReadOnlyList<string> FactIds { get; init; } = [];
}

/// <summary>One access route to a check or hint. Routes sharing an ID describe a single runtime check.</summary>
public sealed record LocationDefinition : LogicEntryDefinition
{
    public string Name { get; init; } = string.Empty;
    /// <summary>
    /// Stable presentation grouping used by tracker clients. This deliberately remains
    /// separate from the graph area containing its access rule.
    /// </summary>
    public string? DisplayArea { get; init; }
    public LocationDefinitionKind Kind { get; init; } = LocationDefinitionKind.Item;
    /// <summary>Item tag categories accepted by the assignment picker; empty allows any category.</summary>
    public HashSet<string> ValidItemTypes { get; init; } = new(StringComparer.Ordinal);
    /// <summary>
    /// The item found here in the unmodified game. This is display/reference data and
    /// is never treated as the seed placement unless the session explicitly selects
    /// an unrandomized pool mode.
    /// </summary>
    public string? OriginalItemId { get; init; }
    public HashSet<string> Tags { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> NetworkIds { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A game-independent completion condition. Adapters express final bosses, item hunts,
/// or other win conditions using the same expression language as world logic.
/// </summary>
public sealed record ObjectiveDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public LogicExpression Requirement { get; init; } = LogicExpression.True;
    public LogicExpression EnabledWhen { get; init; } = LogicExpression.True;
    public bool RequiredForCompletion { get; init; } = true;
}

/// <summary>A logical milestone reached automatically when its area and requirement are reachable.</summary>
public sealed record EventDefinition : LogicEntryDefinition;

public enum StateEffectMode
{
    Assign,
}

/// <summary>Assigns one path-state dimension after taking an entrance or an in-area transition.</summary>
public sealed record StateEffectDefinition
{
    public string DimensionId { get; init; } = string.Empty;
    public StateEffectMode Mode { get; init; } = StateEffectMode.Assign;
    public string Value { get; init; } = string.Empty;
}

/// <summary>A directed route out of its containing area. TargetAreaId is the vanilla destination.</summary>
public sealed record EntranceDefinition : LogicEntryDefinition
{
    public string Name { get; init; } = string.Empty;
    public string? DisplayArea { get; init; }
    public string? ReverseEntranceId { get; init; }
    public string? TargetAreaId { get; init; }
    /// <summary>
    /// Whether this entrance is structurally supported by the tracker's entrance
    /// pool editor. This is capability metadata, not the current pool state.
    /// </summary>
    public bool CanShuffle { get; init; }
    public IReadOnlyList<StateEffectDefinition> StateEffects { get; init; } = [];
    public HashSet<string> Tags { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>
/// An internal state transition such as waiting, changing a switch, advancing a cycle,
/// or changing a character mode.
/// </summary>
public sealed record StateTransitionDefinition : LogicEntryDefinition
{
    public IReadOnlyList<StateEffectDefinition> StateEffects { get; init; } = [];
}

/// <summary>
/// Compact area metadata describing how an ordered state dimension widens while the
/// player remains in the area. Starting at any already-reached value, later values
/// are added until a continuation requirement fails. A later independently reached
/// value starts another widening run. Missing requirements are unconditional.
/// </summary>
public sealed record AreaStateExpansionDefinition
{
    public string DimensionId { get; init; } = string.Empty;
    public IReadOnlyList<string> IncludedValues { get; init; } = [];
    public bool ExpandForward { get; init; }
    public IReadOnlyDictionary<string, LogicExpression> ContinueRequirements { get; init; } =
        new Dictionary<string, LogicExpression>(StringComparer.Ordinal);
}

/// <summary>A graph node containing checks, events, outgoing entrances, and local state changes.</summary>
public sealed record AreaDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsStart { get; init; }
    public LogicExpression EnabledWhen { get; init; } = LogicExpression.True;
    /// <summary>Alternative starting paths; omitted dimension values use their declared defaults.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> InitialStates { get; init; } = [];
    public IReadOnlyList<LocationDefinition> Locations { get; init; } = [];
    public IReadOnlyList<EventDefinition> Events { get; init; } = [];
    public IReadOnlyList<EntranceDefinition> Entrances { get; init; } = [];
    public IReadOnlyList<StateTransitionDefinition> StateTransitions { get; init; } = [];
    public IReadOnlyList<AreaStateExpansionDefinition> StateExpansions { get; init; } = [];
    public HashSet<string> Tags { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>The values a path can carry, in the order used by forward expansions.</summary>
public sealed record StateDimensionDefinition
{
    public string Id { get; init; } = string.Empty;
    public IReadOnlyList<string> Values { get; init; } = [];
    public string DefaultValue { get; init; } = string.Empty;
    /// <summary>
    /// An optional wildcard representing all other values of this dimension.
    /// The path can carry these possibilities together until logic narrows them down.
    /// </summary>
    public string? UnconstrainedValue { get; init; }
}

/// <summary>Items and areas supplied by the base world, a selected variant, or an overlay.</summary>
public sealed record WorldFragmentDefinition
{
    public IReadOnlyList<ItemDefinition> Items { get; init; } = [];
    public IReadOnlyList<AreaDefinition> Areas { get; init; } = [];
}

/// <summary>One alternative fragment, selected by a compile-time condition.</summary>
public sealed record WorldVariantDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public LogicExpression SelectedWhen { get; init; } = LogicExpression.True;
    public WorldFragmentDefinition World { get; init; } = new();
}

/// <summary>
/// Exactly one variant is normally selected. A group can represent alternate dungeon
/// layouts, regional layouts, or any other mutually exclusive source module.
/// </summary>
public sealed record WorldVariantGroupDefinition
{
    public string Id { get; init; } = string.Empty;
    public bool Required { get; init; } = true;
    public IReadOnlyList<WorldVariantDefinition> Variants { get; init; } = [];
}

/// <summary>An optional fragment applied after variants; duplicate item or area IDs replace whole definitions.</summary>
public sealed record WorldOverlayDefinition
{
    public string Id { get; init; } = string.Empty;
    public LogicExpression SelectedWhen { get; init; } = LogicExpression.True;
    public WorldFragmentDefinition World { get; init; } = new();
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ItemAliasRule), "itemAlias")]
[JsonDerivedType(typeof(ExpressionPatchRule), "expressionPatch")]
public abstract record WorldTransformRule
{
    public string Id { get; init; } = string.Empty;
    public LogicExpression When { get; init; } = LogicExpression.True;
}

/// <summary>Makes one item count as another for logic without changing the item recorded at its location.</summary>
public sealed record ItemAliasRule : WorldTransformRule
{
    public string FromItemId { get; init; } = string.Empty;
    public string ToItemId { get; init; } = string.Empty;
}

public enum LogicTargetKind
{
    Location,
    Event,
    Entrance,
    StateTransition,
}

public enum ExpressionPatchMode
{
    Replace,
    And,
    Or,
}

/// <summary>Replaces or combines an entry's requirement when its compile-time condition is true.</summary>
public sealed record ExpressionPatchRule : WorldTransformRule
{
    public LogicTargetKind TargetKind { get; init; }
    public string TargetId { get; init; } = string.Empty;
    public ExpressionPatchMode Mode { get; init; } = ExpressionPatchMode.And;
    public LogicExpression Expression { get; init; } = LogicExpression.True;
}
