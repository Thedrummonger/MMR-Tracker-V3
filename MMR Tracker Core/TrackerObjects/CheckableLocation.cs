using MMR_Tracker_Core.Logic;

namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>Shared tracking and reachability fields for item locations, hints, and entrance exits.</summary>
public abstract class CheckableLocation : TrackerObject
{
    protected CheckableLocation(TrackerInstance Parent, string ID, string Name,
        IReadOnlyList<CompiledLogicEntry> LogicEntries) : base(ID, Name)
    {
        this.Parent = Parent;
        this.LogicEntries = LogicEntries;
        Areas = LogicEntries.Select(x => x.Area).DistinctBy(x => x.ID).ToArray();
        Tags = LogicEntries.SelectMany(x => x.Tags).ToHashSet(StringComparer.Ordinal);
        NetworkIds = LogicEntries.SelectMany(x => x.NetworkIds).ToHashSet(StringComparer.Ordinal);
    }

    private TrackerInstance Parent;
    public TrackerInstance GetParent() => Parent;
    public void SetParent(TrackerInstance Parent) => this.Parent = Parent;
    /// <summary>Whether this entity belongs to the currently compiled layout.</summary>
    public bool Active { get; internal set; } = true;
    public CheckState CheckState { get; set; }
    /// <summary>Calculated access, independent of whether the player marked or checked the entry.</summary>
    public bool Available { get; internal set; }
    public bool Starred { get; set; }
    public bool Hidden { get; set; }
    private RandomizedState _RandomizedState = RandomizedState.Randomized;
    public virtual RandomizedState RandomizedState
    {
        get => _RandomizedState;
        set
        {
            if (_RandomizedState != value) Parent.PoolModesChanged = true;
            _RandomizedState = value;
        }
    }
    public virtual bool IsTrackable => Active && (IsRandomized() || IsUnrandomized(UnrandState.Manual));
    public void SetRandomizedState(RandomizedState NewState) => RandomizedState = NewState;
    public bool IsRandomized() => RandomizedState == RandomizedState.Randomized;
    public bool IsJunk() => RandomizedState == RandomizedState.ForcedJunk;
    public bool IsUnrandomized(UnrandState Include = UnrandState.Any) =>
        ((Include == UnrandState.Any || Include == UnrandState.Unrand) && RandomizedState == RandomizedState.Unrandomized) ||
        ((Include == UnrandState.Any || Include == UnrandState.Manual) && RandomizedState == RandomizedState.UnrandomizedManual);
    public bool IsChecked() => Active && (IsUnrandomized(UnrandState.Unrand) ? Available : CheckState == CheckState.Checked);
    /// <summary>Alternative access rules for this one tracked object; not separate checks.</summary>
    public IReadOnlyList<CompiledLogicEntry> LogicEntries { get; }
    public EntranceRandoArea Area => Areas[0];
    public IReadOnlyList<EntranceRandoArea> Areas { get; }
    public IReadOnlySet<string> ReachableAreaIds { get; internal set; } = new HashSet<string>();
    public IReadOnlySet<string> Tags { get; }
    public IReadOnlySet<string> NetworkIds { get; }

    public bool IsLogicEntryReachable(CompiledLogicEntry LogicEntry) => LogicEntries.Count == 1
        ? Available : ReachableAreaIds.Contains(LogicEntry.Area.ID);

    /// <summary>Display rows share this check's progress but use their own access rules.</summary>
    public IEnumerable<LocationDisplayEntry> GetDisplayEntries() => LogicEntries
        .GroupBy(Entry => (Area: Entry.DisplayArea ?? Entry.Area.GetName(), Name: Entry.GetName()))
        .Select(Group => new LocationDisplayEntry(this, Group.ToArray()));

    /// <summary>Seed-fact editors for these access routes, without duplicating a shared fact.</summary>
    public IEnumerable<ResolvedFactDefinition> GetFacts(IEnumerable<CompiledLogicEntry>? Entries = null)
    {
        var IDs = (Entries ?? LogicEntries).SelectMany(x => x.FactIds).ToHashSet(StringComparer.Ordinal);
        if (IDs.Count == 0) return [];
        return Parent.GetParentContainer().Pack!.ResolvedFactDefinitions.Where(x => IDs.Contains(x.Id))
            .OrderBy(x => x.Category, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Order)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase);
    }

    public OptionValue? GetFactValue(string ID) => Parent.GetParentContainer().World?.ResolvedFacts.Values.GetValueOrDefault(ID)?.Value;

    public string GetFactText(IEnumerable<CompiledLogicEntry>? Entries = null) => string.Join(", ",
        GetFacts(Entries).Where(x => x.SummaryName != string.Empty)
            .Select(x => $"{x.SummaryName ?? x.Name}: {x.FormatValue(GetFactValue(x.Id))}"));

    internal IReadOnlyList<string> GetSourceDimensions(StateReferenceExpression Reference) =>
        IsUnrandomized(UnrandState.Unrand) && Reference.UnrandomizedDimensions.Count > 0
            ? Reference.UnrandomizedDimensions : Reference.Dimensions;
}

/// <summary>A view of one physical check at one displayed access point. It owns no tracking state.</summary>
public sealed class LocationDisplayEntry(CheckableLocation Location, IReadOnlyList<CompiledLogicEntry> LogicEntries)
{
    public CheckableLocation Location { get; } = Location;
    public IReadOnlyList<CompiledLogicEntry> LogicEntries { get; } = LogicEntries;
    public string Name => Location.DisplayName ?? LogicEntries[0].GetName();
    public string AreaName => LogicEntries[0].DisplayArea ?? LogicEntries[0].Area.GetName();
    public string Key => $"{Location.ID}\0{AreaName}\0{LogicEntries[0].GetName()}";
    public EntranceRandoArea NavigationArea => LogicEntries[0].Area;
    public bool Available => LogicEntries.Any(Location.IsLogicEntryReachable);
    public IEnumerable<ResolvedFactDefinition> Facts => Location.GetFacts(LogicEntries);
    public string FactText => Location.GetFactText(LogicEntries);
}
