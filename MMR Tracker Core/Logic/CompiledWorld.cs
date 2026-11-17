using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

/// <summary>An area's access rule after compile-time options, facts, and symbols have been resolved.</summary>
public abstract class CompiledLogicEntry : TrackerObject
{
    protected CompiledLogicEntry(string id, string name, LogicExpression requirement)
        : base(id, name)
    {
        Requirement = requirement;
    }

    public LogicExpression Requirement { get; }
    public EntranceRandoArea Area { get; private set; } = null!;
    public string? DisplayArea { get; protected init; }
    /// <summary>Links to the pack's seed-fact editors, shared by every kind of access entry.</summary>
    public IReadOnlyList<string> FactIds { get; init; } = [];
    public IReadOnlySet<string> Tags { get; protected init; } = new HashSet<string>();
    public IReadOnlySet<string> NetworkIds { get; protected init; } = new HashSet<string>();

    internal void AttachToArea(EntranceRandoArea area)
    {
        if (Area is not null && !ReferenceEquals(Area, area))
        {
            throw new InvalidOperationException($"'{ID}' is already attached to area '{Area.ID}'.");
        }
        Area = area;
    }
}

/// <summary>One compiled access route to a location or hint; several routes may share a physical check ID.</summary>
public sealed class CompiledLocationLogic : CompiledLogicEntry
{
    public CompiledLocationLogic(
        string id,
        string name,
        string? displayArea,
        LocationDefinitionKind kind,
        IReadOnlySet<string> validItemTypes,
        LogicExpression requirement,
        string? originalItemId,
        IReadOnlySet<string> tags,
        IReadOnlySet<string> networkIds)
        : base(id, name, requirement)
    {
        DisplayArea = string.IsNullOrWhiteSpace(displayArea) ? null : displayArea;
        Kind = kind;
        ValidItemTypes = validItemTypes;
        OriginalItemId = originalItemId;
        Tags = tags;
        NetworkIds = networkIds;
    }

    public LocationDefinitionKind Kind { get; }
    public IReadOnlySet<string> ValidItemTypes { get; }
    public string? OriginalItemId { get; }
}

public sealed class CompiledEvent : CompiledLogicEntry
{
    public CompiledEvent(string id, LogicExpression requirement)
        : base(id, id, requirement)
    {
    }
}

/// <summary>A directed edge with original and seed-resolved targets; discovery state lives on EntranceRandoExit.</summary>
public sealed class CompiledEntrance : CompiledLogicEntry
{
    private readonly string? _originalTargetAreaId;
    private readonly string? _targetAreaId;

    public CompiledEntrance(
        string id,
        string name,
        string? displayArea,
        string? reverseEntranceId,
        string? originalTargetAreaId,
        string? targetAreaId,
        LogicExpression requirement,
        bool canShuffle,
        IReadOnlyList<StateEffectDefinition> stateEffects,
        IReadOnlySet<string> tags)
        : base(id, name, requirement)
    {
        DisplayArea = string.IsNullOrWhiteSpace(displayArea) ? null : displayArea;
        ReverseEntranceId = string.IsNullOrWhiteSpace(reverseEntranceId) ? null : reverseEntranceId;
        _originalTargetAreaId = originalTargetAreaId;
        _targetAreaId = targetAreaId;
        CanShuffle = canShuffle;
        StateEffects = stateEffects;
        Tags = tags;
    }

    public string? ReverseEntranceId { get; }
    public EntranceRandoArea? OriginalTargetArea { get; private set; }
    public EntranceRandoArea? TargetArea { get; private set; }
    public string? OriginalTargetAreaId => OriginalTargetArea?.ID ?? _originalTargetAreaId;
    public string? TargetAreaId => TargetArea?.ID ?? _targetAreaId;
    public bool CanShuffle { get; }
    public bool IsUnbound => TargetAreaId is null;
    public IReadOnlyList<StateEffectDefinition> StateEffects { get; }

    internal void LinkAreas(IReadOnlyDictionary<string, EntranceRandoArea> areas)
    {
        OriginalTargetArea = Resolve(_originalTargetAreaId);
        TargetArea = Resolve(_targetAreaId);

        EntranceRandoArea? Resolve(string? id) => id is not null && areas.TryGetValue(id, out var area) ? area : null;
    }
}

public sealed class CompiledStateTransition : CompiledLogicEntry
{
    public CompiledStateTransition(
        string id,
        LogicExpression requirement,
        IReadOnlyList<StateEffectDefinition> stateEffects)
        : base(id, id, requirement)
    {
        StateEffects = stateEffects;
    }

    public IReadOnlyList<StateEffectDefinition> StateEffects { get; }
}

public sealed class CompiledAreaStateExpansion
{
    public CompiledAreaStateExpansion(
        string dimensionId,
        IReadOnlyList<string> orderedValues,
        IReadOnlySet<string> includedValues,
        bool expandForward,
        IReadOnlyDictionary<string, LogicExpression> continueRequirements)
    {
        DimensionId = dimensionId;
        OrderedValues = orderedValues;
        IncludedValues = includedValues;
        ExpandForward = expandForward;
        ContinueRequirements = continueRequirements;
    }

    public string DimensionId { get; }
    public IReadOnlyList<string> OrderedValues { get; }
    public IReadOnlySet<string> IncludedValues { get; }
    public bool ExpandForward { get; }
    public IReadOnlyDictionary<string, LogicExpression> ContinueRequirements { get; }
}

public sealed class CompiledObjective : TrackerObject
{
    public CompiledObjective(string id, string name, LogicExpression requirement, bool requiredForCompletion)
        : base(id, name)
    {
        Requirement = requirement;
        RequiredForCompletion = requiredForCompletion;
    }

    public LogicExpression Requirement { get; }
    public bool RequiredForCompletion { get; }
}


public enum LogicEntryType
{
    Location,
    Event,
    Entrance,
    StateTransition,
    StateExpansion,
}

public readonly record struct LogicEntryReference(string AreaId, string EntityId, LogicEntryType Type);

/// <summary>Maps changed items and events to the area rules that need another evaluation.</summary>
public sealed record LogicDependencyIndex
{
    public IReadOnlySet<string> StateTrackedItemIds { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> StateTrackedEventIds { get; init; } = new HashSet<string>();
    public bool HasStateReferences => StateTrackedItemIds.Count > 0 || StateTrackedEventIds.Count > 0;
    public bool HasTrackingReferences { get; init; }
    public IReadOnlyDictionary<string, IReadOnlySet<LogicEntryReference>> ItemDependents { get; init; } =
        new Dictionary<string, IReadOnlySet<LogicEntryReference>>();
    public IReadOnlyDictionary<string, IReadOnlySet<LogicEntryReference>> EventDependents { get; init; } =
        new Dictionary<string, IReadOnlySet<LogicEntryReference>>();
}

/// <summary>
/// The compiled areas, logic requirements, and item definitions used for logic calculation.
/// </summary>
public sealed record CompiledWorld
{
    public string PackId { get; init; } = string.Empty;
    public string GameId { get; init; } = string.Empty;
    public string PackVersion { get; init; } = string.Empty;
    public LogicConfiguration Configuration { get; init; } = new();
    public ResolvedSeedFacts ResolvedFacts { get; init; } = new();
    public IReadOnlyDictionary<string, ItemObject> Items { get; init; } =
        new Dictionary<string, ItemObject>();
    public IReadOnlyDictionary<string, EntranceRandoArea> Areas { get; init; } =
        new Dictionary<string, EntranceRandoArea>();
    public IReadOnlyDictionary<string, CompiledEntrance> Entrances { get; init; } =
        new Dictionary<string, CompiledEntrance>();
    public IReadOnlyDictionary<string, EntranceRandoDestination> EntranceDestinations { get; init; } =
        new Dictionary<string, EntranceRandoDestination>();
    public IReadOnlyDictionary<string, IReadOnlyList<CompiledLocationLogic>> LocationLogicEntries { get; init; } =
        new Dictionary<string, IReadOnlyList<CompiledLocationLogic>>();
    public IReadOnlyDictionary<string, IReadOnlyList<ItemObject>> ItemsByNetworkId { get; init; } =
        new Dictionary<string, IReadOnlyList<ItemObject>>();
    public IReadOnlyDictionary<string, IReadOnlyList<CompiledLocationLogic>> LocationsByNetworkId { get; init; } =
        new Dictionary<string, IReadOnlyList<CompiledLocationLogic>>();
    public IReadOnlyDictionary<string, StateDimensionDefinition> StateDimensions { get; init; } =
        new Dictionary<string, StateDimensionDefinition>();
    public IReadOnlyList<CompiledObjective> Objectives { get; init; } = [];
    public TrackerDefaultState DefaultTrackerState { get; init; } = new();
    public IReadOnlyDictionary<string, string> ItemAliases { get; init; } =
        new Dictionary<string, string>();
    public LogicDependencyIndex Dependencies { get; init; } = new();
}

public sealed record CompilationResult
{
    public CompiledWorld? World { get; init; }
    public IReadOnlyList<CompilationDiagnostic> Diagnostics { get; init; } = [];
    public bool Success => World is not null && Diagnostics.All(x => x.Severity != DiagnosticSeverity.Error);
}
