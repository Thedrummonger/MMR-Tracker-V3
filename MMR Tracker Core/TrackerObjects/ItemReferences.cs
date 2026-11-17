using System.Text.Json.Serialization;

namespace MMR_Tracker_Core.TrackerObjects;

/// <summary>
/// Identifies how an item entered the tracker domain. Only compiled items belong to
/// a world's logic inventory; external and ad-hoc items remain fully representable
/// placements without requiring logic-pack definitions.
/// </summary>
public enum TrackerItemKind
{
    Compiled,
    External,
    AdHoc,
}

/// <summary>
/// Serializable identity and cached presentation metadata for a tracker item. The
/// runtime hydrates this reference into a full ItemObject object through its catalog.
/// </summary>
public sealed record TrackerItemReference
{
    public TrackerItemKind Kind { get; init; } = TrackerItemKind.Compiled;
    public string ItemId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string PackId { get; init; } = string.Empty;
    public string GameId { get; init; } = string.Empty;
    public string ProviderId { get; init; } = string.Empty;
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> NetworkIds { get; init; } = [];

    public string CatalogKey => Kind switch
    {
        TrackerItemKind.Compiled => $"compiled:{PackId}:{ItemId}",
        TrackerItemKind.External => $"external:{ProviderId}:{GameId}:{ItemId}",
        TrackerItemKind.AdHoc => $"adhoc:{ProviderId}:{GameId}:{ItemId}",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind)),
    };

    public static TrackerItemReference Compiled(
        string itemId,
        string packId = "",
        string gameId = "",
        string name = "") => new()
        {
            Kind = TrackerItemKind.Compiled,
            ItemId = itemId,
            Name = string.IsNullOrWhiteSpace(name) ? itemId : name,
            PackId = packId,
            GameId = gameId,
        };

    public static TrackerItemReference External(
        string providerId,
        string gameId,
        string providerItemId,
        string name,
        IEnumerable<string>? tags = null,
        IEnumerable<string>? networkIds = null) => new()
        {
            Kind = TrackerItemKind.External,
            ProviderId = providerId,
            GameId = gameId,
            ItemId = providerItemId,
            Name = name,
            Tags = Normalize(tags),
            NetworkIds = Normalize(networkIds),
        };

    public static TrackerItemReference AdHoc(
        string scopeId,
        string itemId,
        string name,
        string gameId = "",
        IEnumerable<string>? tags = null) => new()
        {
            Kind = TrackerItemKind.AdHoc,
            ProviderId = scopeId,
            GameId = gameId,
            ItemId = itemId,
            Name = name,
            Tags = Normalize(tags),
        };

    private static string[] Normalize(IEnumerable<string>? values) => values?
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .Distinct(StringComparer.Ordinal)
        .OrderBy(x => x, StringComparer.Ordinal)
        .ToArray() ?? [];
}

/// <summary>
/// Serializable player/slot identity. ProviderId keeps the core independent of any
/// particular external item or multiworld provider.
/// </summary>
public sealed record TrackerPlayerReference
{
    public string ProviderId { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;
    public string PlayerId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string GameId { get; init; } = string.Empty;
    public bool IsLocal { get; init; }

    public string CatalogKey => $"{ProviderId}:{SessionId}:{PlayerId}";
}

/// <summary>
/// Serializable identity and cached presentation metadata for a location owned by
/// another tracked world. PlayerId identifies the source world/slot without tying
/// the core to a particular provider or game.
/// </summary>
public sealed record ExternalLocationReference
{
    public string ProviderId { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;
    public string WorldId { get; init; } = string.Empty;
    public string PlayerId { get; init; } = string.Empty;
    public string LocationId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string GameId { get; init; } = string.Empty;
    public IReadOnlyList<string> NetworkIds { get; init; } = [];

    public string CatalogKey => $"{ProviderId}:{SessionId}:{WorldId}:{PlayerId}:{LocationId}";
}

/// <summary>
/// Durable form of a location placement. Source is determined by whether the
/// reference lives in manual session evidence or imported/resolved seed facts.
/// </summary>
public sealed record LocationPlacementReference
{
    public TrackerItemReference Item { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrackerPlayerReference? Recipient { get; init; }
    public FactProvenance Provenance { get; init; } = FactProvenance.Manual;
}

/// <summary>
/// Durable network/manual receipt for an item delivered to the tracked world. A
/// provider-supplied receipt ID makes synchronization idempotent.
/// </summary>
public sealed record TrackerItemReceiptReference
{
    public string ProviderId { get; init; } = string.Empty;
    public string ReceiptId { get; init; } = string.Empty;
    public TrackerItemReference Item { get; init; } = new();
    public TrackerPlayerReference? Sender { get; init; }
    public ExternalLocationReference? SourceLocation { get; init; }
    public int Amount { get; init; } = 1;

    public string CatalogKey => $"{ProviderId}:{ReceiptId}";
}
