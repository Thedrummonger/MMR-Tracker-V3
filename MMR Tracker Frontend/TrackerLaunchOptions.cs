using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MMR_Tracker_Frontend;

/// <summary>
/// Small command-line surface used by repeatable manual network tests. Unknown
/// arguments remain harmless so existing file-association launches continue to
/// work.
/// </summary>
public sealed class TrackerLaunchOptions
{
    public string FilePath { get; private init; } = string.Empty;
    public string ServerAddress { get; private init; } = string.Empty;
    public int? ServerPort { get; private init; }
    public int? PlayerId { get; private init; }
    public string ArchipelagoGameName { get; private init; } = string.Empty;
    public string ArchipelagoSlotName { get; private init; } = string.Empty;
    public string NetworkModuleId { get; private init; } = string.Empty;
    public bool OpenNetwork { get; private init; }
    public bool SkipUpdateCheck { get; private init; }

    public static TrackerLaunchOptions Parse(IReadOnlyList<string> arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var filePath = string.Empty;
        var openNetwork = false;
        var skipUpdateCheck = false;
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (argument.Equals("--network", StringComparison.OrdinalIgnoreCase))
            {
                openNetwork = true;
                continue;
            }
            if (argument.Equals("--skip-update-check", StringComparison.OrdinalIgnoreCase))
            {
                skipUpdateCheck = true;
                continue;
            }
            if (argument.StartsWith("--", StringComparison.Ordinal) && index + 1 < arguments.Count)
            {
                values[argument[2..]] = arguments[++index];
                continue;
            }
            if (string.IsNullOrWhiteSpace(filePath) &&
                (Path.GetExtension(argument).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                 Path.GetExtension(argument).Equals(".mmrtsav", StringComparison.OrdinalIgnoreCase)))
            {
                filePath = argument;
            }
        }

        return new TrackerLaunchOptions
        {
            FilePath = values.GetValueOrDefault("pack") ?? values.GetValueOrDefault("save") ?? filePath,
            ServerAddress = values.GetValueOrDefault("server") ?? string.Empty,
            ServerPort = Integer(values, "port"),
            PlayerId = Integer(values, "player"),
            ArchipelagoGameName = values.GetValueOrDefault("game") ?? string.Empty,
            ArchipelagoSlotName = values.GetValueOrDefault("slot") ?? string.Empty,
            NetworkModuleId = values.GetValueOrDefault("mode") ?? string.Empty,
            OpenNetwork = openNetwork,
            SkipUpdateCheck = skipUpdateCheck,
        };
    }

    private static int? Integer(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var text) &&
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}

