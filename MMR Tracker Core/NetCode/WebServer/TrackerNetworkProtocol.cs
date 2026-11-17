using MMR_Tracker_Core.TrackerObjects;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MMR_Tracker_Core.NetCode;

/// <summary>
/// Wire-level identity shared by the standalone web server and tracker clients.
/// This protocol intentionally carries stable references instead of compiled object
/// graphs so it remains usable by game extensions that are not known to the server.
/// </summary>
public static class TrackerNetworkProtocol
{
    public const int CurrentVersion = 2;
    public const int DefaultPort = 25570;
    public const string ProviderId = "mmr-web";
    public const int MaximumFrameBytes = 8 * 1024 * 1024;

    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    public static string Serialize(TrackerNetworkPacket packet) =>
        JsonSerializer.Serialize(packet, JsonOptions);

    public static TrackerNetworkPacket Deserialize(string json) =>
        JsonSerializer.Deserialize<TrackerNetworkPacket>(json, JsonOptions)
        ?? throw new JsonException("The network frame did not contain a packet.");

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}

public enum TrackerNetworkMode
{
    None,
    Coop,
    Multiworld,
    Archipelago,
}

public enum TrackerNetworkPacketType
{
    Handshake,
    HandshakeAccepted,
    Error,
    CoopSnapshot,
    MultiworldSnapshot,
    MultiworldReceipts,
    ChatMessage,
}

public sealed record TrackerNetworkPacket
{
    public int ProtocolVersion { get; init; } = TrackerNetworkProtocol.CurrentVersion;
    public TrackerNetworkPacketType Type { get; init; }
    public string SourcePlayerId { get; init; } = string.Empty;
    public TrackerNetworkHandshake? Handshake { get; init; }
    public TrackerNetworkHandshakeResponse? HandshakeResponse { get; init; }
    public IReadOnlyList<TrackerNetworkLocationState> Locations { get; init; } = [];
    public IReadOnlyList<TrackerItemReceiptReference> Receipts { get; init; } = [];
    public TrackerNetworkChatMessage? Chat { get; init; }
    public string? ErrorMessage { get; init; }
}

public sealed record TrackerNetworkHandshake
{
    public TrackerNetworkMode Mode { get; init; }
    public string PlayerId { get; init; } = string.Empty;
    public string PlayerName { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public string PackId { get; init; } = string.Empty;
    public string PackVersion { get; init; } = string.Empty;
    public string GameId { get; init; } = string.Empty;
}

public sealed record TrackerNetworkHandshakeResponse
{
    public bool Success { get; init; }
    public string ConnectionStatus { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;
    public string PlayerId { get; init; } = string.Empty;
    public TrackerNetworkMode Mode { get; init; }
    public IReadOnlyList<TrackerNetworkPlayerSummary> ConnectedPlayers { get; init; } = [];
}

public sealed record TrackerNetworkPlayerSummary
{
    public string PlayerId { get; init; } = string.Empty;
    public string PlayerName { get; init; } = string.Empty;
}

/// <summary>
/// A checked placement published by a tracker. LocationId is the pack-stable ID;
/// NetworkIds are included as a compatibility fallback for adapters whose IDs are
/// generated differently by each game tool.
/// </summary>
public sealed record TrackerNetworkLocationState
{
    public string LocationId { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public IReadOnlyList<string> NetworkIds { get; init; } = [];
    public CheckState State { get; init; } = CheckState.Checked;
    public bool IsEmpty { get; init; }
    public LocationPlacementReference? Placement { get; init; }
}

public sealed record TrackerNetworkChatMessage
{
    public string PlayerId { get; init; } = string.Empty;
    public string PlayerName { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public Guid MessageId { get; init; } = Guid.NewGuid();
}

public static class TrackerNetworkState
{
    /// <summary>
    /// Captures only manually trackable checked locations. Auto-collected
    /// unrandomized checks are local derived state and must not be broadcast as if a
    /// player had checked them in a shared world.
    /// </summary>
    public static IReadOnlyList<TrackerNetworkLocationState> CaptureCheckedLocations(
        TrackerInstance snapshot)
    {
        return snapshot.LocationPool.Values
            .Where(x => x.CheckState == CheckState.Checked &&
                        x.Active && x.RandomizedState != RandomizedState.Unrandomized &&
                        x.GetItemSource() != LocationPlacementSource.Network &&
                        x.HasItem())
            .OrderBy(x => x.ID, StringComparer.Ordinal)
            .Select(x => new TrackerNetworkLocationState
            {
                LocationId = x.ID,
                LocationName = x.GetName(),
                NetworkIds = x.NetworkIds.OrderBy(y => y, StringComparer.Ordinal).ToArray(),
                IsEmpty = x.IsEmpty(),
                Placement = x.IsEmpty()
                    ? null
                    : x.GetItemReference(),
            })
            .ToArray();
    }
}
