using System.Globalization;
using System.Text.RegularExpressions;
using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.SpoilerLogHandling;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Building;
using MMR_Tracker_Core.NetCode;

namespace MMR_Tracker_Game_OOTMM;

/// <summary>
/// Converts the current OOTMM text spoiler format into the game-independent import
/// contract. No OOTMM parsing rules leak into the tracker core.
/// </summary>
public sealed partial class OotmmGameAdapter : ITrackerSpoilerImporter, ITrackerConnectionSetup
{
    private static readonly IReadOnlyDictionary<string, string> LegacySettingAliases =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["progressiveGoronLullaby"] = "progressiveGoronLullabyMm",
            ["sunSongMm"] = "songSunMm",
        };

    private static readonly string[] SongEventsOot =
    [
        "SONG_EVENT_TEMPLE_OF_TIME", "SONG_EVENT_WINDMILL", "SONG_EVENT_GRAVEYARD",
        "SONG_EVENT_ZORA_RIVER", "SONG_EVENT_GORON_CITY", "SONG_EVENT_GREAT_FAIRY_SPELL_WIND",
        "SONG_EVENT_GREAT_FAIRY_SPELL_FIRE", "SONG_EVENT_GREAT_FAIRY_SPELL_LOVE",
        "SONG_EVENT_GREAT_FAIRY_UPGRADE_MAGIC", "SONG_EVENT_GREAT_FAIRY_UPGRADE_MAGIC2",
        "SONG_EVENT_GREAT_FAIRY_UPGRADE_DEFENSE", "SONG_EVENT_TEMPLE_WATER",
        "SONG_EVENT_TEMPLE_SHADOW", "SONG_EVENT_TEMPLE_SPIRIT_STATUE",
        "SONG_EVENT_TEMPLE_SPIRIT_LOWER", "SONG_EVENT_TEMPLE_SPIRIT_HIGHER",
        "SONG_EVENT_TEMPLE_BOTW", "SONG_EVENT_TEMPLE_GANON",
    ];

    private static readonly string[] SongEventsMm =
    [
        "SONG_EVENT_TEMPLE_WOODFALL", "SONG_EVENT_TEMPLE_SNOWHEAD",
        "SONG_EVENT_TEMPLE_GREATBAY", "SONG_EVENT_HEALING_POEHUT",
        "SONG_EVENT_HEALING_DARMANI", "SONG_EVENT_HEALING_PAMELA_FATHER",
        "SONG_EVENT_HEALING_KAMARO", "SONG_EVENT_HEALING_MIKAU",
        "SONG_EVENT_AWAKENING_KEETA", "SONG_EVENT_AWAKENING_SCRUB",
        "SONG_EVENT_LULLABY_KID", "SONG_EVENT_STORMS_COMPOSER",
        "SONG_EVENT_CLOCK_TOWER_ROOF",
    ];

    private static readonly IReadOnlyDictionary<string, int> SongIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["Zelda's Lullaby"] = 0,
        ["Epona's Song"] = 1,
        ["Saria's Song"] = 2,
        ["Song of Storms"] = 3,
        ["Sun's Song"] = 4,
        ["Song of Time"] = 5,
        ["Minuet of Forest"] = 6,
        ["Bolero of Fire"] = 7,
        ["Serenade of Water"] = 8,
        ["Requiem of Spirit"] = 9,
        ["Nocturne of Shadow"] = 10,
        ["Prelude of Light"] = 11,
        ["Song of Healing"] = 12,
        ["Song of Soaring"] = 13,
        ["Sonata of Awakening"] = 14,
        ["Goron Lullaby"] = 15,
        ["Goron Lullaby Intro"] = 16,
        ["New Wave Bossa Nova"] = 17,
        ["Elegy of Emptiness"] = 18,
        ["Oath to Order"] = 19,
    };

    public string Id => "ootmm.spoiler-log";
    public IReadOnlyList<string> BuiltInConnections => ["coop", "multiworld"];
    public string FileTypeName => "OOTMM Spoiler Log";
    public IReadOnlyList<string> FileExtensions => ["txt", "log"];

    public bool Supports(LogicPackDefinition pack) =>
        StringComparer.Ordinal.Equals(pack.Id, "ootmm") ||
        StringComparer.Ordinal.Equals(pack.GameId, "ootmm");

    public bool CanImport(LogicPackDefinition pack, string text, string? sourceName = null) =>
        Supports(pack) && new SpoilerDocument(text).HasSection("Location List", fuzzy: true);

    public TrackerImportDefinition Import(LogicPackDefinition pack, string text, string? sourceName = null)
    {
        ArgumentNullException.ThrowIfNull(pack);
        if (!Supports(pack))
            throw new InvalidDataException($"The OOTMM adapter cannot import a spoiler for pack '{pack.Id}'.");
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("The selected spoiler log is empty.");

        var log = new SpoilerDocument(text);
        if (!log.HasSection("Location List", fuzzy: true))
            throw new InvalidDataException("The file does not contain an OOTMM Location List section.");

        var import = new SeedImportBuilder(pack.Id, sourceName ?? "OOTMM spoiler log");
        var warnings = import.Warnings;
        var optionValues = ParseSettings(pack, log, warnings);
        import.Options = optionValues;
        ParseSpecialConditions(pack, log, optionValues, warnings);
        ParseWorldFlags(pack, log, optionValues, warnings);
        ParseLegacyMqSection(pack, log, optionValues, warnings);
        ParseTricks(pack, log, optionValues, warnings);

        var factValues = import.Facts;
        var priceSettings = optionValues.ToDictionary();
        foreach (var setting in log.Dictionary("Settings").Where(x => Exporting.OOTMMPriceCatalog.PriceSettings.Values.Contains(x.Key)))
            priceSettings[setting.Key] = new ChoiceOptionValue(setting.Value);
        foreach (var price in Exporting.OOTMMPriceCatalog.SeedPrices(pack, priceSettings))
            import.SetFact(price.Key, price.Value, FactProvenance.SpoilerLog);
        ParsePreCompleted(log, factValues);
        ParseSongEvents(log, factValues, warnings);

        var configuration = new LogicConfiguration { Values = optionValues };
        var preliminaryFacts = new ResolvedSeedFacts { Values = factValues };
        var preliminary = new LogicCompiler().Compile(new CompilationRequest(pack, configuration, preliminaryFacts));
        if (!preliminary.Success || preliminary.World is null)
        {
            throw new InvalidDataException(
                "OOTMM settings from the spoiler did not compile:" + Environment.NewLine +
                string.Join(Environment.NewLine, preliminary.Diagnostics.Select(x => $"{x.Code}: {x.Message}")));
        }

        var world = preliminary.World;
        var itemLookup = BuildItemLookup(world.Items.Values);
        var locationItems = import.LocationPlacements;
        var emptyLocations = import.EmptyLocations;
        ParseLocations(log, world, itemLookup, locationItems, emptyLocations, warnings);
        var hints = ParseHints(log, world, itemLookup, warnings);
        var startingItems = ParseStartingItems(log, world, itemLookup, warnings);
        var entranceAssignments = ParseEntrances(log, world, warnings);
        var entrancePoolModes = world.Entrances.Values
            .Where(x => x.CanShuffle)
            .ToDictionary(
                x => x.ID,
                x => entranceAssignments.TargetAreas.ContainsKey(x.ID)
                    ? RandomizedState.Randomized
                    : RandomizedState.Unrandomized,
                StringComparer.Ordinal);

        var resolvedFacts = preliminaryFacts with
        {
            EntranceBindings = entranceAssignments.TargetAreas,
            EntranceDestinationIds = entranceAssignments.DestinationEntranceIds,
            LocationPlacements = locationItems,
            HintTexts = hints.Text,
            HintedLocationItems = hints.LocationItems,
        };
        var finalCompilation = new LogicCompiler().Compile(new CompilationRequest(
            pack,
            configuration,
            resolvedFacts,
            entrancePoolModes));
        if (!finalCompilation.Success || finalCompilation.World is null)
        {
            throw new InvalidDataException(
                "OOTMM spoiler assignments did not compile:" + Environment.NewLine +
                string.Join(Environment.NewLine, finalCompilation.Diagnostics.Select(x => $"{x.Code}: {x.Message}")));
        }

        var junk = log.List("Junk Locations").ToHashSet(StringComparer.Ordinal);
        var modes = BuildLocationModes(
            finalCompilation.World,
            locationItems.Keys,
            emptyLocations,
            junk,
            hints.Text.Keys,
            warnings);
        import.Options = finalCompilation.World.Configuration.Values.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        import.StartingItems = startingItems.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        import.LocationPoolModes = modes.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        import.EntrancePoolModes = entrancePoolModes;
        import.EntranceBindings = entranceAssignments.TargetAreas.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        import.EntranceDestinationIds = entranceAssignments.DestinationEntranceIds.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        import.HintTexts = hints.Text.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        import.HintedLocationItems = hints.LocationItems.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        return import.Build();
    }

    private static Dictionary<string, OptionValue> ParseSettings(
        LogicPackDefinition pack,
        SpoilerDocument log,
        List<string> warnings)
    {
        var result = new Dictionary<string, OptionValue>(StringComparer.Ordinal);
        var definitions = pack.Options.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var settings = log.Dictionary("Settings");
        foreach (var pair in settings)
        {
            if (pair.Key is "crossWarpOot" or "crossWarpMm") continue;
            var optionId = LegacySettingAliases.GetValueOrDefault(pair.Key, pair.Key);
            if (!definitions.TryGetValue(optionId, out var definition))
            {
                // OOTMM spoiler logs include generator settings which are not
                // tracker options. Those settings are represented by the imported
                // location/entrance state (or have no tracker effect) and must not
                // be turned into a second configuration system.
                continue;
            }
            if (TryOptionValue(definition, pair.Value, out var value)) result[optionId] = value!;
            else warnings.Add($"Could not parse value '{pair.Value}' for OOTMM setting '{pair.Key}'.");
        }
        ApplyLegacyCrossWarpSettings(settings, definitions, result);
        return result;
    }

    private static void ApplyLegacyCrossWarpSettings(
        IReadOnlyDictionary<string, string> settings,
        IReadOnlyDictionary<string, OptionDefinition> definitions,
        Dictionary<string, OptionValue> values)
    {
        if (settings.TryGetValue("crossWarpOot", out var ootRaw) && bool.TryParse(ootRaw, out var ootEnabled))
        {
            foreach (var id in new[]
                     {
                         "songMinuetMm", "songBoleroMm", "songSerenadeMm", "songRequiemMm", "songNocturneMm", "songPreludeMm",
                         "sharedSongMinuet", "sharedSongBolero", "sharedSongSerenade", "sharedSongRequiem", "sharedSongNocturne", "sharedSongPrelude",
                     })
            {
                SetBoolean(id, ootEnabled);
            }
        }

        if (settings.TryGetValue("crossWarpMm", out var mmMode))
        {
            var enabled = !mmMode.Equals("none", StringComparison.OrdinalIgnoreCase);
            SetBoolean("songSoaringOot", enabled);
            SetBoolean("sharedSongSoaring", enabled);
            SetBoolean("agelessSoaring", mmMode.Equals("full", StringComparison.OrdinalIgnoreCase));
        }

        void SetBoolean(string id, bool enabled)
        {
            if (definitions.GetValueOrDefault(id) is BooleanOptionDefinition)
                values[id] = new BooleanOptionValue(enabled);
        }
    }

    private static void ParseSpecialConditions(
        LogicPackDefinition pack,
        SpoilerDocument log,
        Dictionary<string, OptionValue> values,
        List<string> warnings)
    {
        var definitions = pack.Options.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var group in log.NestedDictionaries("Special Conditions"))
        {
            var prefix = $"special.{group.Key.ToLowerInvariant()}.";
            foreach (var pair in group.Value)
            {
                var id = prefix + pair.Key;
                if (!definitions.TryGetValue(id, out var definition) || !TryOptionValue(definition, pair.Value, out var value))
                {
                    warnings.Add($"Could not apply special condition '{group.Key}.{pair.Key}: {pair.Value}'.");
                    continue;
                }
                values[definition.Id] = value!;
            }
        }
    }

    private static void ParseWorldFlags(
        LogicPackDefinition pack,
        SpoilerDocument log,
        Dictionary<string, OptionValue> values,
        List<string> warnings)
    {
        var definitions = pack.Options.OfType<SetOptionDefinition>().ToArray();
        foreach (var flag in log.ResolvedSets("World Flags"))
        {
            var definition = definitions.FirstOrDefault(x => NameKey(x.Id) == NameKey(flag.Key) || NameKey(x.Name) == NameKey(flag.Key));
            if (definition is null) continue;

            if (flag.Mode is "all" or "none")
            {
                values[definition.Id] = new SetOptionValue
                {
                    Mode = flag.Mode == "all" ? SetSelectionMode.All : SetSelectionMode.None,
                };
                continue;
            }

            var selected = new List<string>();
            foreach (var rawChoice in flag.Values)
            {
                var choice = definition.Choices.FirstOrDefault(x =>
                    NameKey(x.Value) == NameKey(rawChoice) || NameKey(x.Name) == NameKey(rawChoice));
                if (choice is null) warnings.Add($"Unknown value '{rawChoice}' for world flag '{flag.Key}'.");
                else selected.Add(choice.Value);
            }
            values[definition.Id] = new SetOptionValue
            {
                Mode = selected.Count == 0 ? SetSelectionMode.None : SetSelectionMode.Specific,
                Values = selected,
            };
        }
    }

    private static void ParseLegacyMqSection(
        LogicPackDefinition pack,
        SpoilerDocument log,
        Dictionary<string, OptionValue> values,
        List<string> warnings)
    {
        var entries = log.List("MQ Dungeons");
        if (entries.Count == 0 || pack.Options.FirstOrDefault(x => x.Id == "mqDungeons") is not SetOptionDefinition definition) return;
        var selected = entries.Select(raw => definition.Choices.FirstOrDefault(x =>
                NameKey(x.Value) == NameKey(raw) || NameKey(x.Name) == NameKey(raw)))
            .Where(x => x is not null)
            .Select(x => x!.Value)
            .ToArray();
        if (selected.Length != entries.Count) warnings.Add("One or more legacy MQ Dungeon entries were not recognized.");
        values[definition.Id] = new SetOptionValue { Mode = SetSelectionMode.Specific, Values = selected };
    }

    private static void ParseTricks(
        LogicPackDefinition pack,
        SpoilerDocument log,
        Dictionary<string, OptionValue> values,
        List<string> warnings)
    {
        var raw = log.List("Tricks").Concat(log.List("Glitches")).ToArray();
        foreach (var trick in pack.Tricks) values[trick.Id] = new BooleanOptionValue(false);
        foreach (var name in raw)
        {
            var trick = pack.Tricks.FirstOrDefault(x =>
                NameKey(x.Id) == NameKey(name) || NameKey(x.Name) == NameKey(name));
            if (trick is null) warnings.Add($"Unknown OOTMM trick '{name}'.");
            else values[trick.Id] = new BooleanOptionValue(true);
        }
    }

    private static void ParsePreCompleted(SpoilerDocument log, Dictionary<string, ResolvedFact> facts)
    {
        foreach (var dungeon in log.List("Pre-Completed Dungeons"))
        {
            facts[$"preCompletedDungeon:{dungeon}"] = SpoilerFact(new BooleanOptionValue(true));
        }
    }

    private static void ParseSongEvents(
        SpoilerDocument log,
        Dictionary<string, ResolvedFact> facts,
        List<string> warnings)
    {
        foreach (var game in new[] { (Name: "Ocarina of Time", Id: "oot", Events: SongEventsOot), (Name: "Majora's Mask", Id: "mm", Events: SongEventsMm) })
        {
            foreach (var pair in log.GameDictionary("Song Events", game.Name))
            {
                var eventIndex = Array.IndexOf(game.Events, pair.Key);
                if (eventIndex < 0 || !SongIds.TryGetValue(pair.Value, out var songId))
                {
                    warnings.Add($"Could not apply song event '{game.Name} / {pair.Key}: {pair.Value}'.");
                    continue;
                }
                facts[$"songEvent:{game.Id}:{eventIndex}"] = SpoilerFact(new NumberOptionValue(songId));
            }
        }
    }

    private static void ParseLocations(
        SpoilerDocument log,
        CompiledWorld world,
        IReadOnlyDictionary<string, IReadOnlyList<ItemObject>> items,
        Dictionary<string, LocationPlacementReference> locationItems,
        HashSet<string> emptyLocations,
        List<string> warnings)
    {
        var locations = world.Areas.Values.SelectMany(x => x.Locations)
            .GroupBy(x => x.ID, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        foreach (var pair in log.DeepDictionary("Location List"))
        {
            if (!locations.ContainsKey(pair.Key))
            {
                warnings.Add($"Spoiler location '{pair.Key}' is not active in the compiled OOTMM world.");
                continue;
            }

            var itemText = StripCloak(pair.Value);
            var player = PlayerPrefix().Match(itemText);
            if (player.Success)
            {
                if (player.Groups["player"].Value != "1")
                {
                    var playerId = player.Groups["player"].Value;
                    var remoteItemName = player.Groups["item"].Value;
                    locationItems[pair.Key] = new LocationPlacementReference
                    {
                        Item = TrackerItemReference.External(
                            "ootmm-spoiler",
                            string.Empty,
                            remoteItemName,
                            remoteItemName,
                            networkIds: TryFindItem(items, remoteItemName, pair.Key, out var remoteItemId)
                                ? [remoteItemId!]
                                : null),
                        Recipient = new TrackerPlayerReference
                        {
                            ProviderId = "ootmm-spoiler",
                            PlayerId = playerId,
                            Name = $"Player {playerId}",
                            IsLocal = false,
                        },
                        Provenance = FactProvenance.SpoilerLog,
                    };
                    continue;
                }
                itemText = player.Groups["item"].Value;
            }

            if (IsEmptyItem(itemText))
            {
                emptyLocations.Add(pair.Key);
                continue;
            }
            if (!TryFindItem(items, itemText, pair.Key, out var itemId))
            {
                emptyLocations.Add(pair.Key);
                warnings.Add($"Could not match item '{itemText}' at '{pair.Key}'. It was imported as an empty reward.");
                continue;
            }
            var item = world.Items[itemId!];
            locationItems[pair.Key] = new LocationPlacementReference
            {
                Item = item.Reference,
                Provenance = FactProvenance.SpoilerLog,
            };
        }
    }

    private static ParsedHints ParseHints(
        SpoilerDocument log,
        CompiledWorld world,
        IReadOnlyDictionary<string, IReadOnlyList<ItemObject>> items,
        List<string> warnings)
    {
        var validHints = world.LocationLogicEntries.Values
            .SelectMany(x => x)
            .Where(x => x.Kind == LocationDefinitionKind.Hint)
            .Select(x => x.ID)
            .ToHashSet(StringComparer.Ordinal);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var claims = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        string? currentHint = null;

        foreach (var row in log.Hints())
        {
            var columns = Regex.Split(row.Text.Trim(), @"\s{2,}")
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .ToArray();
            if (columns.Length == 0) continue;

            var offset = 0;
            if (validHints.Contains(columns[0]))
            {
                currentHint = columns[0];
                offset = 1;
            }
            else if (currentHint is null)
            {
                warnings.Add($"Could not match spoiler hint row '{row.Text}'.");
                continue;
            }

            var values = columns.Skip(offset).ToArray();
            if (values.Length == 0) continue;
            var category = row.Category;
            if (category.Equals("Foolish", StringComparison.OrdinalIgnoreCase))
            {
                texts[currentHint] = $"{values[0]} is Foolish";
                continue;
            }

            if (values.Length < 2)
            {
                texts[currentHint] = values[0];
                continue;
            }

            var place = values[0];
            var itemName = StripHintStatus(values[1]);
            var clause = $"{place} contains {itemName}";
            texts[currentHint] = texts.TryGetValue(currentHint, out var existing)
                ? $"{existing} and {clause}"
                : clause;

            if (!category.Equals("Specific Hints", StringComparison.OrdinalIgnoreCase) ||
                !world.LocationLogicEntries.ContainsKey(place)) continue;
            if (!TryFindItem(items, itemName, place, out var itemId))
            {
                if (!IsEmptyItem(itemName))
                    warnings.Add($"Could not match hinted item '{itemName}' at '{place}'.");
                continue;
            }
            if (!claims.TryGetValue(currentHint, out var hintClaims))
            {
                hintClaims = new Dictionary<string, string>(StringComparer.Ordinal);
                claims[currentHint] = hintClaims;
            }
            hintClaims[place] = itemId!;
        }

        return new ParsedHints(
            texts,
            claims.ToDictionary(
                x => x.Key,
                x => (IReadOnlyDictionary<string, string>)x.Value,
                StringComparer.Ordinal));
    }

    private static IReadOnlyDictionary<string, int> ParseStartingItems(
        SpoilerDocument log,
        CompiledWorld world,
        IReadOnlyDictionary<string, IReadOnlyList<ItemObject>> items,
        List<string> warnings)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in log.PlayerDictionary("Starting Items"))
        {
            if (!int.TryParse(pair.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count <= 0) continue;
            if (!TryFindItem(items, pair.Key, null, out var itemId))
            {
                warnings.Add($"Could not match starting item '{pair.Key}'.");
                continue;
            }
            result[itemId!] = checked(result.GetValueOrDefault(itemId!) + count);
        }
        return result;
    }

    private static ParsedEntranceAssignments ParseEntrances(
        SpoilerDocument log,
        CompiledWorld world,
        List<string> warnings)
    {
        var entrances = world.Areas.Values.SelectMany(x => x.Entrances)
            .GroupBy(x => x.ID, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        var targetAreas = new Dictionary<string, string>(StringComparer.Ordinal);
        var destinationEntranceIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in log.Entrances("Entrances"))
        {
            if (!entrances.ContainsKey(pair.SourceId))
            {
                warnings.Add($"Spoiler entrance '{pair.SourceId}' is not active in the compiled OOTMM world.");
                continue;
            }
            if (!entrances.TryGetValue(pair.DestinationId, out var destination) || destination.OriginalTargetAreaId is null)
            {
                warnings.Add($"Could not resolve destination entrance '{pair.DestinationId}' for '{pair.SourceId}'.");
                continue;
            }
            targetAreas[pair.SourceId] = destination.OriginalTargetAreaId;
            destinationEntranceIds[pair.SourceId] = pair.DestinationId;
        }
        return new ParsedEntranceAssignments(targetAreas, destinationEntranceIds);
    }

    private sealed record ParsedEntranceAssignments(
        IReadOnlyDictionary<string, string> TargetAreas,
        IReadOnlyDictionary<string, string> DestinationEntranceIds);

    private static IReadOnlyDictionary<string, RandomizedState> BuildLocationModes(
        CompiledWorld world,
        IEnumerable<string> assigned,
        IReadOnlySet<string> empty,
        IReadOnlySet<string> junk,
        IEnumerable<string> importedHints,
        List<string> warnings)
    {
        var assignedSet = assigned.Concat(empty).ToHashSet(StringComparer.Ordinal);
        var importedHintSet = importedHints.ToHashSet(StringComparer.Ordinal);
        var locations = world.Areas.Values.SelectMany(x => x.Locations)
            .GroupBy(x => x.ID, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        var result = new Dictionary<string, RandomizedState>(StringComparer.Ordinal);
        foreach (var location in locations.Values)
        {
            if (location.Kind == LocationDefinitionKind.Hint)
            {
                result[location.ID] = importedHintSet.Contains(location.ID)
                    ? RandomizedState.Randomized
                    : RandomizedState.ForcedJunk;
                continue;
            }
            if (junk.Contains(location.ID)) result[location.ID] = RandomizedState.ForcedJunk;
            else if (assignedSet.Contains(location.ID)) continue;
            else result[location.ID] = location.OriginalItemId is null ? RandomizedState.ForcedJunk : RandomizedState.Unrandomized;
        }
        foreach (var id in junk.Where(x => !locations.ContainsKey(x)))
            warnings.Add($"Junk location '{id}' is not active in the compiled OOTMM world.");
        return result;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<ItemObject>> BuildItemLookup(IEnumerable<ItemObject> items) =>
        items.SelectMany(item => new[] { item.ID, item.GetName() }.Select(name => (Name: NameKey(name), Item: item)))
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => (IReadOnlyList<ItemObject>)x.Select(y => y.Item).DistinctBy(y => y.ID).ToArray(), StringComparer.Ordinal);

    private static bool TryFindItem(
        IReadOnlyDictionary<string, IReadOnlyList<ItemObject>> lookup,
        string rawName,
        string? locationId,
        out string? itemId)
    {
        itemId = null;
        if (!lookup.TryGetValue(NameKey(rawName), out var matches) || matches.Count == 0) return false;
        var preferredPrefix = locationId?.StartsWith("OOT ", StringComparison.Ordinal) == true ? "OOT_"
            : locationId?.StartsWith("MM ", StringComparison.Ordinal) == true ? "MM_"
            : null;
        var selected = preferredPrefix is null ? null : matches.FirstOrDefault(x => x.ID.StartsWith(preferredPrefix, StringComparison.Ordinal));
        selected ??= matches.FirstOrDefault(x => x.ID.StartsWith("SHARED_", StringComparison.Ordinal));
        selected ??= matches[0];
        itemId = selected.ID;
        return true;
    }

    private static bool TryOptionValue(OptionDefinition definition, string raw, out OptionValue? value)
    {
        raw = raw.Trim();
        value = definition switch
        {
            BooleanOptionDefinition when bool.TryParse(raw, out var boolean) => new BooleanOptionValue(boolean),
            NumberOptionDefinition when long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => new NumberOptionValue(number),
            ChoiceOptionDefinition choice => ChoiceValue(choice, raw),
            SetOptionDefinition set => SetValue(set, raw),
            _ => null,
        };
        return value is not null;
    }

    private static OptionValue? ChoiceValue(ChoiceOptionDefinition definition, string raw)
    {
        var choice = definition.Choices.FirstOrDefault(x =>
            NameKey(x.Value) == NameKey(raw) || NameKey(x.Name) == NameKey(raw));
        return choice is null ? null : new ChoiceOptionValue(choice.Value);
    }

    private static OptionValue? SetValue(SetOptionDefinition definition, string raw)
    {
        if (raw.Equals("all", StringComparison.OrdinalIgnoreCase)) return new SetOptionValue { Mode = SetSelectionMode.All };
        if (raw.Equals("none", StringComparison.OrdinalIgnoreCase)) return new SetOptionValue { Mode = SetSelectionMode.None };
        if (raw.Equals("random", StringComparison.OrdinalIgnoreCase)) return new SetOptionValue { Mode = SetSelectionMode.Random };
        var selected = raw.Trim('[', ']', '{', '}').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => definition.Choices.FirstOrDefault(x => NameKey(x.Value) == NameKey(name) || NameKey(x.Name) == NameKey(name)))
            .Where(x => x is not null)
            .Select(x => x!.Value)
            .ToArray();
        return selected.Length == 0 ? null : new SetOptionValue { Mode = SetSelectionMode.Specific, Values = selected };
    }

    private static ResolvedFact SpoilerFact(OptionValue value) => new()
    {
        Value = value,
        Provenance = FactProvenance.SpoilerLog,
    };

    private static string StripCloak(string value) => CloakSuffix().Replace(value.Trim(), string.Empty);
    private static string StripHintStatus(string value) => HintStatusSuffix().Replace(value.Trim(), string.Empty);
    private static bool IsEmptyItem(string value) => NameKey(value) is "nothing" or "none" or "noitem" or "empty";
    private static string NameKey(string value) => NonAlphaNumeric().Replace(
        value.Replace('’', '\'').Replace('‘', '\'').Trim().ToLowerInvariant(), string.Empty);

    [GeneratedRegex(@"\s+\(cloaked as .+\)$", RegexOptions.IgnoreCase)]
    private static partial Regex CloakSuffix();

    [GeneratedRegex(@"\s+\((?:not required|unreachable|sometimes required)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex HintStatusSuffix();

    [GeneratedRegex(@"^Player\s+(?<player>\d+)\s+(?<item>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PlayerPrefix();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonAlphaNumeric();

    private sealed class SpoilerDocument
    {
        private readonly IReadOnlyList<LogLine> lines;

        public SpoilerDocument(string text)
        {
            lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
                .Split('\n')
                .Where(x => !string.IsNullOrWhiteSpace(x) && !x.TrimStart().StartsWith("===", StringComparison.Ordinal))
                .Select(x => new LogLine(Indent(x), x.Trim()))
                .ToArray();
        }

        public bool HasSection(string name, bool fuzzy = false) => Section(name, fuzzy).Count > 0;

        public IReadOnlyDictionary<string, string> Dictionary(string name) => KeyValues(PlayerSection(name), shallow: true);
        public IReadOnlyDictionary<string, string> DeepDictionary(string name) => KeyValues(PlayerSection(name), shallow: false);
        public IReadOnlyDictionary<string, string> PlayerDictionary(string name) => KeyValues(PlayerSection(name), shallow: false);

        public IReadOnlyList<HintLine> Hints()
        {
            var section = Section("Hints");
            var result = new List<HintLine>();
            if (section.Count == 0) return result;
            var headingIndent = section.Min(x => x.Indent);
            string? category = null;
            foreach (var line in section)
            {
                if (line.Indent == headingIndent && line.Text.EndsWith(':'))
                {
                    category = line.Text[..^1].Trim();
                    continue;
                }
                if (category is not null && line.Indent > headingIndent)
                    result.Add(new HintLine(category, line.Text));
            }
            return result;
        }

        public IReadOnlyList<string> List(string name) => PlayerSection(name)
            .Where(x => !x.Text.StartsWith("World ", StringComparison.OrdinalIgnoreCase) &&
                        !x.Text.StartsWith("Player ", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Text.StartsWith("- ", StringComparison.Ordinal) ? x.Text[2..].Trim() : x.Text)
            .Where(x => !x.EndsWith(':') && !TrySplit(x, out _, out _))
            .ToArray();

        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> NestedDictionaries(string name)
        {
            var section = PlayerSection(name);
            var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            if (section.Count == 0) return result;
            var baseIndent = section.Min(x => x.Indent);
            for (var i = 0; i < section.Count; i++)
            {
                if (section[i].Indent != baseIndent || !section[i].Text.EndsWith(':')) continue;
                var end = i + 1;
                while (end < section.Count && section[end].Indent > baseIndent) end++;
                result[section[i].Text[..^1].Trim()] = KeyValues(section.Skip(i + 1).Take(end - i - 1).ToArray(), shallow: false);
                i = end - 1;
            }
            return result;
        }

        public IReadOnlyList<ResolvedSet> ResolvedSets(string name)
        {
            var section = PlayerSection(name);
            var result = new List<ResolvedSet>();
            if (section.Count == 0) return result;
            var baseIndent = section.Min(x => x.Indent);
            for (var i = 0; i < section.Count; i++)
            {
                var line = section[i];
                if (line.Indent != baseIndent || !TrySplit(line.Text, out var key, out var mode)) continue;
                var values = new List<string>();
                var end = i + 1;
                while (end < section.Count && section[end].Indent > baseIndent)
                {
                    if (section[end].Text.StartsWith("- ", StringComparison.Ordinal)) values.Add(section[end].Text[2..].Trim());
                    end++;
                }
                result.Add(new ResolvedSet(key, string.IsNullOrWhiteSpace(mode) ? "specific" : mode.ToLowerInvariant(), values));
                i = end - 1;
            }
            return result;
        }

        public IReadOnlyDictionary<string, string> GameDictionary(string sectionName, string gameName)
        {
            var section = PlayerSection(sectionName);
            var heading = section.FindIndex(x => x.Text.TrimEnd(':').Equals(gameName, StringComparison.OrdinalIgnoreCase));
            if (heading < 0) return new Dictionary<string, string>();
            var indent = section[heading].Indent;
            var end = heading + 1;
            while (end < section.Count && section[end].Indent > indent) end++;
            return KeyValues(section.Skip(heading + 1).Take(end - heading - 1).ToArray(), shallow: false);
        }

        public IReadOnlyList<EntranceLine> Entrances(string name)
        {
            var result = new List<EntranceLine>();
            foreach (var line in PlayerSection(name))
            {
                var arrow = line.Text.IndexOf("->", StringComparison.Ordinal);
                if (arrow < 0) continue;
                var source = ParenthesizedId(line.Text[..arrow]);
                var destination = ParenthesizedId(line.Text[(arrow + 2)..]);
                if (source is not null && destination is not null) result.Add(new EntranceLine(source, destination));
            }
            return result;
        }

        private List<LogLine> PlayerSection(string name)
        {
            var section = Section(name, fuzzy: name == "Location List");
            var player = section.FindIndex(x => x.Text.StartsWith("Player 1", StringComparison.OrdinalIgnoreCase) ||
                                                x.Text.StartsWith("World 1", StringComparison.OrdinalIgnoreCase));
            if (player < 0) return section;
            var indent = section[player].Indent;
            var end = player + 1;
            while (end < section.Count && section[end].Indent > indent) end++;
            return section.Skip(player + 1).Take(end - player - 1).ToList();
        }

        private List<LogLine> Section(string name, bool fuzzy = false)
        {
            var start = lines.ToList().FindIndex(x => x.Indent == 0 &&
                (fuzzy ? x.Text.StartsWith(name, StringComparison.OrdinalIgnoreCase) : x.Text.Equals(name, StringComparison.OrdinalIgnoreCase)));
            if (start < 0) return [];
            var end = start + 1;
            while (end < lines.Count && lines[end].Indent > 0) end++;
            return lines.Skip(start + 1).Take(end - start - 1).ToList();
        }

        private static IReadOnlyDictionary<string, string> KeyValues(IReadOnlyList<LogLine> values, bool shallow)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (values.Count == 0) return result;
            var minimum = values.Min(x => x.Indent);
            foreach (var line in values)
            {
                if (shallow && line.Indent != minimum) continue;
                if (TrySplit(line.Text, out var key, out var value) && !string.IsNullOrWhiteSpace(value)) result[key] = value;
            }
            return result;
        }

        private static bool TrySplit(string line, out string key, out string value)
        {
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                key = value = string.Empty;
                return false;
            }
            key = line[..colon].Trim();
            value = line[(colon + 1)..].Trim();
            return true;
        }

        private static string? ParenthesizedId(string text)
        {
            var end = text.LastIndexOf(')');
            var start = end < 0 ? -1 : text.LastIndexOf('(', end);
            return start >= 0 && end > start ? text[(start + 1)..end].Trim() : null;
        }

        private static int Indent(string line)
        {
            var spaces = line.TakeWhile(char.IsWhiteSpace).Sum(x => x == '\t' ? 2 : 1);
            return spaces / 2;
        }
    }

    private sealed record LogLine(int Indent, string Text);
    private sealed record ResolvedSet(string Key, string Mode, IReadOnlyList<string> Values);
    private sealed record EntranceLine(string SourceId, string DestinationId);
    private sealed record HintLine(string Category, string Text);
    private sealed record ParsedHints(
        IReadOnlyDictionary<string, string> Text,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LocationItems);
}
