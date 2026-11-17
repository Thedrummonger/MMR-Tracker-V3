using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.SpoilerLogHandling;
using MMR_Tracker_Core.NetCode;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.Building;
using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MMR_Tracker_Game_Banjo_Tooie;

/// <summary>
/// Identifies the Banjo-Tooie game assembly to the extension scanner. The first
/// Archipelago slot data is the authoritative seed source for this pack. The AP
/// world writes the requested options under <c>options</c> and generated values
/// (world costs, loading zones, silo costs, and hints) under <c>custom_bt_data</c>.
/// </summary>
public sealed class BanjoTooieGameAdapter : ITrackerConnectionSetup
{
    public string Id => "banjo-tooie";
    public IReadOnlyList<string> BuiltInConnections => ["archipelago"];
    public string ArchipelagoGameName => "Banjo-Tooie";

    public bool Supports(LogicPackDefinition pack) =>
        StringComparer.OrdinalIgnoreCase.Equals(pack.GameId, "banjo-tooie") ||
        StringComparer.OrdinalIgnoreCase.Equals(pack.Id, "banjo-tooie-ap");

    public void ConfigureConnection(TrackerConnection connection)
    {
        if (connection is not ArchipelagoConnection archipelago) return;
        archipelago.Options.GameName = ArchipelagoGameName;
        archipelago.Connected += ApplySlotData;
    }

    private void ApplySlotData(TrackerArchipelagoConnected connected)
    {
        var snapshot = connected.Snapshot;
        if (!StringComparer.OrdinalIgnoreCase.Equals(snapshot.GameName, ArchipelagoGameName)) return;
        var pack = connected.Pack;
        var import = ImportSlotData(pack, snapshot.SlotData, "Archipelago slot data");
        import = ApplySessionData(pack, import, snapshot);

        // Banjo's slot data supplies seed setup, not progress. Preserve manual
        // tracking and replace the previous room's network placements and pools.
        var session = connected.Runtime.CaptureSave().Session;
        foreach (var id in session.LocationPlacements
                     .Where(x => x.Value.Provenance == FactProvenance.NetworkSlotData)
                     .Select(x => x.Key).ToArray())
            session.LocationPlacements.Remove(id);
        session.ItemAdjustments.Clear();
        foreach (var pair in import.StartingItems) session.ItemAdjustments.Add(pair.Key, pair.Value);
        session.StartingItemsConfigured = true;
        session.LocationPoolModes.Clear();
        foreach (var pair in import.LocationPoolModes) session.LocationPoolModes.Add(pair.Key, pair.Value);
        session.EntrancePoolModes.Clear();
        foreach (var pair in import.EntrancePoolModes) session.EntrancePoolModes.Add(pair.Key, pair.Value);
        session.EmptyLocations.Clear();
        session.EmptyLocations.UnionWith(import.EmptyLocations);

        var runtime = new InstanceContainer(session);
        var update = runtime.GenerateInstance(pack, import.Configuration, import.ResolvedFacts);
        if (!update.Success) throw new InvalidOperationException(string.Join(Environment.NewLine, update.Diagnostics));
        connected.Runtime = runtime;
        connected.ImportedSource = $"Archipelago slot data ({snapshot.Seed})";
        connected.Warnings = import.Warnings;
    }

    public TrackerImportDefinition ImportSlotData(
        LogicPackDefinition pack,
        IReadOnlyDictionary<string, object> slotData,
        string? sourceName = null)
    {
        if (!Supports(pack))
            throw new InvalidDataException($"The Banjo-Tooie adapter cannot import slot data for pack '{pack.Id}'.");

        var import = new SeedImportBuilder(pack.Id, sourceName ?? "Archipelago slot data");
        var warnings = import.Warnings;
        var options = import.Options;
        var optionData = MapValue(slotData.GetValueOrDefault("options"));
        foreach (var definition in pack.Options)
        {
            if (!optionData.TryGetValue(definition.Id, out var raw)) continue;
            if (TryOptionValue(definition, raw, out var value)) options[definition.Id] = value!;
            else warnings.Add($"Could not parse Archipelago option '{definition.Id}' from slot data.");
        }

        var facts = import.Facts;
        var custom = MapValue(slotData.GetValueOrDefault("custom_bt_data"));
        var locationPoolModes = ApplyLocationPoolModes(pack, optionData, warnings);
        ApplyWorldCosts(pack, MapValue(custom.GetValueOrDefault("world_requirements")), facts, warnings);
        ApplySiloCosts(pack, MapValue(custom.GetValueOrDefault("jamjars_siloname_costs")), facts, warnings);
        ApplyEntrances(
            pack,
            optionData,
            MapValue(custom.GetValueOrDefault("loading_zones")),
            import);
        var hintTexts = ApplyHints(pack, MapValue(custom.GetValueOrDefault("hints")), warnings);

        import.HintTexts = hintTexts.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        import.LocationPoolModes = locationPoolModes.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        if (options.GetValueOrDefault("victory_condition") is ChoiceOptionValue goal)
        {
            foreach (var location in pack.BaseWorld.Areas.SelectMany(x => x.Locations)
                         .Where(x => x.Tags.Any(tag => tag.StartsWith("pool-goal:", StringComparison.Ordinal))))
                import.LocationPoolModes[location.Id] = location.Tags.Contains($"pool-goal:{goal.Value}")
                    ? RandomizedState.Randomized : RandomizedState.ForcedJunk;
        }
        return import.Build();
    }

    public TrackerImportDefinition ApplySessionData(
        LogicPackDefinition pack,
        TrackerImportDefinition import,
        TrackerArchipelagoSnapshot snapshot)
    {
        var placements = import.ResolvedFacts.LocationPlacements.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        var locations = pack.BaseWorld.Areas.SelectMany(x => x.Locations)
            .SelectMany(location => location.NetworkIds.Select(id => (id, location)))
            .GroupBy(x => x.id).ToDictionary(x => x.Key, x => x.First().location);
        foreach (var item in snapshot.ScoutedLocations)
        {
            if (!locations.TryGetValue(item.LocationId.ToString(CultureInfo.InvariantCulture), out var location)) continue;
            var name = FirstNonEmpty(item.ItemName, item.ItemDisplayName);
            var sameGame = string.IsNullOrEmpty(item.ItemGame) ||
                StringComparer.OrdinalIgnoreCase.Equals(item.ItemGame, ArchipelagoGameName);
            var itemId = sameGame ? ResolveItemId(pack, item.ItemId, name) : null;
            var player = snapshot.Players.FirstOrDefault(x => x.Slot == item.Player);
            placements[location.Id] = new LocationPlacementReference
            {
                Item = itemId is not null
                    ? TrackerItemReference.Compiled(itemId, pack.Id, pack.GameId)
                    : TrackerItemReference.AdHoc(TrackerArchipelagoProtocol.ProviderId,
                        item.ItemId.ToString(CultureInfo.InvariantCulture), name, item.ItemGame, ["item"]),
                Recipient = new TrackerPlayerReference
                {
                    ProviderId = TrackerArchipelagoProtocol.ProviderId,
                    SessionId = string.IsNullOrWhiteSpace(snapshot.Seed)
                        ? $"{snapshot.GameName}:{snapshot.Team}:{snapshot.LocalPlayer}" : snapshot.Seed,
                    PlayerId = item.Player.ToString(CultureInfo.InvariantCulture),
                    Name = FirstNonEmpty(player?.Alias ?? "", player?.Name ?? "", $"Player {item.Player}"),
                    GameId = player?.Game ?? item.ItemGame,
                    IsLocal = item.Player == snapshot.LocalPlayer,
                },
                Provenance = FactProvenance.NetworkSlotData,
            };
        }

        return import with
        {
            ResolvedFacts = import.ResolvedFacts with { LocationPlacements = placements },
        };
    }

    private static void ApplyWorldCosts(
        LogicPackDefinition pack,
        IReadOnlyDictionary<string, object> values,
        Dictionary<string, ResolvedFact> facts,
        List<string> warnings)
    {
        if (values.Count == 0) return;
        var definitions = pack.ResolvedFactDefinitions.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var index = 1;
        foreach (var value in values.Values)
        {
            var id = $"BT_FACT_WORLD_{index++}_COST";
            if (!definitions.ContainsKey(id)) continue;
            if (!TryLong(value, out var cost))
            {
                warnings.Add($"Could not parse Archipelago world requirement '{value}'.");
                continue;
            }
            facts[id] = NumberFact(cost);
        }
    }

    private static void ApplySiloCosts(
        LogicPackDefinition pack,
        IReadOnlyDictionary<string, object> values,
        Dictionary<string, ResolvedFact> facts,
        List<string> warnings)
    {
        var definitions = pack.ResolvedFactDefinitions.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var pair in values)
        {
            if (!TryLong(pair.Value, out var cost))
            {
                warnings.Add($"Could not parse Archipelago silo cost '{pair.Key}'.");
                continue;
            }
            var suffix = Key(pair.Key);
            var id = definitions.Keys.FirstOrDefault(x =>
                x.StartsWith("BT_FACT_SILO_COST_", StringComparison.Ordinal) &&
                Key(x["BT_FACT_SILO_COST_".Length..]).Equals(suffix, StringComparison.Ordinal));
            if (id is not null) facts[id] = NumberFact(cost);
        }
    }

    private static void ApplyEntrances(
        LogicPackDefinition pack,
        IReadOnlyDictionary<string, object> options,
        IReadOnlyDictionary<string, object> values,
        SeedImportBuilder import)
    {
        var entrances = pack.BaseWorld.Areas.SelectMany(area => area.Entrances)
            .ToDictionary(x => x.Id, StringComparer.Ordinal);
        var loadingZones = entrances.Values
            .SelectMany(entrance => entrance.Tags.Where(tag => tag.StartsWith("loading-zone:", StringComparison.Ordinal))
                .Select(tag => (Name: tag["loading-zone:".Length..], Entrance: entrance)))
            .ToDictionary(x => x.Name, x => x.Entrance, StringComparer.Ordinal);

        SetEntranceModes("randomize_world_entrance_loading_zones", "world-loading-zone");
        SetEntranceModes("randomize_boss_loading_zones", "boss-loading-zone");
        foreach (var pair in values)
        {
            if (!loadingZones.TryGetValue(Key(pair.Key), out var source)) continue;
            if (import.EntrancePoolModes.GetValueOrDefault(source.Id, RandomizedState.Randomized) != RandomizedState.Randomized)
                continue;
            var tag = source.Tags.Contains("boss-loading-zone") ? "boss-loading-zone" : "world-loading-zone";
            if (!loadingZones.TryGetValue(Key(Scalar(pair.Value)), out var destination) || !destination.Tags.Contains(tag))
            {
                import.Warnings.Add($"Unknown Archipelago entrance destination '{pair.Value}' for '{pair.Key}'.");
                continue;
            }
            Bind(source, destination);
            Bind(entrances[destination.ReverseEntranceId!], entrances[source.ReverseEntranceId!]);
        }

        void Bind(EntranceDefinition source, EntranceDefinition destination)
        {
            import.BindEntrance(source.Id, destination.TargetAreaId!, destination.Id);
            import.EntrancePoolModes[source.Id] = RandomizedState.Randomized;
        }

        void SetEntranceModes(string optionId, string tag)
        {
            if (!options.TryGetValue(optionId, out var raw)) return;
            if (!TryBool(raw, out var randomized))
            {
                import.Warnings.Add($"Could not parse Archipelago entrance pool option '{optionId}'.");
                return;
            }

            foreach (var entrance in entrances.Values.Where(x => x.CanShuffle && x.Tags.Contains(tag)))
                import.EntrancePoolModes[entrance.Id] = randomized
                    ? RandomizedState.Randomized
                    : RandomizedState.Unrandomized;
        }
    }

    private static IReadOnlyDictionary<string, RandomizedState> ApplyLocationPoolModes(
        LogicPackDefinition pack,
        IReadOnlyDictionary<string, object> options,
        List<string> warnings)
    {
        var modes = new Dictionary<string, RandomizedState>(StringComparer.Ordinal);
        var locations = pack.BaseWorld.Areas
            .SelectMany(area => area.Locations)
            .Where(location => location.Tags.Any(tag => tag.StartsWith("pool-option:", StringComparison.Ordinal)))
            .ToArray();

        foreach (var group in locations.GroupBy(
                     location => location.Tags.First(tag => tag.StartsWith("pool-option:", StringComparison.Ordinal))["pool-option:".Length..],
                     StringComparer.Ordinal))
        {
            if (!options.TryGetValue(group.Key, out var raw)) continue;
            if (!TryBool(raw, out var randomized))
            {
                warnings.Add($"Could not parse Archipelago pool option '{group.Key}'.");
                continue;
            }
            foreach (var location in group)
            {
                if (randomized)
                {
                    // An explicit AP value must override the pack's default
                    // state.  Packs are exported from a structural superset and
                    // may therefore have generation-default overrides for this
                    // same group.
                    modes[location.Id] = RandomizedState.Randomized;
                }
                else
                {
                    // A location without deterministic vanilla data is not an
                    // unrandomized reward; it is outside the active pool.
                    modes[location.Id] = location.OriginalItemId is null
                        ? RandomizedState.ForcedJunk
                        : RandomizedState.Unrandomized;
                }
            }
        }

        return modes;
    }

    private static IReadOnlyDictionary<string, string> ApplyHints(
        LogicPackDefinition pack,
        IReadOnlyDictionary<string, object> values,
        List<string> warnings)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var locations = pack.BaseWorld.Areas
            .SelectMany(x => x.Locations)
            .SelectMany(x => x.NetworkIds.Select(networkId => (networkId, x.Id)))
            .GroupBy(x => x.networkId, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Select(y => y.Id).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        foreach (var pair in values)
        {
            var text = MapValue(pair.Value).GetValueOrDefault("text");
            if (text is null) continue;
            var locationIds = locations.GetValueOrDefault(pair.Key) ?? [];
            if (locationIds.Length == 1) result[locationIds[0]] = Scalar(text);
            else if (locationIds.Length == 0) warnings.Add($"Ignored unknown Banjo-Tooie hint location '{pair.Key}'.");
        }
        return result;
    }

    private static bool TryOptionValue(OptionDefinition definition, object raw, out OptionValue? value)
    {
        value = null;
        switch (definition)
        {
            case BooleanOptionDefinition:
                if (!TryBool(raw, out var boolean)) return false;
                value = new BooleanOptionValue(boolean);
                return true;
            case NumberOptionDefinition:
                if (!TryLong(raw, out var number)) return false;
                value = new NumberOptionValue(number);
                return true;
            case ChoiceOptionDefinition choice:
                var text = Scalar(raw);
                var selected = choice.Choices.FirstOrDefault(x =>
                    Key(x.Value) == Key(text) || Key(x.Name) == Key(text));
                if (selected is null && TryLong(raw, out var index) && index >= 0 && index < choice.Choices.Count)
                    selected = choice.Choices[(int)index];
                if (selected is null) return false;
                value = new ChoiceOptionValue(selected.Value);
                return true;
            default:
                return false;
        }
    }

    private static ResolvedFact NumberFact(long value) => new()
    {
        Value = new NumberOptionValue(value),
        Provenance = FactProvenance.NetworkSlotData,
    };

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? string.Empty;

    private static string? ResolveItemId(LogicPackDefinition pack, long networkId, string name)
    {
        var network = networkId.ToString(CultureInfo.InvariantCulture);
        return pack.BaseWorld.Items.FirstOrDefault(x => x.NetworkIds.Contains(network, StringComparer.Ordinal))?.Id
            ?? pack.BaseWorld.Items.FirstOrDefault(x =>
                Key(x.Id) == Key(name) || Key(x.Name) == Key(name))?.Id;
    }

    private static string Key(string value) => Regex.Replace(value ?? string.Empty, "[^A-Za-z0-9]+", "_")
        .Trim('_')
        .ToLowerInvariant();

    private static string Scalar(object? value)
    {
        if (value is null) return string.Empty;
        if (value is JsonElement element)
        {
            return element.ValueKind == JsonValueKind.String
                ? element.GetString() ?? string.Empty
                : element.ToString();
        }
        var valueProperty = value.GetType().GetProperty("Value");
        if (valueProperty is not null && value.GetType().Name.Contains("JValue", StringComparison.Ordinal))
            return Scalar(valueProperty.GetValue(value));
        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static bool TryLong(object? value, out long result)
    {
        if (value is JsonElement element && element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out result)) return true;
        return long.TryParse(Scalar(value), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    private static bool TryBool(object? value, out bool result)
    {
        if (value is bool boolean) { result = boolean; return true; }
        if (bool.TryParse(Scalar(value), out result)) return true;
        if (TryLong(value, out var number)) { result = number != 0; return true; }
        return false;
    }

    private static IReadOnlyDictionary<string, object> MapValue(object? value)
    {
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        if (value is null) return result;
        if (value is JsonElement element && element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject()) result[property.Name] = property.Value;
            return result;
        }
        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry pair in dictionary)
                if (pair.Key is not null) result[Scalar(pair.Key)] = pair.Value!;
            return result;
        }
        if (value is IEnumerable enumerable && value is not string)
        {
            foreach (var entry in enumerable)
            {
                var type = entry.GetType();
                var key = type.GetProperty("Key")?.GetValue(entry) ?? type.GetProperty("Name")?.GetValue(entry);
                var item = type.GetProperty("Value")?.GetValue(entry);
                if (key is not null && item is not null) result[Scalar(key)] = item;
            }
        }
        return result;
    }
}
