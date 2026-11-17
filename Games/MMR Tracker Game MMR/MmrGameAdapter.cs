using System.Text.Json;
using System.Text.RegularExpressions;
using MMR_Tracker_Core.Building;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.NetCode;
using MMR_Tracker_Core.SpoilerLogHandling;
using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Game_MMR.Exporting;
using static MMR_Tracker_Game_MMR.Exporting.MmrPackBuilder;

namespace MMR_Tracker_Game_MMR;

public sealed partial class MmrGameAdapter : ITrackerSpoilerImporter, ITrackerConnectionSetup, ITrackerSettingStringProvider
{
    public string Id => "mmr.spoiler-log";
    public string FileTypeName => "MMR Spoiler Log";
    public IReadOnlyList<string> FileExtensions => ["txt", "json"];
    public IReadOnlyList<string> BuiltInConnections => ["coop"];
    public bool Supports(LogicPackDefinition pack) => pack.GameId == GameId;
    private readonly MmrSource _source = MmrSource.Catalogue;

    public SettingStringLayout GetSettingStringLayout(LogicPackDefinition pack)
    {
        var canonical = _source.Items.Where(item => item.Name is not null).GroupBy(item => item.Name!)
            .ToDictionary(group => group.Key, group => group.First().Id);
        return new(
            _source.Items.Where(item => item.PoolIndex >= 0).OrderBy(item => item.PoolIndex).Select(item => item.Id).ToArray(),
            _source.Items.Where(item => item.StartingIndex >= 0).OrderBy(item => item.StartingIndex).Select(item => canonical[item.Name!]).ToArray());
    }

    public TrackerImportDefinition Import(LogicPackDefinition pack, string text, string? sourceName = null)
    {
        var document = MmrSpoilerDocument.Read(text);
        var import = new SeedImportBuilder(pack.Id, sourceName ?? "MMR Spoiler Log");
        var entranceDefinitions = pack.BaseWorld.Areas.SelectMany(x => x.Entrances).ToDictionary(x => x.Id);
        ApplySettings(pack, document.Settings, import);
        var entrances = _source.Items.Where(x => x.Entrance is not null).ToArray();
        var mapping = entrances.ToDictionary(x => x.Id, x => x.Id);
        var usedDestinations = new HashSet<string>();
        var ambiguousNames = entrances.GroupBy(x => x.Entrance).Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet();
        var assignedGrottos = new HashSet<string>();
        var spoilerLocations = document.Locations.Select(x => x.Location).ToHashSet();
        foreach (var (from, to, destinationId) in document.Entrances.OrderByDescending(x => x.DestinationId.HasValue))
        {
            var source = entrances.SingleOrDefault(x => x.Exit == from)
                ?? throw new FormatException($"Unknown MMR entrance '{from}'.");
            var candidates = entrances.Where(x => !usedDestinations.Contains(x.Id) &&
                (destinationId.HasValue ? x.Index == destinationId.Value : x.Entrance == to));
            // Identical grotto names have no identity in ordinary spoilers. Prefer
            // an unused interior whose randomized checks match the listed checks.
            var destination = candidates.OrderBy(candidate => _source.Items.Count(location => location.LocationReference == candidate.Id &&
                import.LocationPoolModes.ContainsKey(location.Id) &&
                spoilerLocations.Contains(from + " " + location.LocationSuffix) !=
                (import.LocationPoolModes[location.Id] is RandomizedState.Randomized or RandomizedState.ForcedJunk)))
                .FirstOrDefault() ?? throw new FormatException($"Unknown or repeated MMR entrance destination '{to}'.");
            usedDestinations.Add(destination.Id);
            if (!destinationId.HasValue && ambiguousNames.Contains(to)) assignedGrottos.Add(destination.Id);
            mapping[source.Id] = destination.Id;
            Bind(source.Id, destination.Id);
            if (source.EntranceType == "Boss") Bind(Reverse(destination.Id), Reverse(source.Id));
            if (source.EntranceType == "Dungeon")
                Bind(Clears[Array.IndexOf(Dungeons, destination.Id)], Clears[Array.IndexOf(Dungeons, source.Id)]);
        }
        var shuffledTypes = new Dictionary<string, string> { ["Dungeon"] = "DungeonEntrances", ["Boss"] = "BossRooms", ["Grotto"] = "Grottos", ["Interior"] = "SimpleInteriors" };
        foreach (var entrance in entrances.Where(x => shuffledTypes.TryGetValue(x.EntranceType!, out var flag) && _source.HasFlag(document.Settings, "EntranceMode", flag)))
            if (!document.Entrances.Any(x => x.Source == entrance.Exit))
                throw new FormatException($"The spoiler omits the randomized destination for '{entrance.Exit}'.");

        var inverse = mapping.ToDictionary(x => x.Value, x => x.Key);
        var items = _source.Items.Where(x => x.Name is not null).GroupBy(x => x.Name!).ToDictionary(x => x.Key, x => x.First());
        var packItems = pack.BaseWorld.Items.ToDictionary(x => x.Id);
        var packLocations = pack.BaseWorld.Areas.SelectMany(x => x.Locations).Select(x => x.Id).ToHashSet();
        var names = _source.Items.Where(x => x.Location is not null && packLocations.Contains(x.Id))
            .GroupBy(x => LocationName(x)).ToDictionary(x => x.Key, x => x.ToArray());
        // The source-named spoiler entries determine the pool and rewards of an
        // assigned grotto, not the original identity we used to represent it.
        foreach (var location in _source.Items.Where(x => x.LocationReference is not null &&
                     assignedGrottos.Contains(x.LocationReference) && packLocations.Contains(x.Id)))
            import.LocationPoolModes[location.Id] = RandomizedState.Unrandomized;
        var seen = new HashSet<string>();
        foreach (var group in document.Locations.GroupBy(x => (x.Location, x.LocationId)))
        {
            var locations = group.Key.LocationId.HasValue
                ? _source.Items.Where(x => x.Index == group.Key.LocationId.Value).ToArray()
                : names.GetValueOrDefault(group.Key.Location) ?? throw new FormatException($"Unknown MMR spoiler location '{group.Key.Location}'.");
            // Standard and Notebook rewards share spoiler names. Only assign
            // the checks in this seed's pool, with one reward per check.
            if (locations.Length > 1)
                locations = locations.Where(x => import.LocationPoolModes[x.Id] != RandomizedState.Unrandomized)
                    .OrderBy(x => import.LocationPoolModes[x.Id] == RandomizedState.ForcedJunk).ToArray();
            // Alternate ways to obtain one reward can repeat its spoiler row.
            var entries = group.DistinctBy(x => (x.Item, x.Junk)).OrderBy(x => x.Junk).ToArray();
            for (var i = 0; i < locations.Length; i++)
            {
                var location = locations[i];
                var locationId = location.MainLocation ?? location.Id;
                if (!packLocations.Contains(locationId)) continue;
                // Text spoilers can collapse both rewards into one row.
                var entry = entries[Math.Min(i, entries.Length - 1)];
                seen.Add(locationId);
                import.LocationPlacements[locationId] = new() { Item = ResolveItem(entry.Item), Provenance = FactProvenance.SpoilerLog };
                import.LocationPoolModes[locationId] = entry.Junk && !location.BottleContent ? RandomizedState.ForcedJunk : RandomizedState.Randomized;
            }
        }

        var startingRaw = Decode(document.Settings, "CustomStartingItemListString", true).ToList();
        AddStartingNames(document.BlitzItems);
        AddRandomStartingItems();
        foreach (var group in startingRaw.GroupBy(x => items[x.Name!].Id)) import.StartingItems[group.Key] = group.Count();
        foreach (var item in startingRaw.Where(x => x.Location is not null && !seen.Contains(x.Id) && !x.BottleContent))
            import.LocationPoolModes[item.Id] = RandomizedState.ForcedJunk;
        foreach (var item in _source.Items.Where(x => !seen.Contains(x.Id) && x.Location is not null && _source.IsRemoved(x, document.Settings)))
            import.LocationPoolModes[item.Id] = RandomizedState.ForcedJunk;

        var pricesByName = _source.Prices.GroupBy(x => x.Name!).ToDictionary(x => x.Key, x => new Queue<MmrPrice>(x));
        foreach (var pair in document.Prices)
        {
            // Trading Post day/night prices share names. The spoiler retains
            // the source price-table order, including both entries.
            if (!pricesByName.TryGetValue(pair.Name, out var prices) || !prices.TryDequeue(out var price))
                throw new FormatException($"Unknown MMR price '{pair.Name}'.");
            import.SetFact(price.Id, new NumberOptionValue(pair.Cost), FactProvenance.SpoilerLog);
        }
        if (document.Settings.TryGetProperty("RandomizeGibdoRequirements", out var gibdosRandomized) && gibdosRandomized.GetBoolean())
        {
            foreach (var pair in document.Gibdos)
            {
                var door = _source.GibdoDoors.SingleOrDefault(x => x.Id == pair.Key || MmrSource.Words(x.Id) == pair.Key)
                    ?? throw new FormatException($"Unknown MMR Gibdo door '{pair.Key}'.");
                var match = Regex.Match(pair.Value, @"^(.*?)(?: \((\d+)\))?$");
                var item = _source.GibdoItems.SingleOrDefault(x => x.Id == match.Groups[1].Value || MmrSource.Words(x.Id) == match.Groups[1].Value)
                    ?? throw new FormatException($"Unknown MMR Gibdo requirement '{pair.Value}'.");
                import.SetFact("gibdo:" + door.Id, new ChoiceOptionValue(item.Id), FactProvenance.SpoilerLog);
                import.SetFact("gibdo-amount:" + door.Id, new NumberOptionValue(match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 1), FactProvenance.SpoilerLog);
            }
        }
        foreach (var pair in document.Hints)
            foreach (var hint in _source.Items.Where(x => x.HintIds.Contains(pair.Key))) import.HintTexts[hint.Id] = pair.Value;

        ApplyJunkLocations(pack, document, import, inverse);
        // Bottle catches remain usable logic sources even when a seed marks the
        // catch as unimportant. Their pool comes from the seed's item list.
        var randomized = Decode(document.Settings, "CustomItemListString").Select(x => x.Id).ToHashSet();
        foreach (var bottle in _source.Items.Where(x => x.BottleContent))
            import.LocationPoolModes[bottle.Id] = randomized.Contains(bottle.Id) ? RandomizedState.Randomized : RandomizedState.Unrandomized;
        return import.Build();

        void Bind(string from, string to)
        {
            import.BindEntrance(from, entranceDefinitions[to].TargetAreaId!, to);
            import.EntrancePoolModes[from] = RandomizedState.Randomized;
        }

        string LocationName(MmrItem location) => location.LocationReference is { } reference
            ? _source.Items.Single(x => x.Id == inverse.GetValueOrDefault(reference, reference)).Exit + " " + location.LocationSuffix
            : location.Location!;

        TrackerItemReference ResolveItem(string name)
        {
            if (items.TryGetValue(name, out var item) && packItems.ContainsKey(item.Id))
                return TrackerItemReference.Compiled(item.Id, pack.Id, pack.GameId, name);
            var progressive = packItems.Values.FirstOrDefault(x => x.Id.StartsWith("progressive:") && x.Name == name);
            return progressive is not null ? TrackerItemReference.Compiled(progressive.Id, pack.Id, pack.GameId, name)
                : TrackerItemReference.AdHoc("mmr", name, name, pack.GameId);
        }

        void AddStartingNames(IEnumerable<string> namesToAdd)
        {
            var used = startingRaw.Select(x => x.Id).ToHashSet();
            foreach (var name in namesToAdd)
            {
                var item = _source.Items.FirstOrDefault(x => x.Name == name && !used.Contains(x.Id))
                    ?? _source.Items.FirstOrDefault(x => x.Name == name)
                    ?? throw new FormatException($"Unknown MMR starting item '{name}'.");
                if (used.Add(item.Id)) startingRaw.Add(item);
            }
        }

        void AddRandomStartingItems()
        {
            if (document.RandomStartingItems.Count == 0) return;
            var selections = new List<(string Name, MmrItem[] Candidates, int Count)>();
            var offset = 0;
            foreach (var group in document.Settings.GetProperty("RandomStartingItemGroups").EnumerateArray())
            {
                var ids = group.GetProperty("Items").EnumerateArray().Select(x => x.GetString()).ToHashSet();
                var count = group.GetProperty("Amount").GetInt32();
                foreach (var names in document.RandomStartingItems.Skip(offset).Take(count).GroupBy(x => x))
                    selections.Add((names.Key, _source.Items.Where(x => ids.Contains(x.Id) && x.Name == names.Key).ToArray(), names.Count()));
                offset += count;
            }
            var used = startingRaw.Select(x => x.Id).ToHashSet();
            foreach (var selection in selections.Where(x => x.Candidates.Length == x.Count))
                foreach (var item in selection.Candidates)
                    if (used.Add(item.Id)) startingRaw.Add(item);
            var partial = selections.Where(x => x.Candidates.Length != x.Count).ToArray();
            var uncertain = new HashSet<string>();
            foreach (var selection in partial)
            {
                var candidates = selection.Candidates;
                if (candidates.All(x => used.Contains(x.Id))) continue;
                if (candidates.Any(x => used.Contains(x.Id)) || partial.Any(other => other != selection &&
                    other.Candidates.Intersect(candidates).Any(x => !used.Contains(x.Id))))
                    uncertain.Add(selection.Name);
                foreach (var item in candidates.OrderBy(x => used.Contains(x.Id)).Take(selection.Count))
                    if (used.Add(item.Id)) startingRaw.Add(item);
            }
            foreach (var selection in selections.Where(x => document.BlitzItems.Contains(x.Name) &&
                         _source.Items.Count(item => item.Name == x.Name && item.CanStart) > 1))
                uncertain.Add(selection.Name);
            foreach (var name in uncertain)
                import.Warnings.Add($"MMR reports '{name}' by name only, so overlapping starting selections do not identify its exact count. Verify its starting count in Item Pool Options; the imported count is {startingRaw.Count(x => x.Name == name)}.");
        }
    }

    private void ApplySettings(LogicPackDefinition pack, JsonElement settings, SeedImportBuilder import)
    {
        foreach (var option in pack.Options)
        {
            if (!settings.TryGetProperty(option.Id, out var value)) continue;
            import.Options[option.Id] = option switch
            {
                BooleanOptionDefinition => new BooleanOptionValue(value.GetBoolean()),
                NumberOptionDefinition => new NumberOptionValue(value.GetInt64()),
                SetOptionDefinition set => ReadFlags(set, value),
                _ => new ChoiceOptionValue(value.GetString()!),
            };
        }
        var tricks = settings.TryGetProperty("EnabledTricks", out var enabled)
            ? enabled.EnumerateArray().Select(x => x.GetString()).ToHashSet() : [];
        foreach (var trick in pack.Tricks) import.Options[trick.Id] = new BooleanOptionValue(tricks.Contains(trick.Id));
        var randomized = Decode(settings, "CustomItemListString").Select(x => x.Id).ToHashSet();
        var junk = Decode(settings, "CustomJunkLocationsString").Select(x => x.Id).ToHashSet();
        foreach (var location in pack.BaseWorld.Areas.SelectMany(x => x.Locations))
            import.LocationPoolModes[location.Id] = junk.Contains(location.Id) ? RandomizedState.ForcedJunk :
                randomized.Contains(location.Id) || location.Kind == LocationDefinitionKind.Hint ? RandomizedState.Randomized : RandomizedState.Unrandomized;
        foreach (var entrance in pack.BaseWorld.Areas.SelectMany(x => x.Entrances).Where(x => x.CanShuffle))
            import.EntrancePoolModes[entrance.Id] = RandomizedState.Unrandomized;
    }

    private SetOptionValue ReadFlags(SetOptionDefinition option, JsonElement value)
    {
        var flags = MmrSettingExpressions.ToFlags(_source.Settings.Single(x => x.Id == option.Id), value.ToString());
        return flags with { Values = flags.Values.Where(x => option.Choices.Any(choice => choice.Value == x)).ToArray() };
    }

    private IEnumerable<MmrItem> Decode(JsonElement settings, string name, bool starting = false) =>
        settings.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? _source.DecodePool(value.GetString()!, starting) : [];

    private void ApplyJunkLocations(LogicPackDefinition pack, MmrSpoilerDocument document, SeedImportBuilder import, Dictionary<string, string> inverse)
    {
        // The spoiler identifies the selected remains. The normal solver handles
        // transitive dependencies and alternate routes in stock or custom logic.
        var blocked = new HashSet<string>();
        foreach (var name in document.BlitzItems)
        {
            var index = Array.FindIndex(Bosses, boss => name == _source.Items.Single(x => x.Id == "Remains" + boss).Name);
            if (index < 0) continue;
            var dungeon = Array.IndexOf(BossEntrances, inverse[BossEntrances[index]]);
            blocked.Add(Dungeons[dungeon]);
            if (dungeon == 3) blocked.Add("AreaStoneTowerTempleAccess");
        }
        var session = new TrackerSessionState { StartingItemsConfigured = true,
            EntrancePoolModes = new(import.EntrancePoolModes), LocationPoolModes = new(import.LocationPoolModes),
            EntranceBindings = new(import.EntranceBindings), EntranceDestinationIds = new(import.EntranceDestinationIds) };
        var canonical = _source.Items.Where(x => x.Name is not null).GroupBy(x => x.Name!).ToDictionary(x => x.Key, x => x.First().Id);
        foreach (var item in _source.Items.Where(x => x.Name is not null && !x.BottleContent &&
                     (x.CanStart || import.LocationPoolModes.GetValueOrDefault(x.Id) == RandomizedState.Randomized)))
            session.ItemAdjustments[canonical[item.Name!]] = 999;
        foreach (var starting in import.StartingItems) session.ItemAdjustments[starting.Key] = Math.Max(starting.Value, session.ItemAdjustments.GetValueOrDefault(starting.Key));
        var bottleSources = pack.BaseWorld.Areas.SelectMany(x => x.Locations)
            .Where(x => _source.Items.Any(item => item.Id == x.Id && item.BottleContent))
            .Select(x => x with { Id = "blitz-source:" + x.Id }).ToArray();
        foreach (var bottle in bottleSources) session.LocationPoolModes[bottle.Id] = RandomizedState.Unrandomized;
        var analysis = pack with { BaseWorld = pack.BaseWorld with { Areas = pack.BaseWorld.Areas.Select(area => area.Id == "logic"
            ? area with { Locations = area.Locations.Concat(bottleSources).ToArray() } : area).ToArray() } };
        var runtime = new InstanceContainer(session);
        var update = runtime.GenerateInstance(analysis, import.Configuration, import.ResolvedFacts);
        if (!update.Success) throw new FormatException(string.Join(Environment.NewLine, update.Diagnostics));
        var before = runtime.Reachability!.ReachableLocationAreas.Keys.ToHashSet();
        Junk(pack.BaseWorld.Areas.SelectMany(x => x.Locations).Select(x => x.Id).Distinct().Except(before));
        if (blocked.Count == 0) return;
        analysis = analysis with { TransformRules = analysis.TransformRules.Concat(blocked.Select(id => new ExpressionPatchRule
        {
            Id = "blitz:" + id, TargetKind = LogicTargetKind.Event, TargetId = id,
            Mode = ExpressionPatchMode.Replace, Expression = LogicExpression.False,
        })).ToArray() };
        update = runtime.GenerateInstance(analysis, import.Configuration, import.ResolvedFacts);
        if (!update.Success) throw new FormatException(string.Join(Environment.NewLine, update.Diagnostics));
        Junk(before.Except(runtime.Reachability!.ReachableLocationAreas.Keys));

        void Junk(IEnumerable<string> locations)
        {
            foreach (var id in locations.Where(id => !id.StartsWith("blitz-source:")))
                if (!_source.Items.Any(x => x.Id == id && x.BottleContent)) import.LocationPoolModes[id] = RandomizedState.ForcedJunk;
        }
    }
}
