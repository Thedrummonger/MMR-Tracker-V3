using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.Building;

namespace MMR_Tracker_Game_OOTMM.Exporting;

internal sealed class OOTMMOptionCatalog
{
    private static readonly HashSet<string> LogicSettings = new(StringComparer.Ordinal)
    {
        "games", "goal", "triforceGoal",
        "smallKeyShuffleOot", "smallKeyShuffleMm", "smallKeyShuffleChestGame",
        "bossKeyShuffleOot", "bossKeyShuffleMm", "smallKeyRingOot", "smallKeyRingMm",
        "silverRupeePouches", "ganonBossKey", "shufflePotsMm", "shuffleMasterSword", "pondFishShuffle",
        "songEventsShuffleOot", "songEventsShuffleMm", "ganonTrials", "moonCrash",
        "startingAgeOot", "startingAgeMm", "timeTravelSword", "doorOfTime", "ageChange", "dekuTree",
        "openDungeonsOot", "openDungeonsMm", "clearStateDungeonsMm", "beneathWell",
        "kakarikoGate", "openZdShortcut", "zoraKing", "gerudoFortress", "skipZelda", "openMoon",
        "moon", "lacs", "rainbowBridge", "majoraChild", "bossWarpPads", "regionState",
        "freeScarecrowOot", "freeScarecrowMm", "ootPreplantedBeans", "crossAge",
        "hookshotAnywhereOot", "hookshotAnywhereMm", "climbMostSurfacesOot",
        "restoreBrokenActors", "alterLostWoodsExits", "progressiveShieldsOot", "progressiveSwordsOot",
        "progressiveGoronLullabyMm", "progressiveGoronLullabyOot", "progressiveClocks",
        "stoneAgonyMm", "sticksNutsUpgradesMm", "sticksNutsUpgradesInitial", "fairyOcarinaMm",
        "blueFireArrows", "iceArrowPlatformsOot", "sunlightArrows", "shortHookshotMm",
        "bronzeScale", "childWallets", "colossalWallets", "bottomlessWallets", "magicalRupee",
        "bombchuBehaviorOot", "bombchuBehaviorMm", "spellFireMm", "spellWindMm", "spellLoveMm",
        "bootsIronMm", "bootsHoverMm", "tunicZoraMm", "scalesMm", "strengthMm", "kegStrength3",
        "hammerMm", "boomerangMm", "gfsOot", "spinUpgradeOot", "extraChildSwordsOot", "dekuShieldMm",
        "blastMaskOot", "stoneMaskOot", "powderKegOot", "ocarinaButtonsShuffleOot", "ocarinaButtonsShuffleMm",
        "shovelOot", "shovelMm", "soulsEnemyOot", "soulsEnemyMm", "soulsBossOot", "soulsBossMm",
        "soulsNpcOot", "soulsNpcMm", "soulsAnimalOot", "soulsAnimalMm", "soulsMiscOot", "soulsMiscMm",
        "rustyKeysOot", "rustyKeysMm", "clocksMm", "clocksOot", "songOfDoubleTimeOot",
        "sharedStoneAgony", "sharedSpinUpgrade", "sharedNutsSticks", "sharedBows", "sharedBombBags",
        "sharedMagic", "sharedMagicArrowIce", "sharedMagicArrowLight", "sharedOcarina",
        "sharedMaskBlast", "sharedMaskStone", "sharedPowderKeg", "sharedWallets", "sharedSwords",
        "sharedShields", "sharedSoulsEnemy", "sharedSoulsNpc", "sharedSoulsAnimal", "sharedSoulsMisc",
        "sharedOcarinaButtons", "sharedBombchu", "sharedSpellFire", "sharedSpellWind", "sharedSpellLove",
        "sharedBootsIron", "sharedBootsHover", "sharedTunicGoron", "sharedTunicZora", "sharedScales",
        "sharedStrength", "sharedHammer", "sharedBoomerang", "sharedGFS", "sharedSlingshot",
        "sharedMaskGerudo", "sharedMaskSkull", "sharedMaskSpooky", "sharedBottles",
        "agelessSwords", "agelessShields", "agelessTunics", "agelessBoots", "agelessSticks",
        "agelessBoomerang", "agelessHammer", "agelessGFS", "agelessHookshot", "agelessSlingshot",
        "agelessBow", "agelessChildTrade", "agelessStrength", "agelessSoaring",
        "erBoss", "erDungeons", "erMajorDungeons", "erMinorDungeons", "erGanonCastle", "erGanonTower",
        "erMoon", "erSpiderHouses", "erPirateFortress", "erBeneathWell", "erIkanaCastle", "erSecretShrine",
        "erGrottos", "erIndoorsMajor", "erIndoorsExtra", "erIndoorsTelescopes", "erIndoorsGameLinks",
        "erRegions", "erOverworld", "erWallmasters", "erWarps", "erOneWaysMajor", "erOneWaysIkana",
        "erOneWaysSongs", "erOneWaysStatues", "erOneWaysOwls", "mqDungeons", "jpLayouts",
        "openMaskShop", "bowSlingshotBreakHives", "autoInvert",
    };

    private readonly Dictionary<string, OptionDefinition> definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TrickDefinition> trickDefinitions = new(StringComparer.Ordinal);
    private int nextOrder;

    public OOTMMOptionCatalog(
        IEnumerable<OOTMMSettingSource> settings,
        IEnumerable<OOTMMTrickSource> tricks)
    {
        foreach (var setting in settings)
        {
            if (LogicSettings.Contains(setting.Key))
                definitions[setting.Key] = CreateDefinition(setting, nextOrder);
            nextOrder++;
        }

        foreach (var trick in tricks)
        {
            trickDefinitions[trick.Id] = OptionBuilder.Trick(trick.Id, trick.Name)
                .Description(trick.Description).Category("main.logic").Order(trickDefinitions.Count);
        }
        AddSpecialConditionOptions();
        ConfigureGameDependentGoals();
    }

    public IReadOnlyList<OptionDefinition> Definitions => definitions.Values.OrderBy(x => x.Order).ToArray();
    public IReadOnlyList<TrickDefinition> Tricks => trickDefinitions.Values.OrderBy(x => x.Order).ToArray();
    public IReadOnlyList<OptionNormalizationRule> NormalizationRules { get; private set; } = [];

    public LogicExpression Setting(string key, string? value)
    {
        if (!definitions.TryGetValue(key, out var definition))
        {
            definition = value is null
                ? OptionBuilder.Boolean(key, Humanize(key)).Order(nextOrder++)
                : OptionBuilder.Choice(key, Humanize(key), value,
                    [OptionBuilder.Value(value, Humanize(value))]).Order(nextOrder++);
            definitions[key] = definition;
        }

        return definition switch
        {
            BooleanOptionDefinition => new OptionExpression
            {
                OptionId = key,
                Value = new BooleanOptionValue(true),
            },
            SetOptionDefinition => ResolvedSetMember(key, value ?? string.Empty),
            NumberOptionDefinition when long.TryParse(value, out var number) => new OptionExpression
            {
                OptionId = key,
                Value = new NumberOptionValue(number),
            },
            _ => Choice(key, value ?? string.Empty),
        };
    }

    public LogicExpression Trick(string id)
    {
        if (!trickDefinitions.ContainsKey(id))
        {
            trickDefinitions[id] = OptionBuilder.Trick(id, Humanize(id))
                .Category("main.logic").Order(trickDefinitions.Count);
        }
        return LogicBuilder.Trick(id);
    }

    public LogicExpression Special(
        string id,
        IReadOnlyDictionary<string, IReadOnlyList<string>> groups)
    {
        var prefix = $"special.{id.ToLowerInvariant()}";
        return new ConfiguredItemGroupCountExpression
        {
            Minimum = new OptionIntegerExpression($"{prefix}.count"),
            Groups =
            [
                Group("stones", groups.GetValueOrDefault("STONES") ?? []),
                Group("medallions", groups.GetValueOrDefault("MEDALLIONS") ?? []),
                Group("remains", groups.GetValueOrDefault("REMAINS") ?? []),
                Group("skullsGold", ["OOT_GS_TOKEN"], ItemGroupCountMode.TotalCopies),
                Group("skullsSwamp", ["MM_GS_TOKEN_SWAMP"], ItemGroupCountMode.TotalCopies),
                Group("skullsOcean", ["MM_GS_TOKEN_OCEAN"], ItemGroupCountMode.TotalCopies),
                Group("fairiesWF", ["MM_STRAY_FAIRY_WF"], ItemGroupCountMode.TotalCopies),
                Group("fairiesSH", ["MM_STRAY_FAIRY_SH"], ItemGroupCountMode.TotalCopies),
                Group("fairiesGB", ["MM_STRAY_FAIRY_GB"], ItemGroupCountMode.TotalCopies),
                Group("fairiesST", ["MM_STRAY_FAIRY_ST"], ItemGroupCountMode.TotalCopies),
                Group("fairyTown", ["MM_STRAY_FAIRY_TOWN"], ItemGroupCountMode.TotalCopies),
                Group("masksRegular", groups.GetValueOrDefault("MASKS_REGULAR") ?? []),
                Group("masksTransform", groups.GetValueOrDefault("MASKS_TRANSFORM") ?? []),
                Group("masksOot", groups.GetValueOrDefault("MASKS_OOT") ?? []),
                Group("triforce", ["SHARED_TRIFORCE"], ItemGroupCountMode.TotalCopies),
                Group("coinsRed", ["OOT_COIN_RED"], ItemGroupCountMode.TotalCopies),
                Group("coinsGreen", ["OOT_COIN_GREEN"], ItemGroupCountMode.TotalCopies),
                Group("coinsBlue", ["OOT_COIN_BLUE"], ItemGroupCountMode.TotalCopies),
                Group("coinsYellow", ["OOT_COIN_YELLOW"], ItemGroupCountMode.TotalCopies),
            ],
        };

        ItemCountGroupDefinition Group(
            string field,
            IReadOnlyList<string> items,
            ItemGroupCountMode mode = ItemGroupCountMode.DistinctItems) => new()
            {
                ItemIds = items,
                Mode = mode,
                EnabledWhen = new OptionExpression
                {
                    OptionId = $"{prefix}.{field}",
                    Value = new BooleanOptionValue(true),
                },
            };
    }

    private void AddSpecialConditionOptions()
    {
        var fields = new (string Id, string Name)[]
        {
            ("stones", "Spiritual Stones"),
            ("medallions", "Medallions"),
            ("remains", "Boss Remains"),
            ("skullsGold", "Gold Skulltula Tokens"),
            ("skullsSwamp", "Swamp Skulltula Tokens"),
            ("skullsOcean", "Ocean Skulltula Tokens"),
            ("fairiesWF", "Stray Fairies (Woodfall)"),
            ("fairiesSH", "Stray Fairies (Snowhead)"),
            ("fairiesGB", "Stray Fairies (Great Bay)"),
            ("fairiesST", "Stray Fairies (Stone Tower)"),
            ("fairyTown", "Clock Town Stray Fairy"),
            ("masksRegular", "Regular Masks (MM)"),
            ("masksTransform", "Transformation Masks (MM)"),
            ("masksOot", "Masks (OoT)"),
            ("triforce", "Triforce Pieces"),
            ("coinsRed", "Coins (Red)"),
            ("coinsGreen", "Coins (Green)"),
            ("coinsBlue", "Coins (Blue)"),
            ("coinsYellow", "Coins (Yellow)"),
        };

        foreach (var special in new[] { "bridge", "moon", "lacs", "ganon_bk", "majora" })
        {
            var category = $"special.{special}";
            foreach (var field in fields)
            {
                AddOrReplace(OptionBuilder.Boolean($"{category}.{field.Id}", field.Name).Category(category));
            }
            AddOrReplace(OptionBuilder.Number($"{category}.count", "Items Required")
                .Category(category).Default(0).Minimum(0).Maximum(999));
        }
    }

    private void ConfigureGameDependentGoals()
    {
        if (definitions.GetValueOrDefault("goal") is not ChoiceOptionDefinition goal)
        {
            return;
        }

        var hasOot = new AnyExpression(Choice("games", "oot"), Choice("games", "ootmm"));
        var hasMm = new AnyExpression(Choice("games", "mm"), Choice("games", "ootmm"));
        var hasBoth = Choice("games", "ootmm");
        definitions["goal"] = goal with
        {
            Choices = goal.Choices.Select(choice => choice with
            {
                ActiveWhen = choice.Value switch
                {
                    "any" or "both" => hasBoth,
                    "ganon" => hasOot,
                    "majora" => hasMm,
                    _ => choice.ActiveWhen,
                },
            }).ToArray(),
        };

        LogicExpression IsGoal(params string[] values) => new AnyExpression(values.Select(x => Choice("goal", x)).ToArray());
        NormalizationRules =
        [
            new OptionNormalizationRule
            {
                Id = "games.oot.goal",
                When = new AllExpression(
                    Choice("games", "oot"),
                    IsGoal("any", "both", "majora")),
                Assign = new Dictionary<string, OptionValue>
                {
                    ["goal"] = new ChoiceOptionValue("ganon"),
                },
            },
            new OptionNormalizationRule
            {
                Id = "games.mm.goal",
                When = new AllExpression(
                    Choice("games", "mm"),
                    IsGoal("any", "both", "ganon")),
                Assign = new Dictionary<string, OptionValue>
                {
                    ["goal"] = new ChoiceOptionValue("majora"),
                },
            },
        ];
    }

    private void AddOrReplace(OptionDefinition definition) =>
        definitions[definition.Id] = definition.Order(nextOrder++);

    private static OptionDefinition CreateDefinition(OOTMMSettingSource source, int order)
    {
        OptionDefinition definition = source.Type switch
        {
            "boolean" => OptionBuilder.Boolean(source.Key, source.Name)
                .Default(bool.TryParse(source.Default, out var value) && value),
            "number" => OptionBuilder.Number(source.Key, source.Name)
                .Default(long.TryParse(source.Default, out var value) ? value : 0)
                .Minimum(source.Minimum ?? 0).Maximum(source.Maximum ?? 999),
            "set" => OptionBuilder.Set(source.Key, source.Name, Choices(source)).Default(SetDefault(source.Default)),
            _ => OptionBuilder.Choice(source.Key, source.Name,
                source.Default ?? source.Values.FirstOrDefault().Value ?? string.Empty, Choices(source)),
        };
        return definition.Description(source.Description).Category(source.Category).Order(order);
    }

    private static IReadOnlyList<ChoiceDefinition> Choices(OOTMMSettingSource source) => source.Values
        .Select(x => OptionBuilder.Value(x.Value, x.Name).Description(x.Description))
        .ToArray();

    private static SetOptionValue SetDefault(string? value) => value switch
    {
        "all" => new SetOptionValue { Mode = SetSelectionMode.All },
        "random" => new SetOptionValue { Mode = SetSelectionMode.Random },
        _ => new SetOptionValue { Mode = SetSelectionMode.None },
    };

    private static OptionExpression Choice(string key, string value) => new()
    {
        OptionId = key,
        Value = new ChoiceOptionValue(value),
    };

    private static LogicExpression ResolvedSetMember(string key, string value)
    {
        var selected = new OptionExpression
        {
            OptionId = key,
            Comparison = ValueComparison.Contains,
            Value = new ChoiceOptionValue(value),
        };
        var excluded = new OptionExpression
        {
            OptionId = key,
            Comparison = ValueComparison.DefinitelyExcludes,
            Value = new ChoiceOptionValue(value),
        };
        return new AnyExpression(
            selected,
            new AllExpression(
                new NotExpression(selected),
                new NotExpression(excluded),
                new FactExpression
                {
                    FactId = $"setting:{key}:{value}",
                    Value = new BooleanOptionValue(true),
                }));
    }

    private static string Humanize(string id)
    {
        if (StringComparer.Ordinal.Equals(id, id.ToUpperInvariant()))
        {
            return id.Replace('_', ' ');
        }
        return System.Text.RegularExpressions.Regex
            .Replace(id, "(?<!^)([A-Z])", " $1")
            .Replace('_', ' ');
    }
}
