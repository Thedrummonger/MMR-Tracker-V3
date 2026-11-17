namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>One distinct item, with its starting count, contributing local checks, and incoming receipts.</summary>
public class ItemObject : ObtainableObject
{
    // An alias changes the item used by logic, not the item recorded at a location.
    public ItemObject LogicItem { get; internal set; }
    internal List<ItemObject> AliasedItems { get; } = [];
    public override int GetAmountInStartingPool() => AmountInStartingpool + AliasedItems.Sum(Item => Item.AmountInStartingpool);

    protected ItemObject(
        string id,
        string name,
        string gameId,
        IEnumerable<string>? tags,
        IEnumerable<string>? networkIds)
        : base(id, name)
    {
        LogicItem = this;
        GameId = gameId;
        Tags = Normalize(tags);
        NetworkIds = Normalize(networkIds);
    }

    public string GameId { get; protected set; }
    public IReadOnlySet<string> Tags { get; protected set; }
    public IReadOnlySet<string> NetworkIds { get; protected set; }
    public string PackId { get; } = string.Empty;
    public bool StartingItemAllowed { get; init; } = true;
    public int MaxAmountInWorld { get; init; } = -1;
    public bool ValidStartingItem() => IsActivePackItem && StartingItemAllowed;
    public int GetMaxStartingItemCount() => !ValidStartingItem() ? AmountInStartingpool :
        MaxAmountInWorld < 0 ? int.MaxValue :
        (int)Math.Min(int.MaxValue, (long)AmountInStartingpool + GetAmountLeftToPlace());
    public int GetMaxAmountInWorld() => MaxAmountInWorld;
    public int GetAmountPlaced() => AmountInStartingpool +
        AquiredOnline.Where(Receipt => Receipt.Item == this).Sum(Receipt => Receipt.Amount) +
        (GetParent()?.LocationPool.Values.Count(Location => Location.Active &&
            Location.IsOwnedByLocalPlayer() && Location.GetItemAtCheck() == this) ?? 0);
    public int GetAmountLeftToPlace() => MaxAmountInWorld < 0 ? int.MaxValue : Math.Max(0, MaxAmountInWorld - GetAmountPlaced());
    public bool CanBePlaced(LocationObject? ReplacingLocation = null, int PendingPlacements = 0) => MaxAmountInWorld < 0 ||
        GetAmountPlaced() + PendingPlacements - (ReplacingLocation is { Active: true } && ReplacingLocation.IsOwnedByLocalPlayer() &&
            ReplacingLocation.GetItemAtCheck() == this ? 1 : 0) < MaxAmountInWorld;
    /// <summary>An item defined by the pack and included in the current compiled layout.</summary>
    public virtual bool IsActivePackItem => Active;
    public virtual TrackerItemReference Reference => TrackerItemReference.Compiled(
        ID, PackId, GameId, GetName()) with
    {
        Tags = Tags.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
        NetworkIds = NetworkIds.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
    };

    public ItemObject(string PackId, string GameId, string ID, string Name,
        IReadOnlySet<string> Tags, IReadOnlySet<string> NetworkIds)
        : this(ID, Name, GameId, Tags, NetworkIds)
    {
        this.PackId = PackId;
    }

    protected void UpdateMetadata(
        string name,
        string gameId,
        IEnumerable<string>? tags,
        IEnumerable<string>? networkIds)
    {
        UpdateName(name);
        if (!string.IsNullOrWhiteSpace(gameId)) GameId = gameId;
        Tags = Normalize(tags);
        NetworkIds = Normalize(networkIds);
    }

    private static IReadOnlySet<string> Normalize(IEnumerable<string>? values) => values?
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>An incoming award retaining its sender and source location separately from starting inventory.</summary>
public sealed class TrackerItemReceipt : TrackerObject
{
    private readonly TrackerItemReceiptReference _reference;

    internal TrackerItemReceipt(
        TrackerItemReceiptReference reference,
        ItemObject? item,
        TrackerPlayer? sender,
        ExternalLocation? sourceLocation)
        : base(reference.CatalogKey, item?.GetName() ?? reference.Item.Name)
    {
        _reference = reference;
        Item = item;
        Sender = sender;
        SourceLocation = sourceLocation;
    }

    public TrackerItemReceiptReference Reference => _reference with
    {
        Sender = Sender?.Reference,
        SourceLocation = SourceLocation?.Reference,
    };
    public ItemObject? Item { get; }
    public TrackerPlayer? Sender { get; }
    public ExternalLocation? SourceLocation { get; }
    public int Amount => Math.Max(0, _reference.Amount);
}

public class ExternalItem : ItemObject
{
    private TrackerItemReference _reference;

    internal ExternalItem(TrackerItemReference reference)
        : base(reference.CatalogKey, reference.Name, reference.GameId, reference.Tags, reference.NetworkIds)
    {
        _reference = reference with
        {
            Tags = reference.Tags.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
            NetworkIds = reference.NetworkIds.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
        };
    }

    public override bool IsActivePackItem => false;
    public override TrackerItemReference Reference => _reference;

    internal void Refresh(TrackerItemReference reference)
    {
        _reference = reference with
        {
            Tags = reference.Tags.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
            NetworkIds = reference.NetworkIds.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
        };
        UpdateMetadata(reference.Name, reference.GameId, reference.Tags, reference.NetworkIds);
    }
}

public sealed class AdHocItem : ExternalItem
{
    internal AdHocItem(TrackerItemReference reference) : base(reference) { }
}

public sealed class TrackerPlayer : TrackerObject
{
    private TrackerPlayerReference _reference;

    internal TrackerPlayer(TrackerPlayerReference reference)
        : base(reference.CatalogKey, reference.Name)
    {
        _reference = reference;
    }

    public string PlayerId => _reference.PlayerId;
    public bool IsLocal => _reference.IsLocal;
    public TrackerPlayerReference Reference => _reference;

    internal void Refresh(TrackerPlayerReference reference)
    {
        _reference = reference;
        UpdateName(reference.Name);
    }
}

/// <summary>
/// A location in a provider-owned remote world. It remains a first-class object so
/// receipt UI can navigate from an item to its source location and owning player.
/// </summary>
public sealed class ExternalLocation : TrackerObject
{
    private ExternalLocationReference _reference;

    internal ExternalLocation(ExternalLocationReference reference, TrackerPlayer? owner)
        : base(reference.CatalogKey, reference.Name)
    {
        _reference = reference;
        Owner = owner;
    }

    public TrackerPlayer? Owner { get; private set; }
    public ExternalLocationReference Reference => _reference;

    internal void Refresh(ExternalLocationReference reference, TrackerPlayer? owner)
    {
        _reference = reference;
        Owner = owner;
        UpdateName(reference.Name);
    }
}
