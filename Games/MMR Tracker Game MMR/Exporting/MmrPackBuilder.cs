using MMR_Tracker_Core.Building;
using MMR_Tracker_Core.TrackerObjects;
using static MMR_Tracker_Core.Building.LogicBuilder;

namespace MMR_Tracker_Game_MMR.Exporting;

public sealed class MmrPackBuilder
{
    public const string GameId = "MMR";
    public const string Time = "mmr-time";
    public const string BossRoute = "boss-route";
    public static readonly string[] Times = ["Day1", "Night1", "Day2", "Night2", "Day3", "Night3"];
    public static readonly string[] Bosses = ["Odolwa", "Goht", "Gyorg", "Twinmold"];
    public static readonly string[] BossEntrances = ["AreaOdolwasLair", "AreaGohtsLair", "AreaGyorgsLair", "AreaTwinmoldsLair"];
    public static readonly string[] Dungeons = ["AreaWoodFallTempleAccess", "AreaSnowheadTempleAccess", "AreaGreatBayTempleAccess", "AreaInvertedStoneTowerTempleAccess"];
    public static readonly string[] Clears = ["AreaWoodFallTempleClear", "AreaSnowheadTempleClear", "AreaGreatBayTempleClear", "AreaStoneTowerClear"];
    public static string Destination(string id) => "destination:" + id;
    public static string Approach(string id) => "approach:" + id;
    public static string Reverse(string id) => "return:" + id;

    private readonly MmrSource _source = MmrSource.Catalogue;

    public LogicPackDefinition Build(MmrLogicFile file, string id, string name, bool casual)
    {
        if (file.Logic.Count == 0) throw new FormatException("The file contains no MMR logic entries.");
        var logic = new MmrLogicTranslation(_source, file, casual);
        var rootEvents = new List<EventDefinition>();
        var rootEntrances = new List<EntranceDefinition>();
        var rootLocations = new List<LocationDefinition>();
        var areas = new List<AreaDefinition>();
        var defaults = MakeDefaults(logic);
        var entrances = _source.Items.Where(x => x.Entrance is not null).ToDictionary(x => x.Id);
        var sharedLocationNames = _source.Items.Where(x => x.Location is not null)
            .GroupBy(x => x.Location).Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet();
        var eggs = logic.Eggs.ToHashSet();

        foreach (var rule in logic.Rules.Values)
        {
            var item = logic.Items.GetValueOrDefault(rule.Id);
            if (entrances.ContainsKey(rule.Id) || Clears.Contains(rule.Id)) continue;
            if (item?.MainLocation is not null)
            {
                rootEvents.Add(WorldBuilder.Event(rule.Id, logic.Requirement(rule.Id)));
                continue;
            }
            if (item?.Location is not null)
            {
                var location = item.HintIds.Length > 0
                    ? WorldBuilder.Hint(item.Id, item.Location)
                    : WorldBuilder.Location(item.Id, item.LocationCategory == "NotebookEntries" && sharedLocationNames.Contains(item.Location)
                            ? item.Location + " (Notebook)" : item.Location)
                        .OriginalItem(logic.ItemId(item.Id));
                var logicLocationIds = item.SubLocations.Length > 0 ? item.SubLocations : [item.Id];
                foreach (var logicLocationId in logicLocationIds)
                {
                    rootLocations.Add(location.DisplayArea(item.Region ?? "Other")
                        .Tags(new[] { item.LocationCategory, item.ClassicCategory }.OfType<string>())
                        .Requirement(logic.Requirement(logicLocationId)));
                }
            }
            else
            {
                rootEvents.Add(WorldBuilder.Event(rule.Id, logic.Requirement(rule.Id)));
                if (eggs.Contains(rule.Id))
                {
                    // MMR counts access to seven egg sources separately from the
                    // randomized bottle catch. Use ordinary unrandomized checks.
                    rootLocations.Add(WorldBuilder.Location(rule.Id, MmrSource.Words(rule.Id))
                        .DisplayArea("Zora Egg Sources").OriginalItem(rule.Id)
                        .Requirement(logic.Requirement(rule.Id)));
                    defaults = defaults.LocationMode(rule.Id, RandomizedState.Unrandomized);
                }
            }
        }

        foreach (var entrance in entrances.Values.Where(x => x.EntranceType != "Boss"))
        {
            var edge = WorldBuilder.Entrance(entrance.Id, entrance.Exit!, Destination(entrance.Id))
                .DisplayArea(entrance.Region ?? entrance.EntranceType).CanShuffle()
                .Tags(entrance.EntranceType!).Requirement(logic.Requirement(entrance.Id));
            var dungeonIndex = Array.IndexOf(Dungeons, entrance.Id);
            if (dungeonIndex >= 0) edge = edge.ReverseEntrance(Clears[dungeonIndex]);
            rootEntrances.Add(edge);
            areas.Add(WorldBuilder.Area(Destination(entrance.Id), entrance.Entrance!)
                .Events(WorldBuilder.Event(entrance.Id, True)));
        }

        for (var i = 0; i < Bosses.Length; i++)
        {
            var boss = Bosses[i];
            var entrance = entrances[BossEntrances[i]];
            var pad = Destination(entrance.Id);
            var approach = Approach(entrance.Id);
            var room = "boss-room:" + boss;
            var (warpAccess, doorAccess, routeEvents) = logic.BossApproaches(entrance.Id, "Remains" + boss);
            rootEvents.AddRange(routeEvents);
            rootEntrances.Add(WorldBuilder.Entrance("warp-approach:" + boss, "Reach " + entrance.Exit, approach)
                .Requirement(warpAccess).StateEffects(StateBuilder.Assign(BossRoute, "warp")));
            rootEntrances.Add(WorldBuilder.Entrance("door-approach:" + boss, "Open " + entrance.Exit, approach)
                .Requirement(doorAccess).StateEffects(StateBuilder.Assign(BossRoute, "door")));
            areas.Add(WorldBuilder.Area(approach, entrance.Exit!)
                .Entrances(
                    WorldBuilder.Entrance(entrance.Id, entrance.Exit!, pad).CanShuffle()
                        .DisplayArea(entrance.Region ?? "Boss Entrances").Tags("Boss").ReverseEntrance(Reverse(entrance.Id)),
                    // Boss returns first follow the boss-door pairing; this second
                    // return follows the dungeon entrance pairing to its clear region.
                    WorldBuilder.Entrance(Clears[i], boss + " Dungeon Clear Return", Destination(Clears[i]))
                        .CanShuffle().DisplayArea("Dungeon Returns").Tags("DungeonExit")
                        .ReverseEntrance(Dungeons[i]).Requirement(State(BossRoute, "cleared"))));
            areas.Add(WorldBuilder.Area(pad, boss + " Boss Warp Pad")
                .Entrances(
                    WorldBuilder.Entrance("enter-boss:" + boss, "Enter " + boss + "'s Room", room)
                        .Requirement(Any(State(BossRoute, "door"), State(BossRoute, "cleared"), logic.ActualItem("Remains" + boss))),
                    WorldBuilder.Entrance(Reverse(entrance.Id), boss + " Boss Return", approach)
                        .CanShuffle().DisplayArea("Boss Returns").Tags("Boss").ReverseEntrance(entrance.Id)));
            areas.Add(WorldBuilder.Area(room, boss + "'s Room")
                .Events(WorldBuilder.Event(entrance.Id, True))
                .Entrances(WorldBuilder.Entrance("defeat-boss:" + boss, "Defeat " + boss, pad)
                    .Requirement(logic.Requirement(Clears[i]))
                    .StateEffects(StateBuilder.Assign(BossRoute, "cleared"))));
            areas.Add(WorldBuilder.Area(Destination(Clears[i]), MmrSource.Words(Clears[i]))
                .Events(WorldBuilder.Event(Clears[i], True)));
        }

        areas.Insert(0, WorldBuilder.Area("logic", "Termina")
            .Start(Times.Select(time => StateBuilder.Initial((Time, time), (BossRoute, "warp"))).ToArray())
            .Locations(rootLocations).Events(rootEvents).Entrances(rootEntrances));
        areas = areas.Select(area => area with
        {
            Locations = area.Locations.Select(LinkedFacts).ToArray(),
            Events = area.Events.Select(LinkedFacts).ToArray(),
            Entrances = area.Entrances.Select(LinkedFacts).ToArray(),
            StateTransitions = area.StateTransitions.Select(LinkedFacts).ToArray(),
        }).ToList();
        var tricks = _source.Defaults.GetProperty("EnabledTricks").EnumerateArray().Select(x => x.GetString()).ToHashSet();
        var pack = WorldBuilder.Pack(id, GameId, name, file.Version.ToString())
            .StateDimensions(StateBuilder.Dimension(Time, Times[0], Times),
                StateBuilder.Dimension(BossRoute, "warp", "warp", "door", "cleared"))
            .Options(logic.Settings.Options)
            .Tricks(logic.Rules.Values.Where(x => x.IsTrick).Select(x => OptionBuilder.Trick(x.Id, x.Id)
                .Default(tricks.Contains(x.Id)).Category(x.TrickCategory)
                .Description(string.Join(Environment.NewLine, new[] { x.TrickTooltip, x.TrickUrl }.OfType<string>()))))
            .ResolvedFactDefinitions(logic.FactDefinitions)
            .DefaultTrackerState(defaults)
            .BaseWorld(WorldBuilder.World().Items(logic.ItemDefinitions()).Areas(areas))
            .TransformRules(logic.ItemAliases())
            .Objectives(WorldBuilder.Objective("credits", "Complete the seed", logic.Reference("OtherCredits")))
            .Symbols(logic.Symbols);
        return casual ? pack.Presets(new MmrGameAdapter().BuildPresets(pack)) : pack;

        T LinkedFacts<T>(T entry) where T : LogicEntryDefinition =>
            entry.Facts(logic.FactIds(All(entry.Requirement, entry.EnabledWhen)));
    }

    private TrackerDefaultState MakeDefaults(MmrLogicTranslation logic)
    {
        var defaults = WorldBuilder.Defaults(RandomizedState.Unrandomized);
        foreach (var item in _source.DecodePool(_source.Defaults.GetProperty("CustomItemListString").GetString()!))
            defaults = defaults.LocationMode(item.Id, RandomizedState.Randomized);
        foreach (var hint in _source.Items.Where(x => x.HintIds.Length > 0))
            defaults = defaults.LocationMode(hint.Id, RandomizedState.Randomized);
        var starting = _source.DecodePool(_source.Defaults.GetProperty("CustomStartingItemListString").GetString()!, true).ToArray();
        foreach (var group in starting.GroupBy(x => logic.ItemId(x.Id))) defaults = defaults.StartingItem(group.Key, group.Count());
        foreach (var item in starting.Concat(_source.Items.Where(x => _source.IsRemoved(x, _source.Defaults))).Where(x => x.Location is not null && !x.BottleContent &&
                     defaults.LocationPoolModes.GetValueOrDefault(x.Id, defaults.DefaultLocationPoolMode) == RandomizedState.Unrandomized))
            defaults = defaults.LocationMode(item.Id, RandomizedState.ForcedJunk);
        return defaults;
    }
}
