using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core;
using YamlDotNet.Serialization;
using MMR_Tracker_Core.Building;
using static MMR_Tracker_Core.Building.LogicBuilder;

namespace MMR_Tracker_Game_OOTMM.Exporting;

internal sealed record OOTMMCorePackBuildResult(
    string SourceRoot,
    string OutputPath,
    LogicPackDefinition Pack,
    CompilationResult DefaultCompilation);

internal sealed class OOTMMCorePackBuilder
{
    private static readonly IReadOnlyDictionary<string, (string Vanilla, string Mq)> MqDungeons =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["DT"] = ("deku_tree.yml", "deku_tree_mq.yml"),
            ["DC"] = ("dodongo_cavern.yml", "dodongo_cavern_mq.yml"),
            ["JJ"] = ("jabu_jabu.yml", "jabu_jabu_mq.yml"),
            ["Forest"] = ("forest_temple.yml", "forest_temple_mq.yml"),
            ["Fire"] = ("fire_temple.yml", "fire_temple_mq.yml"),
            ["Water"] = ("water_temple.yml", "water_temple_mq.yml"),
            ["Spirit"] = ("spirit_temple.yml", "spirit_temple_mq.yml"),
            ["Shadow"] = ("shadow_temple.yml", "shadow_temple_mq.yml"),
            ["BotW"] = ("bottom_of_the_well.yml", "bottom_of_the_well_mq.yml"),
            ["IC"] = ("ice_cavern.yml", "ice_cavern_mq.yml"),
            ["GTG"] = ("gerudo_training_grounds.yml", "gerudo_training_grounds_mq.yml"),
            ["Ganon"] = ("ganon_castle.yml", "ganon_castle_mq.yml"),
        };

    private readonly IDeserializer yaml = new DeserializerBuilder().IgnoreUnmatchedProperties().Build();
    private Dictionary<string, OOTMMEntranceSource> entranceSources = new(StringComparer.Ordinal);
    private Dictionary<(string Area, string Exit), string> entranceIds = new();
    private Dictionary<string, OOTMMPoolSource> pool = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, string> sceneAreas =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private IReadOnlyList<string> areaOrder = [];
    private IReadOnlyDictionary<string, string> locationAreas =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private IReadOnlySet<string> legacyAreaNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private OOTMMOptionCatalog options = null!;
    private IReadOnlySet<string> declaredFactIds = new HashSet<string>(StringComparer.Ordinal);
    private OOTMMExpressionParser ootParser = null!;
    private OOTMMExpressionParser mmParser = null!;

    public OOTMMCorePackBuildResult Build(string? requestedSource = null, string? outputPath = null)
    {
        using var workspace = OOTMMSourceWorkspace.Open(requestedSource);
        var settings = OOTMMTypeScriptData.ReadSettings(workspace.Root);
        var tricks = OOTMMTypeScriptData.ReadTricks(workspace.Root);
        var itemGroups = OOTMMTypeScriptData.ReadItemGroups(workspace.Root);
        options = new OOTMMOptionCatalog(settings, tricks);
        var prices = new OOTMMPriceCatalog(workspace.Root);
        declaredFactIds = prices.FactDefinitions.Select(fact => fact.Id).ToHashSet(StringComparer.Ordinal);
        ootParser = new OOTMMExpressionParser(workspace.Root, "oot", options, prices, itemGroups);
        mmParser = new OOTMMExpressionParser(workspace.Root, "mm", options, prices, itemGroups);
        areaOrder = ReadAreaOrder();
        locationAreas = ReadLocationAreas();
        legacyAreaNames = locationAreas.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);

        LoadEntrances(workspace.DataRoot);
        LoadPool(workspace.DataRoot);

        var items = BuildItems(workspace.Root);
        var baseAreas = BuildBaseAreas(workspace.DataRoot);
        AddGameStart(baseAreas);
        AddSeedGeneratedEvents(baseAreas);

        var variants = BuildMqVariants(workspace.DataRoot).ToList();
        var overlays = BuildRegionalOverlays(workspace.DataRoot).ToList();
        var pack = WorldBuilder.Pack("ootmm", "ootmm", "Ocarina of Time + Majora's Mask",
                OOTMMTypeScriptData.ReadVersion(workspace.Root))
            .AreaOrder(areaOrder)
            .Options(options.Definitions)
            .Tricks(options.Tricks)
            .ResolvedFactDefinitions(prices.FactDefinitions)
            .OptionNormalizationRules(options.NormalizationRules)
            .StateDimensions(BuildStateDimensions())
            .Symbols(ootParser.Symbols.Concat(mmParser.Symbols))
            .Objectives(BuildObjectives())
            .BaseWorld(WorldBuilder.World().Items(items).Areas(baseAreas.Values))
            .VariantGroups(variants)
            .Overlays(overlays);
        using var presets = typeof(OOTMMCorePackBuilder).Assembly.GetManifestResourceStream("MMR_Tracker_Game_OOTMM.Data.Presets.json")!;
        pack = pack.Presets(JsonSerializer.Deserialize<TrackerPresetDefinition[]>(presets, LogicPackSerializer.Options)!
            .Select(preset => preset with
            {
                Facts = OOTMMPriceCatalog.SeedPrices(pack, preset.Configuration.Values),
                Configuration = new LogicConfiguration { Values = preset.Configuration.Values
                    .Where(x => !OOTMMPriceCatalog.PriceSettings.Values.Contains(x.Key)).ToDictionary() },
            }));
        var compilation = CompileOrThrow(pack, new(), new(), "default settings");
        var serialized = LogicPackSerializer.Serialize(pack);

        outputPath ??= Path.Combine(
            OOTMMSourceWorkspace.FindRepositoryRoot(),
            "Games",
            "MMR Tracker Game OOTMM",
            "Logic Packs",
            "OOTMM.logicpack.json");
        outputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, serialized, new UTF8Encoding(false));
        return new OOTMMCorePackBuildResult(workspace.Root, outputPath, pack, compilation);
    }

    private static CompilationResult CompileOrThrow(
        LogicPackDefinition pack,
        LogicConfiguration configuration,
        ResolvedSeedFacts facts,
        string profile)
    {
        var compilation = new LogicCompiler().Compile(new CompilationRequest(pack, configuration, facts));
        if (compilation.Success) return compilation;

        var messages = string.Join(Environment.NewLine, compilation.Diagnostics
            .GroupBy(x => new { x.Severity, x.Code, x.Message })
            .OrderBy(x => x.Key.Code, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Message, StringComparer.Ordinal)
            .Select(x => $"{x.Key.Severity} {x.Key.Code}: {x.Key.Message} [{x.Count()} occurrence(s)]"));
        throw new InvalidDataException(
            $"The generated OOTMM pack did not compile with {profile}:{Environment.NewLine}{messages}");
    }

    private IReadOnlyList<ItemDefinition> BuildItems(string sourceRoot)
    {
        var ids = OOTMMTypeScriptData.ReadItemIds(sourceRoot).ToHashSet(StringComparer.Ordinal);
        var names = OOTMMTypeScriptData.ReadItemNames(sourceRoot);
        foreach (var check in pool.Values)
        {
            if (!StringComparer.Ordinal.Equals(check.Item, "NOTHING"))
                ids.Add(OOTMMExpressionParser.GameId(GameForLocation(check.Location), check.Item, '_'));
        }

        return ids.Order(StringComparer.Ordinal).Select(id =>
            WorldBuilder.Item(id, names.GetValueOrDefault(id) ?? Humanize(id))
                .NetworkIds(id)
                .Tags(GameTag(id), id switch
                {
                    "OOT_TRIFORCE" => "Ganon",
                    "MM_MASK_MAJORA" => "Majora",
                    _ => "item",
                })).ToArray();
    }

    private Dictionary<string, AreaDefinition> BuildBaseAreas(string dataRoot)
    {
        var result = new Dictionary<string, AreaDefinition>(StringComparer.Ordinal);
        var mqVanillaFiles = MqDungeons.Values.Select(x => x.Vanilla).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AddDirectory(Path.Combine(dataRoot, "world", "oot", "overworld"), "oot");
        AddDirectory(Path.Combine(dataRoot, "world", "oot", "boss"), "oot");
        AddDirectory(Path.Combine(dataRoot, "world", "oot", "dungeons"), "oot", x => !mqVanillaFiles.Contains(Path.GetFileName(x)));
        AddDirectory(Path.Combine(dataRoot, "world", "mm", "overworld"), "mm");
        AddDirectory(Path.Combine(dataRoot, "world", "mm", "boss"), "mm");
        AddDirectory(Path.Combine(dataRoot, "world", "mm", "dungeons"), "mm");
        return result;

        void AddDirectory(string directory, string game, Func<string, bool>? include = null)
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.yml", SearchOption.AllDirectories)
                         .Where(x => include?.Invoke(x) ?? true).Order(StringComparer.Ordinal))
            {
                foreach (var area in BuildAreas(file, game))
                {
                    if (!result.TryAdd(area.Id, area))
                        throw new InvalidDataException($"OOTMM source defines area '{area.Id}' more than once in the base world.");
                }
            }
        }
    }

    private IEnumerable<WorldVariantGroupDefinition> BuildMqVariants(string dataRoot)
    {
        foreach (var pair in MqDungeons)
        {
            var selector = options.Setting("mqDungeons", pair.Key);
            yield return WorldBuilder.VariantGroup($"oot.layout.{pair.Key}",
                WorldBuilder.Variant("vanilla", $"{pair.Key} Vanilla", Not(selector),
                    WorldBuilder.World().Areas(BuildAreas(Path.Combine(dataRoot, "world", "oot", "dungeons", pair.Value.Vanilla), "oot"))),
                WorldBuilder.Variant("mq", $"{pair.Key} Master Quest", selector,
                    WorldBuilder.World().Areas(BuildAreas(Path.Combine(dataRoot, "world", "oot", "dungeons_mq", pair.Value.Mq), "oot"))));
        }
    }

    private IEnumerable<WorldOverlayDefinition> BuildRegionalOverlays(string dataRoot)
    {
        var selector = options.Setting("jpLayouts", "DekuPalace");
        yield return WorldBuilder.Overlay("mm.layout.DekuPalace.us", Not(selector),
            WorldBuilder.World().Areas(BuildAreas(Path.Combine(dataRoot, "world", "mm", "us", "deku_palace_us.yml"), "mm")));
        yield return WorldBuilder.Overlay("mm.layout.DekuPalace.jp", selector,
            WorldBuilder.World().Areas(BuildAreas(Path.Combine(dataRoot, "world", "mm", "jp", "deku_palace_jp.yml"), "mm")));
    }

    private IReadOnlyList<AreaDefinition> BuildAreas(string file, string game)
    {
        var source = yaml.Deserialize<Dictionary<string, OOTMMWorldAreaSource>>(File.ReadAllText(file));
        return source.Select(x => BuildArea(game, x.Key, x.Value)).ToArray();
    }

    private AreaDefinition BuildArea(string game, string rawName, OOTMMWorldAreaSource source)
    {
        var id = OOTMMExpressionParser.GameId(game, rawName, ' ');
        var parser = game == "oot" ? ootParser : mmParser;
        var mappedArea = (source.locations ?? [])
            .Select(x => OOTMMExpressionParser.GameId(game, x.Key, ' '))
            .Where(locationAreas.ContainsKey)
            .Select(x => CanonicalAreaName(locationAreas[x]))
            .Distinct(StringComparer.Ordinal)
            .SingleOrDefault();
        var fallbackArea = mappedArea ?? FindFriendlyArea(rawName);
        var locations = new List<LocationDefinition>();
        foreach (var pair in source.locations ?? [])
        {
            var locationId = OOTMMExpressionParser.GameId(game, pair.Key, ' ');
            pool.TryGetValue(locationId, out var check);
            var requirement = parser.Parse(pair.Value, locationId);
            var isTingleProxy = locationId.StartsWith("MM Tingle Map ", StringComparison.Ordinal) &&
                rawName.StartsWith("Tingle ", StringComparison.Ordinal);
            locations.Add(WorldBuilder.Location(locationId, pair.Key)
                .DisplayArea(isTingleProxy
                    ? rawName switch
                    {
                        "Tingle Town" => "North Clock Town",
                        "Tingle Swamp" => "Road to Southern Swamp",
                        "Tingle Mountain" => "Twin Islands",
                        "Tingle Ranch" => "Milk Road",
                        "Tingle Great Bay" => "Great Bay Coast",
                        "Tingle Ikana" => "Ikana Canyon",
                        _ => rawName,
                    }
                    : locationAreas.TryGetValue(locationId, out var locationArea)
                        ? CanonicalAreaName(locationArea)
                        : mappedArea ??
                          (check is not null ? sceneAreas.GetValueOrDefault(check.Scene) : null) ??
                          FindFriendlyArea(pair.Key, rawName))
                .Requirement(requirement)
                .OriginalItem(check is null || check.Item == "NOTHING"
                    ? null
                    : OOTMMExpressionParser.GameId(game, check.Item, '_'))
                .ValidItemTypes(locationId switch
                    {
                        "OOT_BOSS_GANON" => "Ganon",
                        "MM_BOSS_MAJORA" => "Majora",
                        _ => "item",
                    })
                .Facts(FactIds(requirement, parser.Symbols).Distinct(StringComparer.Ordinal))
                .Tags(Tags(game, source, check?.Type))
                .NetworkIds(check is null ? [] : new[] { check.Location }));
        }
        foreach (var pair in source.gossip ?? [])
        {
            var locationId = OOTMMExpressionParser.GameId(game, pair.Key, ' ');
            var requirement = parser.Parse(pair.Value, locationId);
            locations.Add(WorldBuilder.Hint(locationId, pair.Key)
                .DisplayArea("Hints")
                .Requirement(requirement)
                .Facts(FactIds(requirement, parser.Symbols).Distinct(StringComparer.Ordinal))
                .Tags(Tags(game, source, "gossip")));
        }

        var events = (source.events ?? []).Select(pair =>
        {
            var eventId = OOTMMExpressionParser.GameId(game, pair.Key, '_');
            var requirement = parser.Parse(pair.Value, eventId);
            return WorldBuilder.Event(eventId, requirement)
                .Facts(FactIds(requirement, parser.Symbols).Distinct(StringComparer.Ordinal));
        }).ToArray();

        var exits = (source.exits ?? []).Select(pair =>
            BuildEntrance(game, id, pair.Key, pair.Value, source, fallbackArea)).ToArray();
        var transitions = BuildStateTransitions(game, id, source);
        return WorldBuilder.Area(id, rawName)
            .Locations(locations)
            .Events(events)
            .Entrances(exits)
            .StateTransitions(transitions)
            .StateExpansions(BuildStateExpansions(game, id, source, parser))
            .Tags(Tags(game, source));
    }

    private EntranceDefinition BuildEntrance(
        string game,
        string areaId,
        string rawTarget,
        string requirement,
        OOTMMWorldAreaSource area,
        string displayArea)
    {
        var target = OOTMMExpressionParser.GameId(game, rawTarget, ' ');
        entranceIds.TryGetValue((areaId, target), out var upstreamId);
        entranceSources.TryGetValue(upstreamId ?? string.Empty, out var metadata);
        var id = upstreamId ?? $"{areaId} -> {target}";
        var parser = game == "oot" ? ootParser : mmParser;
        var parsedRequirement = parser.Parse(requirement, id);
        // The UI groups exits beneath their source area, so use the compact exit label.
        return WorldBuilder.Entrance(id, rawTarget, target)
            .DisplayArea(displayArea)
            .ReverseEntrance(metadata?.reverse)
            .Requirement(parsedRequirement)
            .Facts(FactIds(parsedRequirement, parser.Symbols).Distinct(StringComparer.Ordinal))
            // Capability comes from the upstream entrance table. Actual randomization
            // belongs to seed imports and the pool editor, never a logic option.
            .CanShuffle(metadata is not null)
            .Tags(new[] { game, area.dungeon is null ? null : $"dungeon:{area.dungeon}", metadata?.type is null ? null : $"entrance:{metadata.type}" }
                .Where(x => x is not null)!);
    }


    private static IReadOnlyList<StateTransitionDefinition> BuildStateTransitions(
        string game,
        string areaId,
        OOTMMWorldAreaSource source)
    {
        var transitions = new List<StateTransitionDefinition>();
        var ageChange = source.age_change ?? game == "oot";
        if (ageChange)
        {
            transitions.Add(Age("child", "adult"));
            transitions.Add(Age("adult", "child"));
        }
        return transitions;

        StateTransitionDefinition Age(string from, string to) => StateBuilder.Transition(
            $"{areaId} / age / {from} to {to}",
            All(State("age", from), Event("OOT_TIME_TRAVEL")),
            StateBuilder.Assign("age", to));
    }

    private static IReadOnlyList<AreaStateExpansionDefinition> BuildStateExpansions(
        string game,
        string areaId,
        OOTMMWorldAreaSource source,
        OOTMMExpressionParser parser)
    {
        if (game == "mm")
        {
            return
            [
                StateBuilder.ExpandForward("mmTime", (source.stay ?? [])
                        .ToDictionary(
                            x => x.Key,
                            x => parser.Parse(x.Value, $"{areaId} stay at {x.Key}"),
                            StringComparer.Ordinal)),
            ];
        }

        var result = new List<AreaStateExpansionDefinition>
        {
            StateBuilder.Include("mmTime", OOTMMExpressionParser.MmTimeSlices[0]),
        };
        string[] ootTimes = source.time switch
        {
            "flow" => ["day", "night", "dusk"],
            "day" => ["day"],
            "night" => ["night"],
            _ => [],
        };
        if (ootTimes.Length > 0)
        {
            result.Add(StateBuilder.Include("ootTime", ootTimes));
        }
        return result;
    }

    private void AddGameStart(Dictionary<string, AreaDefinition> areas)
    {
        if (!areas.ContainsKey("OOT SPAWN") || !areas.ContainsKey("MM Clock Town From Clock Tower"))
        {
            throw new InvalidDataException("OOTMM sources did not contain both expected spawn areas.");
        }

        areas.Add("OOTMM START", WorldBuilder.Area("OOTMM START", "Game Start")
            .Start(
                StateBuilder.Initial(("age", "child"), ("mmTime", OOTMMExpressionParser.MmTimeSlices[0])),
                StateBuilder.Initial(("age", "adult"), ("mmTime", OOTMMExpressionParser.MmTimeSlices[0])))
            .Entrances(
                WorldBuilder.Entrance("OOTMM start -> OOT", "Start in Ocarina of Time", "OOT SPAWN")
                    .Requirement(new AnyExpression(options.Setting("games", "oot"), options.Setting("games", "ootmm"))),
                WorldBuilder.Entrance("OOTMM start -> MM", "Start in Majora's Mask", "MM Clock Town From Clock Tower")
                    .Requirement(options.Setting("games", "mm")))
            .Tags("system"));
    }

    private static void AddSeedGeneratedEvents(Dictionary<string, AreaDefinition> areas)
    {
        if (!areas.TryGetValue("OOTMM START", out var spawn)) return;

        var generated = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["OOT_WISP_CLEAR_STATE_LAKE"] = "Water",
            ["MM_WISP_CLEAR_STATE_WOODFALL"] = "WF",
            ["MM_WISP_CLEAR_STATE_SNOWHEAD"] = "SH",
            ["MM_WISP_CLEAR_STATE_GREAT_BAY"] = "GB",
            ["MM_WISP_CLEAR_STATE_IKANA"] = "IST",
        };
        var events = generated.Select(x => WorldBuilder.Event(x.Key,
            Fact($"preCompletedDungeon:{x.Value}", new BooleanOptionValue(true))));
        areas[spawn.Id] = spawn.Events(spawn.Events.Concat(events));
    }

    private void LoadEntrances(string dataRoot)
    {
        entranceSources = yaml.Deserialize<Dictionary<string, OOTMMEntranceSource>>(
            File.ReadAllText(Path.Combine(dataRoot, "defs", "entrances.yml")));
        entranceIds = entranceSources
            .Where(x => x.Value.areas?.Length == 2)
            .GroupBy(x => (x.Value.areas![0], x.Value.areas![1]))
            .ToDictionary(x => x.Key, x => x.First().Key);
    }

    private void LoadPool(string dataRoot)
    {
        pool = new Dictionary<string, OOTMMPoolSource>(StringComparer.Ordinal);
        foreach (var game in new[] { "oot", "mm" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(dataRoot, "checks", game), "*.xml", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                foreach (var check in XDocument.Load(file).Descendants().Where(x => x.Attribute("location") is not null))
                {
                    var id = OOTMMExpressionParser.GameId(game, (string)check.Attribute("location")!, ' ');
                    var scene = (string?)check.Attribute("scene") ?? (string?)check.Ancestors("scene").First().Attribute("id") ?? "NONE";
                    pool[id] = new OOTMMPoolSource(id, (string?)check.Attribute("type") ?? check.Name.LocalName,
                        OOTMMExpressionParser.GameId(game, scene, '_'), (string)check.Attribute("item")!);
                }
            }
        }
        sceneAreas = pool.Values
            .Where(x => locationAreas.ContainsKey(x.Location))
            .GroupBy(x => x.Scene, StringComparer.Ordinal)
            .Select(x => new
            {
                Scene = x.Key,
                Areas = x.Select(y => CanonicalAreaName(locationAreas[y.Location]))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
            })
            .Where(x => x.Areas.Length == 1)
            .ToDictionary(x => x.Scene, x => x.Areas[0], StringComparer.Ordinal);
    }

    private static IReadOnlyList<StateDimensionDefinition> BuildStateDimensions()
    {
        var dimensions = new List<StateDimensionDefinition>
        {
            StateBuilder.Dimension("age", "child", "child", "adult"),
            StateBuilder.Dimension("ootTime", "none", "none", "day", "night", "dusk"),
            StateBuilder.Dimension("mmTime", OOTMMExpressionParser.MmTimeSlices[0], OOTMMExpressionParser.MmTimeSlices),
        };
        dimensions.AddRange(OOTMMExpressionParser.ConstraintFlags.Select(x =>
            StateBuilder.Dimension($"constraint.{x}", "unknown", "unknown", "on", "off").UnconstrainedValue("unknown")));
        return dimensions;
    }

    private IReadOnlyList<ObjectiveDefinition> BuildObjectives() =>
    [
        Goal("any", "Defeat either final boss", new AnyExpression(
            new EventExpression("OOT_GANON"),
            new EventExpression("MM_MAJORA"))),
        Goal("ganon", "Defeat Ganon", new EventExpression("OOT_GANON")),
        Goal("majora", "Defeat Majora", new EventExpression("MM_MAJORA")),
        Goal("both", "Defeat Ganon and Majora", new AllExpression(
            new EventExpression("OOT_GANON"),
            new EventExpression("MM_MAJORA"))),
        Goal("triforce", "Collect the required Triforce pieces", new ConfiguredItemCountExpression
        {
            ItemId = "SHARED_TRIFORCE",
            Minimum = new OptionIntegerExpression("triforceGoal"),
        }),
        Goal("triforce3", "Collect Power, Wisdom, and Courage", new AllExpression(
            new ItemCountExpression("SHARED_TRIFORCE_POWER"),
            new ItemCountExpression("SHARED_TRIFORCE_WISDOM"),
            new ItemCountExpression("SHARED_TRIFORCE_COURAGE"))),
    ];

    private ObjectiveDefinition Goal(string value, string name, LogicExpression requirement) =>
        WorldBuilder.Objective($"goal.{value}", name, requirement).EnabledWhen(options.Setting("goal", value));

    private static HashSet<string> Tags(string game, OOTMMWorldAreaSource source, string? extra = null) =>
        new(new[]
            {
                game,
                source.region is null ? null : $"region:{source.region}",
                source.dungeon is null ? null : $"dungeon:{source.dungeon}",
                source.boss == true ? "boss" : null,
                extra,
            }
            .Where(x => x is not null)!, StringComparer.Ordinal);

    // Follow source macros and numeric thresholds, but keep area/event prerequisites
    // on their own entries rather than spreading their facts to every downstream check.
    private IEnumerable<string> FactIds(object expression, IReadOnlyDictionary<string, LogicExpression> symbols) => expression switch
    {
        FactExpression fact when declaredFactIds.Contains(fact.FactId) => [fact.FactId],
        FactIntegerExpression fact when declaredFactIds.Contains(fact.FactId) => [fact.FactId],
        AllExpression all => all.Terms.SelectMany(term => FactIds(term, symbols)),
        AnyExpression any => any.Terms.SelectMany(term => FactIds(term, symbols)),
        NotExpression not => FactIds(not.Term, symbols),
        SymbolExpression symbol => FactIds(symbols[symbol.SymbolId], symbols),
        StateReferenceExpression reference => FactIds(reference.Reference, symbols),
        ConfiguredItemCountExpression item => FactIds(item.Minimum, symbols),
        ConfiguredCheckedLocationCountExpression locations => FactIds(locations.Minimum, symbols),
        ConfiguredItemGroupCountExpression group => FactIds(group.Minimum, symbols)
            .Concat(group.Groups.SelectMany(term => FactIds(term.EnabledWhen, symbols))),
        ItemGroupSumExpression group => group.Groups.SelectMany(term => FactIds(term.EnabledWhen, symbols)),
        AddIntegerExpression add => add.Terms.SelectMany(term => FactIds(term, symbols)),
        MinIntegerExpression min => min.Terms.SelectMany(term => FactIds(term, symbols)),
        MaxIntegerExpression max => max.Terms.SelectMany(term => FactIds(term, symbols)),
        ConditionalIntegerExpression conditional => FactIds(conditional.When, symbols)
            .Concat(FactIds(conditional.Then, symbols)).Concat(FactIds(conditional.Otherwise, symbols)),
        _ => [],
    };

    private static string GameForLocation(string id) => id.StartsWith("MM ", StringComparison.Ordinal) ? "mm" : "oot";
    private static string GameTag(string id) => id.StartsWith("MM_", StringComparison.Ordinal) ? "mm" : id.StartsWith("OOT_", StringComparison.Ordinal) ? "oot" : "shared";
    private static string Humanize(string id) => id.Replace('_', ' ');

    private string FindFriendlyArea(params string[] sourceNames)
    {
        foreach (var sourceName in sourceNames)
        {
            var normalizedSource = NormalizeAreaName(sourceName);
            var special = normalizedSource switch
            {
                var x when x.StartsWith("goronrace", StringComparison.Ordinal) => "Goron Race Items",
                var x when x.StartsWith("dekuplayground", StringComparison.Ordinal) => "Deku Playground Items",
                var x when x.StartsWith("butlerrace", StringComparison.Ordinal) => "Butler Race Items",
                var x when x.StartsWith("beneaththegraveyard", StringComparison.Ordinal) => "Ikana Graveyard",
                var x when x.StartsWith("jabujabu", StringComparison.Ordinal) => "Jabu-Jabu's Belly",
                var x when x.StartsWith("lottery", StringComparison.Ordinal) => "West Clock Town",
                _ => null,
            };
            if (special is not null) return special;

            var match = areaOrder
                .Select((name, index) => new { Name = name, Index = index, Normalized = NormalizeAreaName(name) })
                .Where(x => normalizedSource.StartsWith(x.Normalized, StringComparison.Ordinal))
                .OrderByDescending(x => x.Normalized.Length)
                .ThenByDescending(x => legacyAreaNames.Contains(x.Name))
                .ThenBy(x => x.Index)
                .FirstOrDefault();
            if (match is not null) return match.Name;
        }
        return sourceNames[^1];
    }

    private string CanonicalAreaName(string value) => areaOrder
        .Where(x => StringComparer.Ordinal.Equals(NormalizeAreaName(x), NormalizeAreaName(value)))
        .OrderByDescending(legacyAreaNames.Contains)
        .FirstOrDefault() ?? value;

    private static string NormalizeAreaName(string value)
    {
        value = value
            .Replace("'s", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("s'", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (value.StartsWith("MQ ", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("JP ", StringComparison.OrdinalIgnoreCase))
        {
            value = value[3..];
        }
        return new string(value.Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray());
    }

    private static IReadOnlyList<string> ReadAreaOrder()
    {
        const string resourceName = "MMR_Tracker_Game_OOTMM.Presentation.AreaOrder.txt";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException($"Embedded presentation resource '{resourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyDictionary<string, string> ReadLocationAreas()
    {
        const string resourceName = "MMR_Tracker_Game_OOTMM.Presentation.LocationAreas.json";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException($"Embedded presentation resource '{resourceName}' was not found.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidDataException($"Embedded presentation resource '{resourceName}' was empty.");
    }
}

public sealed class OotmmLogicPackExporter : ILogicPackExporter
{
    public string Id => "ootmm.logic-pack";
    public string Name => "Ocarina of Time + Majora's Mask";

    public LogicPackExportResult Export(LogicPackExportRequest request)
    {
        var result = new OOTMMCorePackBuilder().Build(request.SourcePath, request.OutputPath);
        return new LogicPackExportResult(
            result.Pack,
            result.OutputPath,
            [
                $"Areas: {result.DefaultCompilation.World!.Areas.Count}",
                $"Items: {result.DefaultCompilation.World.Items.Count}",
            ]);
    }
}
