using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MMR_Tracker_Game_MMR;

internal sealed class MmrSpoilerDocument
{
    public JsonElement Settings { get; private set; }
    public List<(string Source, string Destination, int? DestinationId)> Entrances { get; } = [];
    public List<(string Location, string Item, int? LocationId, bool Junk)> Locations { get; } = [];
    public List<string> BlitzItems { get; } = [];
    public List<string> RandomStartingItems { get; } = [];
    public List<(string Name, int Cost)> Prices { get; } = [];
    public Dictionary<string, string> Gibdos { get; } = [];
    public Dictionary<string, string> Hints { get; } = [];

    public static MmrSpoilerDocument Read(string text)
    {
        var result = new MmrSpoilerDocument();
        if (text.TrimStart().StartsWith('{'))
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            result.Settings = root.GetProperty("Settings").Clone();
            if (root.TryGetProperty("DungeonEntrances", out var entrances))
                foreach (var entrance in entrances.EnumerateArray())
                    result.Entrances.Add((entrance.GetProperty("Entrance").GetString()!, entrance.GetProperty("Destination").GetString()!,
                        entrance.TryGetProperty("DestinationId", out var destinationId) && destinationId.ValueKind == JsonValueKind.Number ? destinationId.GetInt32() : null));
            if (root.TryGetProperty("Items", out var items))
                foreach (var region in items.EnumerateObject())
                    foreach (var item in region.Value.EnumerateArray())
                        result.Locations.Add((item.GetProperty("Location").GetString()!, item.GetProperty("Item").GetString()!,
                            item.TryGetProperty("NewLocationId", out var locationId) && locationId.ValueKind == JsonValueKind.Number ? locationId.GetInt32() : null,
                            item.TryGetProperty("IsLocationJunked", out var junk) && junk.GetBoolean()));
            ReadItems("BlitzExtraItems", result.BlitzItems);
            ReadItems("RandomStartingItems", result.RandomStartingItems);
            if (root.TryGetProperty("Prices", out var prices))
                foreach (var price in prices.EnumerateArray()) result.Prices.Add((price.GetProperty("Name").GetString()!, price.GetProperty("Cost").GetInt32()));
            if (root.TryGetProperty("GibdoRequirements", out var gibdos))
                foreach (var gibdo in gibdos.EnumerateArray()) result.Gibdos[gibdo.GetProperty("Gibdo").GetString()!] = gibdo.GetProperty("Requirement").GetString()!;
            if (root.TryGetProperty("GossipHints", out var hints) && hints.ValueKind == JsonValueKind.Object)
                foreach (var hint in hints.EnumerateObject()) result.Hints[hint.Name] = hint.Value.GetString()!;
            return result;

            void ReadItems(string name, List<string> target)
            {
                if (root.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array)
                    target.AddRange(values.EnumerateArray().Select(x => x.GetString()!));
            }
        }

        var settingsStart = text.IndexOf("Settings:", StringComparison.Ordinal);
        if (settingsStart < 0) throw new FormatException("The MMR spoiler has no settings block.");
        var jsonStart = text.IndexOf('{', settingsStart);
        if (jsonStart < 0) throw new FormatException("The MMR settings block is not JSON.");
        var jsonBytes = Encoding.UTF8.GetBytes(text[jsonStart..]);
        var reader = new Utf8JsonReader(jsonBytes);
        using (var settings = JsonDocument.ParseValue(ref reader)) result.Settings = settings.RootElement.Clone();
        var section = "";
        foreach (var raw in Encoding.UTF8.GetString(jsonBytes.AsSpan((int)reader.BytesConsumed)).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line == "Blitz Starting Items") { section = "blitz"; continue; }
            if (line == "Random Starting Items") { section = "starting"; continue; }
            if (line == "Playthrough") break;
            if (Regex.IsMatch(line, @"^Entrance\s+Destination$")) { section = "entrances"; continue; }
            if (Regex.IsMatch(line, @"^Location\s+Item$")) { section = "locations"; continue; }
            if (Regex.IsMatch(line, @"^Name\s+Cost$")) { section = "prices"; continue; }
            if (Regex.IsMatch(line, @"^Gibdo\s+Required Item$")) { section = "gibdos"; continue; }
            if (Regex.IsMatch(line, @"^Gossip Stone\s+Message$")) { section = "hints"; continue; }
            if (section == "blitz") { result.BlitzItems.Add(line); continue; }
            if (section == "starting") { result.RandomStartingItems.Add(line); continue; }
            var pair = line.Split("->", 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2) continue;
            switch (section)
            {
                case "entrances": result.Entrances.Add((pair[0], pair[1], null)); break;
                case "locations": result.Locations.Add((pair[0].StartsWith("- ") ? pair[0][2..] : pair[0], pair[1].TrimEnd('*', '^'), null, pair[0].StartsWith("- "))); break;
                case "prices": result.Prices.Add((pair[0], int.Parse(pair[1]))); break;
                case "gibdos": result.Gibdos[pair[0]] = pair[1]; break;
                case "hints": result.Hints[pair[0]] = pair[1]; break;
            }
        }
        return result;
    }
}
