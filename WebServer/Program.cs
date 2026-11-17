using System.Net;
using System.Net.Sockets;
using MMR_Tracker_Core.NetCode;

namespace WebServer;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        var configuration = ServerConfiguration.Load();
        if (TryGetMode(args, out var mode))
        {
            configuration.ServerGameMode = mode;
        }
        else if (configuration.ServerGameMode == TrackerNetworkMode.None)
        {
            configuration.ServerGameMode = ReadMode();
            ServerConfiguration.Save(configuration);
        }

        if (TryGetAddress(args, out var address)) configuration.BindAddress = address.ToString();
        if (TryGetPort(args, out var port)) configuration.Port = port;

        if (!IPAddress.TryParse(configuration.BindAddress, out var bindAddress))
        {
            Console.WriteLine($"'{configuration.BindAddress}' is not a valid bind address.");
            return;
        }
        if (configuration.Port is < 1 or > 65535)
        {
            Console.WriteLine($"'{configuration.Port}' is not a valid TCP port.");
            return;
        }

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        await using var server = new WebServerHost(configuration, bindAddress);
        Console.WriteLine($"Starting {configuration.ServerGameMode} server on {bindAddress}:{configuration.Port}.");
        Console.WriteLine("Press Ctrl+C to stop the server.");
        try
        {
            await server.RunAsync(cancellation.Token);
        }
        catch (SocketException exception)
        {
            Console.Error.WriteLine($"The WebServer could not bind to {bindAddress}:{configuration.Port}: {exception.Message}");
            Environment.ExitCode = 1;
        }
    }

    private static TrackerNetworkMode ReadMode()
    {
        while (true)
        {
            Console.WriteLine("Select game mode: 1. Coop  2. Multiworld");
            var key = Console.ReadKey(intercept: true).Key;
            if (key == ConsoleKey.D1 || key == ConsoleKey.NumPad1) return TrackerNetworkMode.Coop;
            if (key == ConsoleKey.D2 || key == ConsoleKey.NumPad2) return TrackerNetworkMode.Multiworld;
        }
    }

    private static bool TryGetAddress(string[] args, out IPAddress address)
    {
        address = IPAddress.None;
        for (var index = 0; index < args.Length; index++)
        {
            if (!args[index].Equals("--bind", StringComparison.OrdinalIgnoreCase) || index + 1 >= args.Length)
                continue;
            if (IPAddress.TryParse(args[index + 1], out var parsedAddress) && parsedAddress is not null)
            {
                address = parsedAddress;
                return true;
            }
            return false;
        }
        return false;
    }

    private static bool TryGetPort(string[] args, out int port)
    {
        port = 0;
        for (var index = 0; index < args.Length; index++)
        {
            if (!args[index].Equals("--port", StringComparison.OrdinalIgnoreCase) || index + 1 >= args.Length)
                continue;
            return int.TryParse(args[index + 1], out port);
        }
        return false;
    }

    private static bool TryGetMode(string[] args, out TrackerNetworkMode mode)
    {
        mode = TrackerNetworkMode.None;
        for (var index = 0; index < args.Length; index++)
        {
            if (!args[index].Equals("--mode", StringComparison.OrdinalIgnoreCase) || index + 1 >= args.Length)
                continue;
            if (!Enum.TryParse(args[++index], ignoreCase: true, out mode) ||
                mode is not (TrackerNetworkMode.Coop or TrackerNetworkMode.Multiworld))
            {
                mode = TrackerNetworkMode.None;
                return false;
            }
            return true;
        }
        return false;
    }
}
