using System.Text.Json;
using MMR_Tracker_Core.NetCode;

namespace WebServer;

public sealed class ServerConfiguration
{
    public static string ConfigFilePath => Path.Combine(
        AppContext.BaseDirectory,
        "Recources",
        "ServerConfig.cfg");

    public string BindAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = TrackerNetworkProtocol.DefaultPort;
    public TrackerNetworkMode ServerGameMode { get; set; } = TrackerNetworkMode.None;
    public List<string> IPBlacklist { get; set; } = [];
    public List<string> IPWhitelist { get; set; } = [];
    public bool RequireLogin { get; set; }
    public Dictionary<string, string> UserLogins { get; set; } = new(StringComparer.Ordinal);

    public static ServerConfiguration Load()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigFilePath)!);
        if (!File.Exists(ConfigFilePath))
        {
            var configuration = new ServerConfiguration();
            Save(configuration);
            return configuration;
        }

        try
        {
            var configuration = JsonSerializer.Deserialize<ServerConfiguration>(
                File.ReadAllText(ConfigFilePath),
                TrackerNetworkProtocol.JsonOptions);
            return Normalize(configuration ?? new ServerConfiguration());
        }
        catch (JsonException)
        {
            var configuration = new ServerConfiguration();
            Save(configuration);
            return configuration;
        }
    }

    public static void Save(ServerConfiguration configuration)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigFilePath)!);
        var options = new JsonSerializerOptions(TrackerNetworkProtocol.JsonOptions) { WriteIndented = true };
        File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(configuration, options));
    }

    private static ServerConfiguration Normalize(ServerConfiguration configuration)
    {
        configuration.BindAddress ??= "0.0.0.0";
        configuration.IPBlacklist ??= [];
        configuration.IPWhitelist ??= [];
        configuration.UserLogins ??= new(StringComparer.Ordinal);
        if (configuration.Port == 0) configuration.Port = TrackerNetworkProtocol.DefaultPort;

        // The retired protocol numbered Multiworld as 3 and Archipelago as 4.
        // Keep old Coop/Multiworld server configs usable while intentionally
        // leaving the retired Archipelago mode disabled.
        if ((int)configuration.ServerGameMode == 3)
            configuration.ServerGameMode = TrackerNetworkMode.Multiworld;
        else if ((int)configuration.ServerGameMode == 4)
            configuration.ServerGameMode = TrackerNetworkMode.None;
        else if (configuration.ServerGameMode == TrackerNetworkMode.Archipelago)
            configuration.ServerGameMode = TrackerNetworkMode.None;
        return configuration;
    }
}
