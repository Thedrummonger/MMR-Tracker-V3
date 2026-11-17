using MMR_Tracker_Core.Logic;

namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>One check/mark change for RecordLocations, optionally replacing the assigned reward.</summary>
public sealed record LocationTrackingChange(LocationObject Location, CheckState State)
{
    public bool HasPlacementAssignment { get; init; }
    public ItemObject? Item { get; init; }
    public TrackerPlayer? Recipient { get; init; }
    public FactProvenance Provenance { get; init; } = FactProvenance.Manual;
}

/// <summary>The location's assigned reward and imported fallback, including recipients and sources.</summary>
public sealed class RandomizeditemData
{
    public ItemObject? Item { get; set; }
    public ItemObject? SpoilerLogGivenItem { get; set; }
    public TrackerPlayer? OwningPlayer { get; set; }
    public TrackerPlayer? SpoilerLogOwningPlayer { get; set; }
    public bool IsEmpty { get; set; }
    public FactProvenance ItemSource { get; set; } = FactProvenance.Manual;
    public FactProvenance SpoilerLogItemSource { get; set; } = FactProvenance.SpoilerLog;
}

/// <summary>Owns a physical check's state, pool mode, vanilla item, and assigned/imported reward.</summary>
public sealed class LocationObject : CheckableLocation
{
    internal LocationObject(TrackerInstance Parent, string ID, string Name,
        IReadOnlyList<CompiledLocationLogic> LogicEntries, ItemObject? OriginalItem) : base(Parent, ID, Name, LogicEntries)
    {
        this.OriginalItem = OriginalItem;
        ValidItemTypes = LogicEntries.SelectMany(x => x.ValidItemTypes).ToHashSet(StringComparer.Ordinal);
    }

    public RandomizeditemData Randomizeditem { get; } = new();
    public ItemObject? OriginalItem { get; }
    public string? OriginalItemId => OriginalItem?.ID;
    public IReadOnlySet<string> ValidItemTypes { get; }
    public bool CanContainItem(ItemObject? Item) => Item is null || ValidItemTypes.Count == 0 ||
        Item.Tags.Count == 0 || ValidItemTypes.Overlaps(Item.Tags);
    public IEnumerable<ItemObject> GetValidItems(string Filter = "", bool ForOtherPlayers = false) =>
        GetParent().GetValidItemsForLocation(this, Filter, ForOtherPlayers);

    /// <summary>Vanilla item in unrandomized modes; otherwise assigned item, explicit empty, then spoiler item.</summary>
    public ItemObject? GetItemAtCheck()
    {
        if (IsUnrandomized()) return OriginalItem;
        if (Randomizeditem.Item is not null) return Randomizeditem.Item;
        if (Randomizeditem.IsEmpty) return null;
        return Randomizeditem.SpoilerLogGivenItem;
    }

    public bool HasItem() => GetItemAtCheck() is not null || IsEmpty();
    public bool IsEmpty() => !IsUnrandomized() && Randomizeditem.Item is null && Randomizeditem.IsEmpty;
    public TrackerPlayer? GetOwningPlayer() => IsUnrandomized() ? null :
        Randomizeditem.Item is not null || Randomizeditem.IsEmpty ? Randomizeditem.OwningPlayer : Randomizeditem.SpoilerLogOwningPlayer;
    public bool IsOwnedByLocalPlayer() => GetOwningPlayer()?.IsLocal != false;

    /// <summary>The revealed logic identity; an unchecked spoiler-only reward remains unknown to assignment queries.</summary>
    public ItemObject? GetKnownItem() => Active &&
        (IsUnrandomized() || CheckState != CheckState.Unchecked || Randomizeditem.Item is not null)
        && GetItemAtCheck()?.LogicItem is { IsActivePackItem: true } Item ? Item : null;

    public LocationPlacementSource GetItemSource()
    {
        if (IsUnrandomized()) return OriginalItem is null ? LocationPlacementSource.Unresolved : LocationPlacementSource.Original;
        if (IsEmpty()) return Randomizeditem.ItemSource == FactProvenance.NetworkSlotData
            ? LocationPlacementSource.Network : LocationPlacementSource.ManualEmpty;
        if (GetItemAtCheck() is null) return LocationPlacementSource.Unresolved;
        return (Randomizeditem.Item is not null ? Randomizeditem.ItemSource : Randomizeditem.SpoilerLogItemSource) switch
        {
            FactProvenance.Manual => LocationPlacementSource.Manual,
            FactProvenance.SpoilerLog => LocationPlacementSource.SpoilerLog,
            FactProvenance.NetworkSlotData => LocationPlacementSource.Network,
            _ => LocationPlacementSource.ResolvedFact,
        };
    }

    public LocationPlacementReference? GetItemReference() => GetItemAtCheck() is { } Item ? new()
    {
        Item = Item.Reference,
        Recipient = GetOwningPlayer()?.Reference,
        Provenance = IsUnrandomized() ? FactProvenance.Manual :
            Randomizeditem.Item is not null ? Randomizeditem.ItemSource : Randomizeditem.SpoilerLogItemSource,
    } : null;

}
