using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.NetCode;

namespace WebServer;

internal static class Utility
{
    public static TrackerPlayerReference PlayerReference(
        string providerId,
        string sessionId,
        string playerId,
        string playerName,
        string gameId,
        bool isLocal = false) => new()
        {
            ProviderId = providerId,
            SessionId = sessionId,
            PlayerId = playerId,
            Name = string.IsNullOrWhiteSpace(playerName) ? $"Player {playerId}" : playerName,
            GameId = gameId,
            IsLocal = isLocal,
        };

    public static ExternalLocationReference LocationReference(
        string sessionId,
        ServerClient client,
        TrackerNetworkLocationState location) => new()
        {
            ProviderId = TrackerNetworkProtocol.ProviderId,
            SessionId = sessionId,
            WorldId = client.PlayerId,
            PlayerId = client.PlayerId,
            LocationId = location.LocationId,
            Name = string.IsNullOrWhiteSpace(location.LocationName) ? location.LocationId : location.LocationName,
            GameId = client.GameId,
            NetworkIds = location.NetworkIds,
        };
}
