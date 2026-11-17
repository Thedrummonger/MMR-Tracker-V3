using System.Net;
using MMR_Tracker_Core.NetCode;

namespace WebServer;

internal static class ClientAuthentication
{
    public static string? Validate(
        TrackerNetworkHandshake handshake,
        ServerConfiguration configuration,
        IPAddress? address,
        IEnumerable<string> connectedPlayerIds)
    {
        if (handshake.Mode is TrackerNetworkMode.None)
            return "A network mode is required.";
        if (string.IsNullOrWhiteSpace(handshake.PlayerId))
            return "A player ID is required.";
        var playerId = handshake.PlayerId.Trim();
        if (connectedPlayerIds.Contains(playerId, StringComparer.Ordinal))
            return $"Player {playerId} is already connected.";

        var hasWhitelist = configuration.IPWhitelist.Count > 0;
        var hasBlacklist = configuration.IPBlacklist.Count > 0;
        var addressText = address?.ToString();
        if (hasWhitelist && (addressText is null || !configuration.IPWhitelist.Contains(addressText, StringComparer.OrdinalIgnoreCase)))
            return "The client IP address is not whitelisted.";
        if (hasBlacklist && addressText is not null && configuration.IPBlacklist.Contains(addressText, StringComparer.OrdinalIgnoreCase))
            return "The client IP address is blacklisted.";

        if (configuration.RequireLogin &&
            (!configuration.UserLogins.TryGetValue(playerId, out var password) ||
             !StringComparer.Ordinal.Equals(password, handshake.Password)))
        {
            return "Authentication failed.";
        }
        return null;
    }
}
