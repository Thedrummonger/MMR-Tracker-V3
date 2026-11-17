namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>Shared identity and acquisition sources for items and entrance areas.</summary>
public abstract class ObtainableObject(string ID, string Name) : TrackerObject(ID, Name)
{
    private TrackerInstance? Parent;
    public TrackerInstance? GetParent() => Parent;
    public void SetParent(TrackerInstance Parent) => this.Parent = Parent;

    public bool Active { get; internal set; } = true;
    public List<CheckableLocation> AquiredLocally { get; } = [];
    public List<TrackerItemReceipt> AquiredOnline { get; } = [];
    public int AmountInStartingpool { get; set; }
    public virtual int GetAmountInStartingPool() => AmountInStartingpool;
    public int GetAmountOutsideLocations() => GetAmountInStartingPool() + AquiredOnline.Sum(x => x.Amount);
    public int GetTotalUsable() => AquiredLocally.Count + GetAmountOutsideLocations();
    public bool Useable(int Amount = 1) => GetTotalUsable() >= Amount;
}
