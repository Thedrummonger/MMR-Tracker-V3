using System.Text.Json;
using MMR_Tracker_Core.Building;
using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Game_MMR.Exporting;
using static MMR_Tracker_Game_MMR.Exporting.MmrPackBuilder;

namespace MMR_Tracker_Game_MMR;

public sealed partial class MmrGameAdapter
{
    internal IReadOnlyList<TrackerPresetDefinition> BuildPresets(LogicPackDefinition pack)
    {
        using var presets = JsonDocument.Parse(MmrSource.Resource("presets.json"));
        var result = new List<TrackerPresetDefinition>();
        foreach (var preset in presets.RootElement.EnumerateObject())
        {
            var values = _source.Defaults.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
            foreach (var setting in preset.Value.EnumerateObject().Where(x => x.Name.StartsWith("GameplaySettings.")))
                values[setting.Name[17..]] = setting.Value;
            var settings = JsonSerializer.SerializeToElement(values);
            var import = new SeedImportBuilder(pack.Id, preset.Name);
            ApplySettings(pack, settings, import);
            var items = _source.Items.Where(x => x.Name is not null).GroupBy(x => x.Name!).ToDictionary(x => x.Key, x => x.First().Id);
            var starting = Decode(settings, "CustomStartingItemListString", true).ToArray();
            foreach (var group in starting.GroupBy(x => items[x.Name!])) import.StartingItems[group.Key] = group.Count();
            foreach (var item in starting.Where(x => x.Location is not null && !x.BottleContent))
                import.LocationPoolModes[item.Id] = RandomizedState.ForcedJunk;
            foreach (var item in _source.Items.Where(x => x.Location is not null && !x.BottleContent && _source.IsRemoved(x, settings)))
                import.LocationPoolModes[item.Id] = RandomizedState.ForcedJunk;
            var randomized = Decode(settings, "CustomItemListString").Select(x => x.Id).ToHashSet();
            foreach (var bottle in _source.Items.Where(x => x.BottleContent))
                import.LocationPoolModes[bottle.Id] = randomized.Contains(bottle.Id) ? RandomizedState.Randomized : RandomizedState.Unrandomized;

            var flags = new Dictionary<string, string> { ["Dungeon"] = "DungeonEntrances", ["Boss"] = "BossRooms", ["Grotto"] = "Grottos", ["Interior"] = "SimpleInteriors" };
            foreach (var entrance in _source.Items.Where(x => x.EntranceType is not null && flags.ContainsKey(x.EntranceType)))
            {
                if (!_source.HasFlag(settings, "EntranceMode", flags[entrance.EntranceType!])) continue;
                import.EntrancePoolModes[entrance.Id] = RandomizedState.Randomized;
                if (entrance.EntranceType == "Boss") import.EntrancePoolModes[Reverse(entrance.Id)] = RandomizedState.Randomized;
                if (entrance.EntranceType == "Dungeon") import.EntrancePoolModes[Clears[Array.IndexOf(Dungeons, entrance.Id)]] = RandomizedState.Randomized;
            }
            result.Add(WorldBuilder.Preset(preset.Name, preset.Name, import.Configuration, new TrackerDefaultState
            {
                DefaultLocationPoolMode = RandomizedState.Unrandomized,
                LocationPoolModes = import.LocationPoolModes,
                EntrancePoolModes = import.EntrancePoolModes,
                StartingItems = import.StartingItems,
            }) with { Description = "From MMR's web generator. Random starting items and Blitz's selected remains/dungeon junking require the actual seed; import its spoiler or adjust Item pool. Existing spoiler data is kept." });
        }
        return result;
    }
}
