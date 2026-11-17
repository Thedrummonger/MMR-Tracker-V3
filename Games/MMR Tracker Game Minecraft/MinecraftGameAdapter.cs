using System.Globalization;
using System.Text.Json;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Building;
using MMR_Tracker_Core.NetCode;
using MMR_Tracker_Core.SpoilerLogHandling;
using MMR_Tracker_Core.TrackerObjects;
using Newtonsoft.Json.Linq;

namespace MMR_Tracker_Game_Minecraft;

public sealed class MinecraftGameAdapter : ITrackerConnectionSetup
{
    public const string GameId = "minecraft-neoforge";
    public const string ArchipelagoGameName = "Minecraft";
    public string Id => GameId;
    public IReadOnlyList<string> BuiltInConnections => ["archipelago"];
    public bool Supports(LogicPackDefinition pack) => pack.GameId == GameId;

    public void ConfigureConnection(TrackerConnection connection)
    {
        if (connection is not ArchipelagoConnection ap) return;
        ap.Options.GameName = ArchipelagoGameName;
        ap.Connected += ApplySlotData;
    }

    private void ApplySlotData(TrackerArchipelagoConnected connected)
    {
        var import = ImportSessionData(connected.Pack, connected.Snapshot);
        var session = connected.Runtime.CaptureSession();
        // AP owns advancement progress. Structure discoveries and tracker-only checks remain manual.
        foreach (var location in connected.Pack.BaseWorld.Areas.SelectMany(area => area.Locations).Where(location => location.NetworkIds.Count > 0))
        {
            session.CheckedLocations.Remove(location.Id);
            session.MarkedLocations.Remove(location.Id);
            session.LocationPlacements.Remove(location.Id);
            session.EmptyLocations.Remove(location.Id);
            session.EmptyLocationSources.Remove(location.Id);
        }
        session.ItemAdjustments.Clear();
        session.StartingItemsConfigured = true;
        foreach (var pair in import.LocationPoolModes) session.LocationPoolModes[pair.Key] = pair.Value;
        foreach (var pair in import.EntrancePoolModes) session.EntrancePoolModes[pair.Key] = pair.Value;
        foreach (var pair in import.ResolvedFacts.EntranceBindings)
        {
            if (!session.PendingEntranceBindings.TryGetValue(pair.Key, out var previous) || previous == pair.Value) continue;
            session.EntranceBindings.Remove(pair.Key);
            session.PendingEntranceBindings.Remove(pair.Key);
            session.EntranceDestinationIds.Remove(pair.Key);
            session.MarkedEntrances.Remove(pair.Key);
        }
        var runtime = new InstanceContainer(session);
        var result = runtime.GenerateInstance(connected.Pack, import.Configuration, import.ResolvedFacts);
        if (!result.Success) throw new InvalidDataException(string.Join(Environment.NewLine, result.Diagnostics));
        connected.Runtime = runtime;
        connected.ImportedSource = import.SourceName;
        connected.Warnings = import.Warnings;
    }

    public TrackerImportDefinition ImportSlotData(LogicPackDefinition pack, IReadOnlyDictionary<string, object> slotData) =>
        ReadSlotData(pack, slotData).Build();

    private static SeedImportBuilder ReadSlotData(LogicPackDefinition pack, IReadOnlyDictionary<string, object> slotData)
    {
        JToken? Value(string name) => !slotData.TryGetValue(name, out var value) || value is null ? null :
            value is JsonElement element ? JToken.Parse(element.GetRawText()) : JToken.FromObject(value);
        bool Flag(string name, bool fallback = false) => Value(name)?.Value<bool>() ?? fallback;

        var import = new SeedImportBuilder(pack.Id, $"Archipelago slot data ({Value("seed_name")})");
        foreach (var option in pack.Options)
        {
            var value = Value(option.Id);
            if (value is null) continue;
            import.Options[option.Id] = option switch
            {
                BooleanOptionDefinition => new BooleanOptionValue(value.Value<bool>()),
                NumberOptionDefinition => new NumberOptionValue(value.Value<long>()),
                ChoiceOptionDefinition choice => new ChoiceOptionValue(value.Type == JTokenType.Integer
                    ? choice.Choices[value.Value<int>()].Value : value.Value<string>()!),
                _ => throw new InvalidDataException($"Unsupported Minecraft option '{option.Id}'."),
            };
        }
        if (!import.Options.ContainsKey("required_bosses") && Value("bosses_to_defeat") is { } bossesValue)
        {
            var bosses = (ChoiceOptionDefinition)pack.Options.Single(option => option.Id == "required_bosses");
            import.Options["required_bosses"] = new ChoiceOptionValue(bosses.Choices[bossesValue.Value<int>()].Value);
        }
        if (Value("egg_shards_available") is { } available && import.Options.GetValueOrDefault("egg_shards_required") is NumberOptionValue required)
            import.Options["egg_shards_required"] = new NumberOptionValue(Math.Min(required.Value, available.Value<long>()));

        var requiredBosses = (import.Options.GetValueOrDefault("required_bosses") as ChoiceOptionValue)?.Value ?? "ender_dragon";
        var excludedTags = new HashSet<string>();
        if (!Flag("include_hard_advancements")) excludedTags.Add("hard");
        if (!Flag("include_unreasonable_advancements")) excludedTags.Add("unreasonable");
        if (!Flag("include_postgame_advancements"))
        {
            if (requiredBosses is "ender_dragon" or "both") excludedTags.Add("ender_dragon");
            if (requiredBosses is "wither" or "both") excludedTags.Add("wither");
        }
        var excluded = Value("exclude_locations")?.Values<string>().ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (var location in pack.BaseWorld.Areas.SelectMany(area => area.Locations).Where(location => location.NetworkIds.Count > 0))
            import.LocationPoolModes[location.Id] = location.Tags.Overlaps(excludedTags) || excluded.Contains(location.Id)
                ? RandomizedState.ForcedJunk : RandomizedState.Randomized;

        var entrances = pack.BaseWorld.Areas.SelectMany(area => area.Entrances).Where(entrance => entrance.CanShuffle).ToArray();
        var destinations = entrances.ToDictionary(entrance => entrance.TargetAreaId!, StringComparer.Ordinal);
        var structures = Value("structures") as JObject;
        foreach (var entrance in entrances)
        {
            var target = structures?[entrance.Id]?.Value<string>();
            var targetArea = target is null ? entrance.TargetAreaId! : $"Structure entrance: {target}";
            import.EntrancePoolModes[entrance.Id] = Flag("shuffle_structures", true) || targetArea != entrance.TargetAreaId
                ? RandomizedState.Randomized : RandomizedState.Unrandomized;
            if (target is null) continue;
            if (destinations.TryGetValue(targetArea, out var destination))
                import.BindEntrance(entrance.Id, targetArea, destination.Id);
            else
                import.Warnings.Add($"Unknown Minecraft structure '{target}' at '{entrance.Id}'; assign it in the entrance tracker.");
        }
        return import;
    }

    public TrackerImportDefinition ImportSessionData(LogicPackDefinition pack, TrackerArchipelagoSnapshot snapshot)
    {
        var import = ReadSlotData(pack, snapshot.SlotData);
        var locations = pack.BaseWorld.Areas.SelectMany(area => area.Locations)
            .SelectMany(location => location.NetworkIds.Select(id => (id, location)))
            .ToDictionary(entry => entry.id, entry => entry.location);
        var items = pack.BaseWorld.Items.SelectMany(item => item.NetworkIds.Select(id => (id, item)))
            .ToDictionary(entry => entry.id, entry => entry.item);
        foreach (var scout in snapshot.ScoutedLocations)
        {
            if (!locations.TryGetValue(scout.LocationId.ToString(CultureInfo.InvariantCulture), out var location)) continue;
            var player = snapshot.Players.FirstOrDefault(player => player.Slot == scout.Player);
            var game = string.IsNullOrEmpty(scout.ItemGame) ? player?.Game ?? ArchipelagoGameName : scout.ItemGame;
            var itemId = scout.ItemId.ToString(CultureInfo.InvariantCulture);
            var name = string.IsNullOrEmpty(scout.ItemName) ? scout.ItemDisplayName : scout.ItemName;
            import.LocationPlacements[location.Id] = new()
            {
                Item = game == ArchipelagoGameName && items.TryGetValue(itemId, out var item)
                    ? TrackerItemReference.Compiled(item.Id, pack.Id, pack.GameId)
                    : TrackerItemReference.External(TrackerArchipelagoProtocol.ProviderId, game, itemId, name, ["item"], [itemId]),
                Recipient = new()
                {
                    ProviderId = TrackerArchipelagoProtocol.ProviderId,
                    SessionId = string.IsNullOrWhiteSpace(snapshot.Seed) ? $"{snapshot.GameName}:{snapshot.Team}:{snapshot.LocalPlayer}" : snapshot.Seed,
                    PlayerId = scout.Player.ToString(CultureInfo.InvariantCulture),
                    Name = string.IsNullOrEmpty(player?.Alias) ? player?.Name ?? $"Player {scout.Player}" : player.Alias,
                    GameId = game,
                    IsLocal = scout.Player == snapshot.LocalPlayer,
                },
                Provenance = FactProvenance.NetworkSlotData,
            };
        }
        return import.Build();
    }
}
