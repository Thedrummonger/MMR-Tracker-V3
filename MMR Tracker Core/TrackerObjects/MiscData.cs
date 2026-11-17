namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>
/// Shared runtime identity for compiled and tracked domain objects. Stable IDs remain
/// available for pack/save boundaries, while relationships inside a loaded world are
/// represented by object references.
/// </summary>
public abstract class TrackerObject
{
    protected TrackerObject(string id, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ID = id;
        _Name = string.IsNullOrWhiteSpace(name) ? id : name;
    }

    public string ID { get; }
    private string _Name;
    public string? DisplayName { get; set; }
    public virtual string GetName() => DisplayName ?? _Name;

    protected void UpdateName(string name)
    {
        if (!string.IsNullOrWhiteSpace(name)) _Name = name;
    }

    public override string ToString() => GetName();
}

/// <summary>
/// The same randomization state for item locations, hints, and entrance exits.
/// </summary>
public enum RandomizedState
{
    /// <summary>The user or an importer supplies the seed placement.</summary>
    Randomized,
    /// <summary>The original placement is collected automatically once reachable.</summary>
    Unrandomized,
    /// <summary>The original placement is known, but collection remains manual.</summary>
    UnrandomizedManual,
    /// <summary>Hides the location from ordinary tracking lists; does not override its recorded check state.</summary>
    ForcedJunk,
}

public enum UnrandState { Any, Unrand, Manual }

public enum CheckState
{
    Unchecked,
    /// <summary>Recorded knowledge, without collecting an item or confirming an entrance.</summary>
    Marked,
    /// <summary>Explicitly recorded completion or entrance traversal.</summary>
    Checked,
}

public enum LocationPlacementSource
{
    Unresolved,
    Manual,
    ManualEmpty,
    SpoilerLog,
    Network,
    ResolvedFact,
    Original,
}
