using System.Text.Json;
using MMR_Tracker_Core.Building;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.SpoilerLogHandling;
using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.NetCode;

namespace MMR_Tracker_Game_OOTRR;

/// <summary>Seed setup only. Progress, inventory, solving and undo stay in Core.</summary>
public sealed class OotrrGameAdapter : ITrackerSpoilerImporter, ITrackerConnectionSetup
{
    public string Id => "ootrr.seed";
    public string FileTypeName => "OoTRR Seed";
    public IReadOnlyList<string> FileExtensions => ["ootrr"];
    public IReadOnlyList<string> BuiltInConnections => [];
    public bool Supports(LogicPackDefinition pack) => pack.Id == "ootrr" && pack.GameId == "ootrr";

    public bool CanImport(LogicPackDefinition pack, string text, string? sourceName = null)
    {
        if (!Supports(pack)) return false;
        try
        {
            using var json = JsonDocument.Parse(text);
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String && format.GetString() == "ootrr-seed";
        }
        catch (JsonException) { return false; }
    }

    public TrackerImportDefinition Import(LogicPackDefinition pack, string text, string? sourceName = null)
    {
        if (!Supports(pack)) throw new ArgumentException("Load the OoTRR logic pack before importing this seed.", nameof(pack));
        using var seed = new OotrrSeedDocument(text);
        var import = new SeedImportBuilder(pack.Id, sourceName ?? $"OoTRR seed {seed.Seed}");
        var settings = OotrrSettings.Decode(seed.Settings, import.Warnings);
        var definitions = pack.BaseWorld.Areas.SelectMany(a => a.Locations).ToDictionary(l => l.Id, StringComparer.Ordinal);
        var itemIds = pack.BaseWorld.Items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var location in definitions.Values)
            import.LocationPoolModes[location.Id] = location.OriginalItemId is null ? RandomizedState.ForcedJunk : RandomizedState.Unrandomized;
        foreach (var area in pack.BaseWorld.Areas)
            foreach (var entrance in area.Entrances)
                import.EntrancePoolModes[entrance.Id] = RandomizedState.Unrandomized;
        ApplyLogicOptions(pack, settings, import);
        foreach (var (location, reward) in seed.Placements)
        {
            if (!definitions.ContainsKey(location)) throw new FormatException($"OoTRR location '{location}' is not supported by this pack version.");
            Assign(location, reward, RandomizedState.Randomized);
        }
        ApplyShops(seed, settings, definitions, import);
        ApplyStartingItems(seed, settings, definitions, import);
        ApplyEntrances(seed, settings, import);
        import.SetFact("ootrr:seed", new ChoiceOptionValue(seed.Seed), FactProvenance.SpoilerLog);
        import.SetFact("ootrr:checksum", new ChoiceOptionValue(seed.Checksum), FactProvenance.SpoilerLog);
        // Retain the validated native document for the API's seed-dependent detection rules.
        import.SetFact("ootrr:seed-file", new ChoiceOptionValue(text), FactProvenance.SpoilerLog);
        return import.Build();

        void Assign(string location, string reward, RandomizedState mode)
        {
            if (!itemIds.Contains(reward)) throw new FormatException($"OoTRR item '{reward}' at '{location}' is not supported by this pack version.");
            import.LocationPoolModes[location] = mode;
            import.LocationPlacements[location] = new LocationPlacementReference
            {
                Item = TrackerItemReference.Compiled(reward, "ootrr", "ootrr"), Provenance = FactProvenance.SpoilerLog,
            };
        }
    }

    private static void ApplyLogicOptions(LogicPackDefinition pack, Dictionary<string, JsonElement> settings, SeedImportBuilder import)
    {
        // v0.6.2 Plan::logic starts with logic/settings.json and applies these
        // overrides. Many similarly named UI options are explicitly not applied
        // by this release, so copying the UI schema wholesale would change logic.
        var effective = OotrrData.Metadata.GetProperty("logicDefaults").EnumerateObject()
            .Where(p => p.Value.ValueKind != JsonValueKind.Object).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        string Text(string id) => settings[id].GetString()!;
        bool Flag(string id) => settings[id].GetBoolean();
        void Set(string id, object value) => effective[id] = JsonSerializer.SerializeToElement(value);
        var forest = Text("open_forest");
        if (forest != "closed") Set("open_forest", forest);
        if (Flag("open_door_of_time")) Set("open_door_of_time", "open");
        if (Text("shuffle_smallkeys") is "any_dungeon" or "keysanity")
            foreach (var dungeon in new[] { "fire", "water", "spirit" }) Set(dungeon + "_key_layout", "shuffled");
        if (Flag("bombchus_in_logic")) Set("free_bombchu_drops", true);
        if (Text("open_kakariko") == "open" && forest != "closed")
        {
            Set("open_kakariko", "open");
            Set("skip_child_zelda", true);
        }
        if (Flag("anju_one_cucco")) Set("chicken_count", 1);
        if (Flag("big_poe_one")) Set("big_poe_count", 1);
        if (Text("zora_fountain") == "open") Set("zora_fountain", "open");
        if (Flag("jabu_open")) Set("jabu_open", true);
        Set("time_always_passes", Flag("time_always_passes"));
        if (Flag("skip_mask_quest")) Set("complete_mask_quest", true);
        if (Flag("plant_beans")) Set("plant_beans", true);
        if (Flag("gerudo_bridge_open")) Set("gerudo_bridge_open", true);
        if (Flag("shuffle_dungeon_rewards")) Set("medallion_gates", true);
        Set("skull_rules", Text("shuffle_skulltulas") == "off" ? "off" : "strict");
        Set("rock_spots", Text("shuffle_rocks") != "off" || Text("shuffle_grass") != "off" ? "on" : "off");
        Set("remake_pot_spots", Text("shuffle_pots") != "off" || Text("shuffle_crates") != "off" ? "on" : "off");
        Set("remake_free_spots", Text("shuffle_freestanding_items") == "all" ? "on" : "off");
        Set("potion_shop_checks", Flag("shuffle_potion_shop") ? "on" : "off");
        foreach (var definition in pack.Options.Concat<OptionDefinition>(pack.Tricks))
            if (effective.TryGetValue(definition.Id, out var value)) import.Options[definition.Id] = ToOption(value);
    }

    private static OptionValue ToOption(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False => new BooleanOptionValue(value.GetBoolean()),
        JsonValueKind.Number => new NumberOptionValue(value.GetInt64()),
        JsonValueKind.String => new ChoiceOptionValue(value.GetString()!),
        JsonValueKind.Array => new SetOptionValue { Mode = value.GetArrayLength() == 0 ? SetSelectionMode.None : SetSelectionMode.Specific, Values = value.EnumerateArray().Select(v => v.GetString()!).ToArray() },
        _ => throw new FormatException("Unsupported OoTRR setting value."),
    };

    private static void ApplyShops(OotrrSeedDocument seed, Dictionary<string, JsonElement> settings,
        Dictionary<string, LocationDefinition> locations, SeedImportBuilder import)
    {
        bool hasShops = seed.Root.TryGetProperty("shops", out var shops) && shops.GetRawText() != "{}";
        if (settings["shuffle_shops"].GetString() != "off" && !hasShops)
            throw new FormatException("This seed enables shopsanity but has no shop table; regenerate it with OoTRR 0.6.2.");
        if (settings["shuffle_shops"].GetString() == "off" && hasShops)
            throw new FormatException("This seed contains a shop table but its settings leave shops vanilla.");
        if (!hasShops) return;
        var expected = locations.Values.Where(l => l.FactIds.Any(f => f.StartsWith("shop:", StringComparison.Ordinal))).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        if (!expected.SetEquals(shops.EnumerateObject().Select(p => p.Name))) throw new FormatException("OoTRR seed must contain all 64 shop slots.");
        var bottle = OotrrData.Metadata.GetProperty("shops").GetProperty("bottle").EnumerateArray().Select(v => v.GetString()!).ToHashSet(StringComparer.Ordinal);
        var bombs = OotrrData.Metadata.GetProperty("shops").GetProperty("bombs").EnumerateArray().Select(v => v.GetString()!).ToHashSet(StringComparer.Ordinal);
        foreach (var p in shops.EnumerateObject())
        {
            var reward = p.Value.GetProperty("item").GetString()!;
            var price = p.Value.GetProperty("price").GetInt32();
            bool deal = p.Value.TryGetProperty("deal", out var d) && d.GetBoolean();
            if (price is < 1 or > 999) throw new FormatException($"Invalid price at {p.Name}.");
            if (deal)
            {
                if (seed.Placements.GetValueOrDefault(p.Name) != reward) throw new FormatException($"Shop deal at {p.Name} disagrees with its placement.");
            }
            else
            {
                // The pack's shelf overlay selects the native vanilla stock;
                // automatic-unrandomized collection stays in Core.
                import.SetFact($"shop:{p.Name}:stock", new ChoiceOptionValue(reward), FactProvenance.SpoilerLog);
                import.LocationPoolModes[p.Name] = RandomizedState.Unrandomized;
            }
            import.SetFact($"shop:{p.Name}:price", new NumberOptionValue(price), FactProvenance.SpoilerLog);
            import.SetFact($"shop:{p.Name}:bottle", new BooleanOptionValue(!deal && bottle.Contains(reward)), FactProvenance.SpoilerLog);
            import.SetFact($"shop:{p.Name}:bombs", new BooleanOptionValue(!deal && bombs.Contains(reward)), FactProvenance.SpoilerLog);
        }
    }

    private static void ApplyStartingItems(OotrrSeedDocument seed, Dictionary<string, JsonElement> settings,
        Dictionary<string, LocationDefinition> locations, SeedImportBuilder import)
    {
        var metadata = OotrrData.Metadata;
        var groups = new Dictionary<string, (string Item, int Count, string Strip)>(StringComparer.Ordinal);
        foreach (var value in settings["starting_items"].EnumerateArray())
        {
            var id = value.GetString()!;
            if (!metadata.GetProperty("startingItems").TryGetProperty(id, out var entry)) throw new FormatException($"Unknown starting item {id}.");
            var group = entry.GetProperty("group").GetString()!;
            var count = entry.GetProperty("count").GetInt32();
            if (!groups.TryGetValue(group, out var old) || old.Count < count)
                groups[group] = (entry.GetProperty("item").GetString()!, count, entry.GetProperty("strip").GetString()!);
        }
        foreach (var song in settings["starting_songs"].EnumerateArray())
        {
            if (!metadata.GetProperty("startingSongs").TryGetProperty(song.GetString()!, out var name)) throw new FormatException($"Unknown starting song {song}.");
            groups["song:" + song.GetString()] = (name.GetString()!, 1, "Unique");
        }
        foreach (var (_, (reward, count, strip)) in groups)
        {
            if (count <= 0) continue;
            import.StartingItems[reward] = import.StartingItems.GetValueOrDefault(reward) + count;
            if (strip is "Unique" or "Family")
            {
                int remaining = count;
                foreach (var location in locations.Values.Where(l => l.OriginalItemId == reward && !seed.Placements.ContainsKey(l.Id)))
                {
                    var rank = metadata.GetProperty("nativeTiers").TryGetProperty(location.Id, out var tier) ? tier.GetInt32() : 0;
                    if (remaining > 0 && rank < count)
                    {
                        import.LocationPoolModes[location.Id] = RandomizedState.ForcedJunk;
                        remaining--;
                    }
                }
            }
        }
        foreach (var p in metadata.GetProperty("items").EnumerateObject())
        {
            var kind = p.Value.GetProperty("kind").GetString();
            var setting = kind == "GanonBossKey" ? "shuffle_ganon_bosskey" : kind == "BossKey" ? "shuffle_bosskeys" : null;
            if (setting is not null && settings[setting].GetString() == "remove") import.StartingItems[p.Name] = 1;
        }
        var pool = settings["start_reward"].GetString() switch
        {
            "stone" => Stones,
            "medal" => Medallions,
            "any" => [.. Stones, .. Medallions],
            _ => [],
        };
        if (pool.Length > 0)
        {
            var reward = pool[(int)new OotrrRandom(seed.Seed + "/start reward").Below((ulong)pool.Length)];
            import.StartingItems[reward] = import.StartingItems.GetValueOrDefault(reward) + 1;
        }
    }

    private static readonly string[] Stones = ["Kokiri Emerald", "Goron Ruby", "Zora Sapphire"];
    private static readonly string[] Medallions = ["Forest Medallion", "Fire Medallion", "Water Medallion", "Shadow Medallion", "Spirit Medallion", "Light Medallion"];

    private static void ApplyEntrances(OotrrSeedDocument seed, Dictionary<string, JsonElement> settings, SeedImportBuilder import)
    {
        bool hasEntrances = seed.Root.TryGetProperty("entrances", out var entrances) && entrances.EnumerateObject().Any();
        if ((settings["shuffle_entrances"].GetString() != "off") != hasEntrances)
            throw new FormatException("The seed's entrance table disagrees with its entrance-shuffle setting.");
        if (!hasEntrances) return;
        var connections = OotrrData.Metadata.GetProperty("entrances").EnumerateArray().ToDictionary(v => v.GetProperty("name").GetString()!, StringComparer.Ordinal);
        var map = entrances.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        if (!connections.Keys.ToHashSet().SetEquals(map.Keys) || !connections.Keys.ToHashSet().SetEquals(map.Values))
            throw new FormatException("OoTRR dungeon entrance mapping is incomplete or is not a permutation.");
        foreach (var (source, target) in map)
        {
            var s = connections[source];
            var d = connections[target];
            Bind(s.GetProperty("entry"), d.GetProperty("entry"));
            Bind(d.GetProperty("exit"), s.GetProperty("exit"));
        }
        void Bind(JsonElement from, JsonElement to)
        {
            var sourceId = $"{from[0].GetString()} -> {from[1].GetString()}";
            var destinationId = $"{to[0].GetString()} -> {to[1].GetString()}";
            import.BindEntrance(sourceId, to[1].GetString()!, destinationId);
            import.EntrancePoolModes[sourceId] = RandomizedState.Randomized;
        }
    }
}

/// <summary>Deterministic start-reward choice from OoTRR's fnv/splitmix/xoshiro RNG.</summary>
internal sealed class OotrrRandom
{
    private readonly ulong[] state = new ulong[4];
    public OotrrRandom(string text)
    {
        unchecked
        {
            ulong x = 0xcbf29ce484222325;
            foreach (var b in System.Text.Encoding.UTF8.GetBytes(text)) x = (x ^ b) * 0x100000001b3;
            for (int i = 0; i < 4; i++)
            {
                x += 0x9e3779b97f4a7c15;
                ulong z = x;
                z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9;
                z = (z ^ (z >> 27)) * 0x94d049bb133111eb;
                state[i] = z ^ (z >> 31);
            }
        }
    }
    public ulong Below(ulong n)
    {
        if (n <= 1) return 0;
        unchecked
        {
            ulong zone = ulong.MaxValue - ulong.MaxValue % n;
            while (true)
            {
                ulong r = System.Numerics.BitOperations.RotateLeft(state[0] + state[3], 23) + state[0];
                ulong t = state[1] << 17;
                state[2] ^= state[0]; state[3] ^= state[1]; state[1] ^= state[2]; state[0] ^= state[3];
                state[2] ^= t; state[3] = System.Numerics.BitOperations.RotateLeft(state[3], 45);
                if (r < zone) return r % n;
            }
        }
    }
}
