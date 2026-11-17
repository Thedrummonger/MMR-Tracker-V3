using MMR_Tracker_Core.Logic;

namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>A selected graph node and its compiled checks, events, entrances, and state operations.</summary>
public sealed class EntranceRandoArea : ObtainableObject
{
    public EntranceRandoArea(
        string id,
        string name,
        bool isStart,
        IReadOnlyList<IReadOnlyDictionary<string, string>> initialStates,
        IReadOnlyList<CompiledLocationLogic> locations,
        IReadOnlyList<CompiledEvent> events,
        IReadOnlyList<CompiledEntrance> entrances,
        IReadOnlyList<CompiledStateTransition> stateTransitions,
        IReadOnlyList<CompiledAreaStateExpansion> stateExpansions,
        IReadOnlySet<string> tags)
        : base(id, name)
    {
        IsRoot = isStart;
        InitialStates = initialStates;
        Locations = locations;
        Events = events;
        Entrances = entrances;
        StateTransitions = stateTransitions;
        StateExpansions = stateExpansions;
        Tags = tags;

        foreach (var logicEntry in locations.Cast<CompiledLogicEntry>()
                     .Concat(events)
                     .Concat(entrances)
                     .Concat(stateTransitions))
        {
            logicEntry.AttachToArea(this);
        }
    }

    public bool IsRoot { get; }
    public IReadOnlyList<IReadOnlyDictionary<string, string>> InitialStates { get; }
    public IReadOnlyList<CompiledLocationLogic> Locations { get; }
    public IReadOnlyList<CompiledEvent> Events { get; }
    public IReadOnlyList<CompiledEntrance> Entrances { get; }
    public IReadOnlyList<CompiledStateTransition> StateTransitions { get; }
    public IReadOnlyList<CompiledAreaStateExpansion> StateExpansions { get; }
    public IReadOnlySet<string> Tags { get; }
}

/// <summary>A receiving entrance and its target area, or an area-only destination when entrance identity is unavailable.</summary>
public sealed class EntranceRandoDestination
{
    private readonly EntranceRandoArea? area;

    internal EntranceRandoDestination(CompiledEntrance entrance)
    {
        Entrance = entrance;
    }

    public EntranceRandoDestination(EntranceRandoArea area)
    {
        this.area = area;
    }

    /// <summary>The receiving entrance, when its identity is known.</summary>
    public CompiledEntrance? Entrance { get; }
    public EntranceRandoArea Area => Entrance?.OriginalTargetArea ?? area!;
    public EntranceRandoArea? SourceArea => Entrance?.Area;
    public string Id => Entrance?.ID ?? Area.ID;
    public string Name => Area.GetName();

    public override string ToString() => SourceArea is null ? Area.GetName() : $"{Area.GetName()} <- {SourceArea.GetName()}";
}

/// <summary>
/// One entrance mutation in an atomic tracker batch. The optional destination is the
/// receiving entrance object; both objects are normalized into the active world by ID.
/// </summary>
public sealed record EntranceTrackingChange(
    EntranceRandoExit Entrance,
    CheckState State)
{
    public EntranceRandoDestination? Destination { get; init; }
}

/// <summary>Owns an outgoing entrance's discovery state, pool mode, and assigned/imported destination.</summary>
public sealed class EntranceRandoExit : CheckableLocation
{
    internal EntranceRandoExit(TrackerInstance Parent, CompiledEntrance Entrance,
        EntranceRandoDestination? OriginalDestination) : base(Parent, Entrance.ID, Entrance.GetName(), [Entrance])
    {
        this.Entrance = Entrance;
        this.OriginalDestination = OriginalDestination;
    }

    public CompiledEntrance Entrance { get; }
    public EntranceRandoArea SourceArea => Entrance.Area;
    public EntranceRandoDestination? OriginalDestination { get; }
    /// <summary>The tracked assignment, which takes precedence over the imported destination.</summary>
    public EntranceRandoDestination? DestinationExit { get; set; }
    /// <summary>Imported destination knowledge. Importing it does not confirm traversal.</summary>
    public EntranceRandoDestination? SpoilerDefinedDestinationExit { get; set; }
    public EntranceRandoDestination? GetDestinationAtExit() => IsUnrandomized() ? OriginalDestination :
        DestinationExit ?? SpoilerDefinedDestinationExit;
    public EntranceRandoDestination? Destination => GetDestinationAtExit();
    public CompiledEntrance? DestinationEntrance => Destination?.Entrance;
    public EntranceRandoArea? DestinationArea => Destination?.Area;
    public bool IsRandomizableEntrance() => Entrance.CanShuffle;
    public override bool IsTrackable => base.IsTrackable && IsRandomizableEntrance();

    internal EntranceRandoDestination? GetKnownDestination() =>
        Active && (IsUnrandomized() || IsChecked()) ? GetDestinationAtExit() : null;
    internal EntranceRandoArea? GetKnownArea() => GetKnownDestination()?.Area;
}
