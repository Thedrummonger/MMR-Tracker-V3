using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.Logic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using TDMUtils;

namespace MMR_Tracker_Core;

/// <summary>A tracker snapshot, including the baseline used when removing an imported spoiler.</summary>
public record TrackerState
{
    public TrackerSaveDefinition CoreSave { get; init; } = new();
    public TrackerSaveDefinition? PreImportSave { get; init; }
    public string? ImportedSpoilerSource { get; init; }
}

/// <summary>A saved tracker: pack identity, logic settings, imported seed data, and recorded progress.</summary>
public sealed record TrackerSaveDefinition
{
    public string PackId { get; init; } = string.Empty;
    public string PackVersion { get; init; } = string.Empty;
    public LogicConfiguration Configuration { get; init; } = new();
    public ResolvedSeedFacts ResolvedFacts { get; init; } = new();
    public TrackerSessionState Session { get; init; } = new();
}

/// <summary>A save/restore snapshot of progress. Live assignments belong to location and entrance objects.</summary>
public sealed class TrackerSessionState
{
    public HashSet<string> CheckedLocations { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> MarkedLocations { get; init; } = new(StringComparer.Ordinal);
    [JsonPropertyName("locationItems")]
    public Dictionary<string, LocationPlacementReference> LocationPlacements { get; init; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Locations the user explicitly resolved as containing no tracked item. This is
    /// separate from a missing assignment, which means the UI still needs to ask.
    /// </summary>
    public HashSet<string> EmptyLocations { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, FactProvenance> EmptyLocationSources { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Starting inventory counts, not collected-location or network awards.</summary>
    public Dictionary<string, int> ItemAdjustments { get; init; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Distinguishes a new tracker (which receives the pack's default starting pool)
    /// from an imported or edited tracker whose starting pool is authoritative, even
    /// when that pool is empty.
    /// </summary>
    public bool StartingItemsConfigured { get; set; }
    public Dictionary<string, TrackerItemReceiptReference> ReceivedItems { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> ManualEvents { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> EntranceBindings { get; init; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Optional destination-entrance identity paired with an active or pending target
    /// area. This is presentation evidence and does not replace the graph binding.
    /// </summary>
    public Dictionary<string, string> EntranceDestinationIds { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> MarkedEntrances { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> PendingEntranceBindings { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, RandomizedState> EntrancePoolModes { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, RandomizedState> LocationPoolModes { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> StarredLocations { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> HiddenLocations { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> HintTexts { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> StarredEntrances { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> HiddenEntrances { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> LocationNames { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> EntranceNames { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> ItemNames { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> AreaNames { get; init; } = new(StringComparer.Ordinal);

    public TrackerSessionState Copy() => new()
    {
        CheckedLocations = CheckedLocations.ToHashSet(),
        MarkedLocations = MarkedLocations.ToHashSet(),
        LocationPlacements = LocationPlacements.ToDictionary(),
        EmptyLocations = EmptyLocations.ToHashSet(),
        EmptyLocationSources = EmptyLocationSources.ToDictionary(),
        ItemAdjustments = ItemAdjustments.ToDictionary(),
        ReceivedItems = ReceivedItems.ToDictionary(),
        ManualEvents = ManualEvents.ToHashSet(),
        EntranceBindings = EntranceBindings.ToDictionary(),
        EntranceDestinationIds = EntranceDestinationIds.ToDictionary(),
        MarkedEntrances = MarkedEntrances.ToHashSet(),
        PendingEntranceBindings = PendingEntranceBindings.ToDictionary(),
        EntrancePoolModes = EntrancePoolModes.ToDictionary(),
        LocationPoolModes = LocationPoolModes.ToDictionary(),
        StarredLocations = StarredLocations.ToHashSet(),
        HiddenLocations = HiddenLocations.ToHashSet(),
        HintTexts = HintTexts.ToDictionary(),
        StarredEntrances = StarredEntrances.ToHashSet(),
        HiddenEntrances = HiddenEntrances.ToHashSet(),
        LocationNames = LocationNames.ToDictionary(),
        EntranceNames = EntranceNames.ToDictionary(),
        ItemNames = ItemNames.ToDictionary(),
        AreaNames = AreaNames.ToDictionary(),
        StartingItemsConfigured = StartingItemsConfigured,
    };
}

public static class LogicPackSerializer
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static string Serialize(LogicPackDefinition pack, bool indented = true)
    {
        var options = new JsonSerializerOptions(Options) { WriteIndented = indented };
        return JsonSerializer.Serialize(pack, options);
    }

    public static LogicPackDefinition Deserialize(string json) =>
        JsonSerializer.Deserialize<LogicPackDefinition>(json, Options)
        ?? throw new JsonException("The document did not contain a logic pack.");

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}

public static class TrackerSaveSerializer
{
    public static string SerializeState(TrackerState state, bool indented = false) =>
        JsonSerializer.Serialize(state, state.GetType(), new JsonSerializerOptions(LogicPackSerializer.Options)
        {
            WriteIndented = indented,
        });

    public static TrackerState DeserializeState(string json) => DeserializeState<TrackerState>(json);

    public static T DeserializeState<T>(string json) where T : TrackerState, new()
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().Any(x => x.Name.Equals("coreSave", StringComparison.OrdinalIgnoreCase))
            ? JsonSerializer.Deserialize<T>(json, LogicPackSerializer.Options)
                ?? throw new JsonException("The document did not contain a tracker state.")
            : new T { CoreSave = Deserialize(json) };
    }

    public static string ReadFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        if (text.TrimStart().StartsWith('{')) return text;
        return bytes.Length >= 2 && bytes[0] == 0x1f && bytes[1] == 0x8b
            ? SaveCompressor.Decompress(bytes)
            : SaveCompressor.Decompress(text);
    }

    public static void WriteFile(string path, string json, bool compressed)
    {
        if (compressed) File.WriteAllBytes(path, new SaveCompressor.CompressedFile(json).Bytes);
        else File.WriteAllText(path, json);
    }

    internal static TrackerSessionState CaptureSession(TrackerInstance Instance, CompiledWorld World)
    {
        var Save = new TrackerSessionState { StartingItemsConfigured = Instance.StartingItemsConfigured };
        foreach (var Location in Instance.LocationPool.Values.Cast<CheckableLocation>().Concat(Instance.HintPool.Values))
        {
            if (Location.CheckState == CheckState.Checked) Save.CheckedLocations.Add(Location.ID);
            if (Location.CheckState == CheckState.Marked) Save.MarkedLocations.Add(Location.ID);
            var Mode = Location.RandomizedState;
            if (Mode != World.DefaultTrackerState.LocationPoolModes.GetValueOrDefault(Location.ID, World.DefaultTrackerState.DefaultLocationPoolMode))
                Save.LocationPoolModes[Location.ID] = Mode;
            if (Location.Starred) Save.StarredLocations.Add(Location.ID);
            if (Location.Hidden) Save.HiddenLocations.Add(Location.ID);
            if (Location.DisplayName is { } Name) Save.LocationNames[Location.ID] = Name;
        }
        foreach (var Hint in Instance.HintPool.Values)
            if (Hint.HintText is not null) Save.HintTexts[Hint.ID] = Hint.HintText;
        foreach (var Location in Instance.LocationPool.Values)
        {
            if (Location.Randomizeditem.IsEmpty) Save.EmptyLocations.Add(Location.ID);
            if (Location.Randomizeditem.IsEmpty && Location.Randomizeditem.ItemSource != FactProvenance.Manual)
                Save.EmptyLocationSources[Location.ID] = Location.Randomizeditem.ItemSource;
            if (Location.Randomizeditem.Item is { } Item)
                Save.LocationPlacements[Location.ID] = new LocationPlacementReference
                {
                    Item = Item.Reference,
                    Recipient = Location.Randomizeditem.OwningPlayer?.Reference,
                    Provenance = Location.Randomizeditem.ItemSource,
                };
        }
        foreach (var Item in Instance.ItemPool.Values)
        {
            if (Item.AmountInStartingpool != 0) Save.ItemAdjustments[Item.ID] = Item.AmountInStartingpool;
            if (Item.DisplayName is { } Name) Save.ItemNames[Item.ID] = Name;
        }
        foreach (var Area in Instance.AreaPool.Values)
            if (Area.DisplayName is { } Name) Save.AreaNames[Area.ID] = Name;
        foreach (var Exit in Instance.ExitPool.Values)
        {
            if (Exit.RandomizedState != World.DefaultTrackerState.EntrancePoolModes.GetValueOrDefault(Exit.ID, World.DefaultTrackerState.DefaultEntrancePoolMode))
                Save.EntrancePoolModes[Exit.ID] = Exit.RandomizedState;
            if (Exit.Starred) Save.StarredEntrances.Add(Exit.ID);
            if (Exit.Hidden) Save.HiddenEntrances.Add(Exit.ID);
            if (Exit.DisplayName is { } Name) Save.EntranceNames[Exit.ID] = Name;
            if (Exit.CheckState == CheckState.Marked) Save.MarkedEntrances.Add(Exit.ID);
            if (Exit.DestinationExit?.Entrance is { } Destination) Save.EntranceDestinationIds[Exit.ID] = Destination.ID;
            var Area = Exit.DestinationExit?.Area;
            if (Area is null) continue;
            Save.PendingEntranceBindings[Exit.ID] = Area.ID;
            if (Exit.CheckState == CheckState.Checked) Save.EntranceBindings[Exit.ID] = Area.ID;
        }
        Save.ManualEvents.UnionWith(Instance.ManualEvents);
        foreach (var Receipt in Instance.ReceivedItems.Values) Save.ReceivedItems[Receipt.ID] = Receipt.Reference;
        return Save;
    }

    internal static ResolvedSeedFacts CaptureResolvedFacts(TrackerInstance Instance, ResolvedSeedFacts Facts)
    {
        var Items = new Dictionary<string, LocationPlacementReference>();
        var HintTexts = new Dictionary<string, string>();
        var HintedItems = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        foreach (var Location in Instance.LocationPool.Values)
        {
            if (Location.Randomizeditem.SpoilerLogGivenItem is { } Item)
                Items[Location.ID] = new LocationPlacementReference
                {
                    Item = Item.Reference,
                    Recipient = Location.Randomizeditem.SpoilerLogOwningPlayer?.Reference,
                    Provenance = Location.Randomizeditem.SpoilerLogItemSource,
                };
        }
        foreach (var Hint in Instance.HintPool.Values)
        {
            if (Hint.SpoilerHintText is not null) HintTexts[Hint.ID] = Hint.SpoilerHintText;
            if (Hint.ParsedHintData.Count > 0) HintedItems[Hint.ID] = Hint.ParsedHintData;
        }
        return Facts with
        {
            LocationPlacements = Items,
            HintTexts = HintTexts,
            HintedLocationItems = HintedItems,
            EntranceDestinationIds = Instance.ExitPool.Values.Where(x => x.SpoilerDefinedDestinationExit?.Entrance is not null)
                .ToDictionary(x => x.ID, x => x.SpoilerDefinedDestinationExit!.Entrance!.ID),
            EntranceBindings = Instance.ExitPool.Values.Where(x => x.SpoilerDefinedDestinationExit is not null)
                .ToDictionary(x => x.ID, x => x.SpoilerDefinedDestinationExit!.Area.ID),
        };
    }

    public static string Serialize(TrackerSaveDefinition save, bool indented = true)
    {
        var options = new JsonSerializerOptions(LogicPackSerializer.Options) { WriteIndented = indented };
        return JsonSerializer.Serialize(save, options);
    }

    public static TrackerSaveDefinition Deserialize(string json)
    {
        return JsonSerializer.Deserialize<TrackerSaveDefinition>(json, LogicPackSerializer.Options)
            ?? throw new JsonException("The document did not contain a tracker save.");
    }
}
