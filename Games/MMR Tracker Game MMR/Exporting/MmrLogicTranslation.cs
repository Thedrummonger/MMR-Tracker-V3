using System.Text.Json;
using MMR_Tracker_Core.Building;
using MMR_Tracker_Core.TrackerObjects;
using static MMR_Tracker_Core.Building.LogicBuilder;
using static MMR_Tracker_Game_MMR.Exporting.MmrPackBuilder;

namespace MMR_Tracker_Game_MMR.Exporting;

public sealed class MmrLogicTranslation
{
    private readonly MmrSource _source;
    private readonly bool _casual;
    private readonly Dictionary<string, string> _itemIds;
    private readonly Dictionary<string, (string[] Items, int Count)> _upgradeHelpers = new();
    private readonly List<ResolvedFactDefinition> _facts = [];
    private readonly string? _bombchuHelper;
    public Dictionary<string, LogicExpression> Symbols { get; } = new();
    public Dictionary<string, MmrRule> Rules { get; }
    public Dictionary<string, MmrItem> Items { get; }
    public MmrSettingExpressions Settings { get; }
    public string[] Eggs { get; }
    public IReadOnlyList<ResolvedFactDefinition> FactDefinitions => _facts;
    private static readonly string[][] Upgrades =
    [
        ["ItemBow", "UpgradeBigQuiver", "UpgradeBiggestQuiver"],
        ["ItemBombBag", "UpgradeBigBombBag", "UpgradeBiggestBombBag"],
        ["StartingSword", "UpgradeRazorSword", "UpgradeGildedSword"],
        ["UpgradeAdultWallet", "UpgradeGiantWallet", "UpgradeRoyalWallet"],
        ["FairyMagic", "FairyDoubleMagic"],
        ["SongLullabyIntro", "SongLullaby"],
    ];

    public MmrLogicTranslation(MmrSource source, MmrLogicFile file, bool casual)
    {
        _source = source;
        _casual = casual;
        Items = source.Items.ToDictionary(x => x.Id, StringComparer.Ordinal);
        Rules = file.Logic.ToDictionary(x => x.Id, StringComparer.Ordinal);
        Settings = new(source);
        _itemIds = source.Items.Where(x => x.Name is not null).GroupBy(x => x.Name!)
            .SelectMany(group => group.Select(item => (item.Id, Canonical: group.First().Id)))
            .ToDictionary(x => x.Id, x => x.Canonical, StringComparer.Ordinal);
        Eggs = Rules.GetValueOrDefault("ZoraEggAll")?.RequiredItems.ToArray() ?? [];
        foreach (var egg in Eggs) _itemIds.TryAdd(egg, egg);
        var bombchuPacks = new[] { "ChestInvertedStoneTowerBombchu10", "ChestLinkTrialBombchu10", "ShopItemBombsBombchu10" };
        _bombchuHelper = Rules.Values.FirstOrDefault(rule => rule.RequiredItems.Count == 0 && rule.ConditionalItems.Count == 3 &&
            rule.ConditionalItems.All(c => c.Count == 1 && bombchuPacks.Contains(c[0])))?.Id;
        Settings.Boolean("ProgressiveUpgrades");
        Settings.Number("RequiredBossRemains");
        Settings.Number("RequiredZoraEggs");
        foreach (var group in Upgrades)
        {
            for (var i = 0; i < group.Length; i++)
            {
                var alternatives = group.Skip(i).ToHashSet();
                foreach (var rule in Rules.Values.Where(rule => rule.RequiredItems.Count == 0 &&
                    rule.ConditionalItems.Count == alternatives.Count &&
                    rule.ConditionalItems.All(c => c.Count == 1 && alternatives.Contains(c[0]))))
                    _upgradeHelpers[rule.Id] = (group, i + 1);
            }
        }
        foreach (var price in source.Prices)
            _facts.Add(FactBuilder.Number(price.Id, (price.Name ?? price.Id) + " Rupee Cost")
                .Default(price.Cost).Description("Price in rupees.")
                .Category("Prices").Minimum(0).Maximum(999));
        foreach (var door in source.GibdoDoors.Where(x => Rules.ContainsKey(x.Id)))
        {
            _facts.Add(FactBuilder.Choice("gibdo:" + door.Id, MmrSource.Words(door.Id), source.GibdoItems
                .Select(x => OptionBuilder.Value(x.Id, MmrSource.Words(x.Id))).ToArray()).Default(door.Item).Category("Gibdo Requirements"));
            _facts.Add(FactBuilder.Number("gibdo-amount:" + door.Id, MmrSource.Words(door.Id) + " Amount")
                .Default(door.Amount).Category("Gibdo Requirements").Minimum(1).Maximum(999));
        }
    }

    public string ItemId(string id) => _itemIds.TryGetValue(id, out var canonical) ? canonical
        : throw new FormatException($"'{id}' is not an MMR inventory item.");

    public IEnumerable<ItemDefinition> ItemDefinitions() => _itemIds.Values.Distinct().Select(id =>
        WorldBuilder.Item(id, Items.GetValueOrDefault(id)?.Name ?? MmrSource.Words(id))
            .ValidStartingItem(Items.GetValueOrDefault(id)?.CanStart == true)
            .Tags(Items.GetValueOrDefault(id)?.ItemCategory ?? "Egg Sources"))
        .Concat(Upgrades.Select(group => WorldBuilder.Item(ProgressiveId(group), Items[group[0]].ProgressiveName!)
            .ValidStartingItem(group.Any(id => Items[id].CanStart))
            .EnabledWhen(Option("ProgressiveUpgrades"))));

    public IEnumerable<WorldTransformRule> ItemAliases() => Upgrades.SelectMany(group => group.Select(id => new ItemAliasRule
    {
        Id = "progressive:" + id, FromItemId = ItemId(id), ToItemId = ProgressiveId(group),
        When = Option("ProgressiveUpgrades"),
    }));

    private static string ProgressiveId(string[] group) => "progressive:" + group[0];
    private static LogicExpression ProgressiveItem(string[] group, int minimum) =>
        InState(Item(ProgressiveId(group), minimum), unrandomizedOnly: true, Time);
    private LogicExpression Preserve(LogicExpression expression) => InState(expression, Time);
    private LogicExpression Pool(string id) => MmrSettingExpressions.Pool([id]);

    public LogicExpression Reference(string id)
    {
        var symbol = "ref:" + id;
        if (!Symbols.ContainsKey(symbol)) Symbols[symbol] = ItemOrEvent(id);
        return Symbol(symbol);
    }

    private LogicExpression ItemOrEvent(string id, int minimum = 1)
    {
        var sourceBoss = Array.FindIndex(Bosses, boss => id == "Remains" + boss || id == "OtherKill" + boss);
        if (sourceBoss >= 0)
        {
            var requirements = Bosses.Select(boss => id.StartsWith("Remains", StringComparison.Ordinal)
                ? ActualItem("Remains" + boss, minimum) : Preserve(Event("OtherKill" + boss))).ToArray();
            // If every possible destination's requirement is met, learning the
            // particular boss assignment cannot change the answer.
            return Any(All(requirements), Any(Bosses.Select((boss, index) => All(
                EntranceDestination(BossEntrances[sourceBoss], BossEntrances[index]),
                requirements[index]))));
        }
        if (!Items.TryGetValue(id, out var item) || item.Name is null)
        {
            if (!Rules.ContainsKey(id)) throw new FormatException($"MMR logic references an undefined entry '{id}'.");
            return Preserve(Event(id));
        }
        return ItemRequirement(item, minimum);
    }

    public LogicExpression ActualItem(string id, int minimum = 1) => ItemRequirement(Items[id], minimum);

    private LogicExpression ItemRequirement(MmrItem item, int minimum = 1)
    {
        var ordinary = Item(ItemId(item.Id), minimum);
        LogicExpression result = If(Temporary(item), Preserve(ordinary), InState(ordinary, unrandomizedOnly: true, Time));
        if (item.ItemCategory == "DungeonKeys")
            result = Any(Settings.Flag(item.Id.Contains("BossKey", StringComparison.Ordinal) ? "BossKeyMode" : "SmallKeyMode", "DoorsOpen"), result);
        if (item.ItemCategory == "StrayFairies" && item.Id != "CollectibleStrayFairyClockTown")
            result = Any(Settings.Flag("StrayFairyMode", "ChestsOnly"), result);
        return result;
    }

    private LogicExpression Temporary(MmrItem item)
    {
        if (item.TemporaryArguments.Length == 0) return item.Temporary ? True : False;
        var arguments = item.TemporaryArguments;
        var id = arguments[0].GetString()!;
        LogicExpression condition;
        if (arguments[1].ValueKind == JsonValueKind.Number)
        {
            var flag = _source.Settings.Single(x => x.Id == id).Values.Single(x => x.Value == arguments[1].GetInt64()).Id;
            condition = Settings.Flag(id, flag);
        }
        else condition = Settings.Parse($"settings.{id} == {arguments[1].ToString().ToLowerInvariant()}");
        return arguments[2].GetBoolean() ? condition : Not(condition);
    }

    // Equal-name item copies are counts in the tracker, not separate inventory
    // entries. Events and entrances keep their individual source identities.
    private LogicExpression Terms(IEnumerable<string> ids, string owner, bool conditional,
        Func<string, LogicExpression>? replacement = null)
    {
        var terms = ids.Distinct().ToArray();
        var result = new List<LogicExpression>();
        foreach (var group in terms.GroupBy(id => _itemIds.GetValueOrDefault(id, id)))
        {
            if (group.Count() > 1 && Items.GetValueOrDefault(group.First()) is { Name: not null } item)
            {
                result.Add(ItemOrEvent(item.Id, group.Count()));
            }
            else
                result.Add(AdjustedReference(group.First(), owner, conditional, replacement));
        }
        return All(result);
    }

    private LogicExpression AdjustedReference(string id, string owner, bool conditional, Func<string, LogicExpression>? replacement = null)
    {
        var result = replacement?.Invoke(id) ?? Reference(id);
        var upgrade = Upgrades.FirstOrDefault(group => Array.IndexOf(group, id) > 0);
        if (upgrade is not null && !_upgradeHelpers.ContainsKey(owner) &&
            !(conditional && owner == "OtherExplosive" && upgrade == Upgrades[1]) &&
            !(conditional && owner == "OtherArrow" && upgrade == Upgrades[0]))
        {
            var rank = Array.IndexOf(upgrade, id) + 1;
            // MMR rewrites direct dependencies on the final upgrade and
            // conditional dependencies on every upgrade above the base level.
            if (conditional || rank == upgrade.Length)
                result = If(Option("ProgressiveUpgrades"), ProgressiveItem(upgrade, rank), result);
        }
        if (!conditional && owner.StartsWith("Gossip", StringComparison.Ordinal) && id == "MaskTruth")
            result = Any(Settings.Boolean("FreeHints"), result);
        if (!conditional && owner.StartsWith("HintGaro", StringComparison.Ordinal) && id == "MaskGaro")
            result = Any(Settings.Boolean("FreeGaroHints"), result);
        if (!conditional && owner is "ShopItemBusinessScrubMagicBeanInSwamp" or "ShopItemBusinessScrubMagicBeanInTown" && id == "OtherMagicBean")
            result = Any(Pool("ShopItemBusinessScrubMagicBean"), result);
        if (!conditional && _casual && owner == "BottleCatchPrincess" && id == "Any Bottle" && Rules.ContainsKey("2 Bottles"))
            result = If(MmrSettingExpressions.Pool(_source.Items.Where(x => x.ItemCategory == "ScoopedItems").Select(x => x.Id)), Reference("2 Bottles"), result);
        if (!conditional && owner == "OtherCredits" && id is "AreaMoonAccess" or "OtherKillMajora")
            result = Any(Settings.Flag("VictoryMode", "DirectToCredits"), result);
        if (!conditional && owner == "AreaMoonAccess" && id.StartsWith("Remains", StringComparison.Ordinal))
            result = Any(Option("RequiredBossRemains", new NumberOptionValue(4), ValueComparison.LessThan), result);
        if (conditional && id == _bombchuHelper && owner is "HeartPieceLinkTrial" or "Complete Link Trial")
            result = Any(Not(Pool("ChestLinkTrialBombchu10")), result);
        if (IsPlacementRestriction(owner, id, conditional)) return True;
        var prices = _source.Prices.Where(x => x.Items.Contains(id)).ToArray();
        foreach (var price in prices)
        {
            var priceRule = Wallet(price.Id, itemPrice: true, conditional);
            if (id == "ItemPowderKeg") priceRule = Any(Settings.Boolean("KegDrops"), priceRule);
            result = All(result, priceRule);
        }
        return result;
    }

    private static bool IsPlacementRestriction(string owner, string id, bool conditional) =>
        (id is "TradeItemKafeiLetter" or "TradeItemPendant" &&
         ((!conditional && owner is "UpgradeBigBombBagInBombShop" or "MaskBlast" or "NotebookSaveOldLady") ||
          (conditional && owner == "UpgradeMirrorShield"))) ||
        (!conditional && owner is "BottleCatchPrincess" or "BottleCatchBigPoe" && id is "BottleCatchEgg" or "BottleCatchBug" or "BottleCatchFish") ||
        (!conditional && owner == "BottleCatchEgg" && id == "BottleCatchFish");

    public LogicExpression Requirement(string id)
    {
        var rule = Rules.TryGetValue(id, out var found) ? found : throw new FormatException($"Missing MMR logic entry '{id}'.");
        if (id == "OtherInaccessible") return False;
        var result = RawRequirement(rule);
        if (_upgradeHelpers.TryGetValue(id, out var upgrade))
            result = If(Option("ProgressiveUpgrades"), All(ProgressiveItem(upgrade.Items, upgrade.Count), RuleTime(rule)), result);
        if (id == _bombchuHelper)
            result = All(Any(result, All(Settings.Boolean("BombchuDrops"), Any(new[]
            {
                "ChestIkanaSecretShrineGrotto", "ChestTerminaGrottoBombchu", "ChestGreatBayCapeGrotto",
                "ChestGraveyardGrotto", "ChestToIkanaGrotto", "ChestToGoronRaceGrotto",
            }.Select(Reference)))), RuleTime(rule));
        if (id == "AreaMoonAccess")
            result = All(result, Any(Option("RequiredBossRemains", new NumberOptionValue(4)),
                Count(_source.Items.Where(x => x.ItemCategory == "BossRemains").Select(x => x.Id), Settings.Number("RequiredBossRemains"))));
        if (id == "ZoraEggAll" && Eggs.Length > 0)
            result = If(Option("RequiredZoraEggs", new NumberOptionValue(7), ValueComparison.LessThan),
                Preserve(Count(Eggs, Settings.Number("RequiredZoraEggs"))), result);
        if (id == "OtherCredits") result = All(result, Victory());
        result = All(result, Ammo(id));
        var gibdo = _source.GibdoDoors.FirstOrDefault(x => x.Id == id);
        if (gibdo is not null) result = Gibdo(gibdo, result);
        return All(result, RuleTime(rule), rule.IsTrick ? Trick(rule.Id) : True, Settings.Parse(rule.SettingExpression));
    }

    private LogicExpression RawRequirement(MmrRule rule, Func<string, LogicExpression>? replacement = null, bool includeTime = true)
    {
        var required = Terms(rule.RequiredItems, rule.Id, false, replacement);
        var conditional = rule.ConditionalItems.Count == 0 ? True : Any(rule.ConditionalItems.Select(c => Terms(c, rule.Id, true, replacement)));
        if (rule.Id == "BottleCatchEgg")
            conditional = Any(conditional, All(Option("RequiredZoraEggs", new NumberOptionValue(7), ValueComparison.LessThan),
                Pool("BottleCatchEgg"), Pool("BottleCatchFish"), Reference("BottleCatchEgg"),
                Preserve(Count(Eggs, Number(Eggs.Length)))));
        var time = includeTime ? RuleTime(rule) : True;
        var result = All(required, conditional, time);
        var prices = _source.Prices.Where(x => x.Locations.Contains(rule.Id)).ToArray();
        if (prices.Length == 0) return result;
        var changed = Any(prices.Select(x => Fact(x.Id, new NumberOptionValue(x.Cost), ValueComparison.NotEquals)));
        var withoutWallet = All(Terms(rule.RequiredItems.Where(x => !IsWallet(x)), rule.Id, false, replacement), conditional, time);
        // MMR uses the cheapest changed price affecting a location.
        return If(changed, All(withoutWallet, Any(prices.Select(x => All(
            Fact(x.Id, new NumberOptionValue(x.Cost), ValueComparison.NotEquals), Wallet(x.Id))))), result);
    }

    private bool IsWallet(string id) => id == "UpgradeRoyalWallet" ||
        (_upgradeHelpers.TryGetValue(id, out var helper) && helper.Items == Upgrades[3]);

    public IEnumerable<string> FactIds(LogicExpression expression)
    {
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        var doors = new HashSet<string>(StringComparer.Ordinal);
        return Visit(expression).Distinct(StringComparer.Ordinal);

        // Gibdo requests belong to helper events in MMR's source. Also expose them
        // on checks explicitly requiring those doors, without following the whole
        // reachability graph and attaching unrelated area costs to downstream checks.
        IEnumerable<string> Visit(object value) => value switch
        {
            FactExpression fact => [fact.FactId],
            FactIntegerExpression fact => [fact.FactId],
            AllExpression all => all.Terms.SelectMany(term => Visit(term)),
            AnyExpression any => any.Terms.SelectMany(term => Visit(term)),
            NotExpression not => Visit(not.Term),
            StateReferenceExpression reference => Visit(reference.Reference),
            SymbolExpression symbol when symbols.Add(symbol.SymbolId) => Visit(Symbols[symbol.SymbolId]),
            EventExpression reference when _source.GibdoDoors.Any(door => door.Id == reference.EventId)
                && doors.Add(reference.EventId) => Visit(Requirement(reference.EventId)),
            ConfiguredItemCountExpression item => Visit(item.Minimum),
            ConfiguredCheckedLocationCountExpression locations => Visit(locations.Minimum),
            ConfiguredItemGroupCountExpression group => Visit(group.Minimum)
                .Concat(group.Groups.SelectMany(term => Visit(term.EnabledWhen))),
            ItemGroupSumExpression group => group.Groups.SelectMany(term => Visit(term.EnabledWhen)),
            AddIntegerExpression add => add.Terms.SelectMany(term => Visit(term)),
            MinIntegerExpression min => min.Terms.SelectMany(term => Visit(term)),
            MaxIntegerExpression max => max.Terms.SelectMany(term => Visit(term)),
            ConditionalIntegerExpression conditional => Visit(conditional.When)
                .Concat(Visit(conditional.Then)).Concat(Visit(conditional.Otherwise)),
            _ => [],
        };
    }

    private LogicExpression Wallet(string fact, bool itemPrice = false, bool conditional = false)
    {
        LogicExpression Above(int threshold) => Fact(fact, new NumberOptionValue(threshold), ValueComparison.GreaterThan);
        LogicExpression Capacity(int rank) => If(Option("ProgressiveUpgrades"), ProgressiveItem(Upgrades[3], rank),
            Any(Upgrades[3].Skip(rank - 1).Select(Reference)));
        var itemWallet = conditional ? If(Option("ProgressiveUpgrades"), ProgressiveItem(Upgrades[3], 2), Reference("UpgradeGiantWallet"))
            : Reference("UpgradeGiantWallet");
        return All(Any(Not(Above(99)), Capacity(1)), Any(Not(Above(200)), itemPrice ? itemWallet : Capacity(2)),
            itemPrice ? True : Any(Not(Above(500)), Capacity(3)));
    }

    private static LogicExpression TimeRequirement(MmrTime value)
    {
        if (value is MmrTime.None or MmrTime.All) return True;
        return StateIn(Time, Times.Where((_, i) => ((int)value & (1 << i)) != 0));
    }

    private static LogicExpression RuleTime(MmrRule rule) =>
        TimeRequirement(rule.TimeSetup != MmrTime.None ? rule.TimeSetup : rule.TimeAvailable);

    private LogicExpression Count(IEnumerable<string> ids, IntegerExpression minimum) => InState(new ConfiguredItemGroupCountExpression
    {
        Minimum = minimum,
        Groups = [new() { ItemIds = ids.Select(ItemId).Distinct().ToArray(), Mode = ItemGroupCountMode.TotalCopies }],
    }, unrandomizedOnly: true, Time);

    private LogicExpression Victory()
    {
        var result = new List<LogicExpression>();
        void AllItems(string flag, IEnumerable<MmrItem> items, LogicExpression? removed = null)
        {
            var values = items.ToArray();
            result.Add(Any(Not(Settings.Flag("VictoryMode", flag)), removed ?? False, Count(values.Select(x => x.Id), Number(values.Length))));
        }
        AllItems("Fairies", _source.Items.Where(x => x.ItemCategory == "StrayFairies" && x.Id != "CollectibleStrayFairyClockTown"),
            Settings.Flag("StrayFairyMode", "ChestsOnly"));
        AllItems("SkullTokens", _source.Items.Where(x => x.ItemCategory == "SkulltulaTokens"));
        AllItems("NonTransformationMasks", _source.Items.Where(x => x.ItemCategory == "Masks" && x.Id is not ("MaskDeku" or "MaskGoron" or "MaskZora" or "MaskFierceDeity")));
        AllItems("TransformationMasks", _source.Items.Where(x => x.Id is "MaskDeku" or "MaskGoron" or "MaskZora" or "MaskFierceDeity"));
        AllItems("Notebook", _source.Items.Where(x => x.ItemCategory == "NotebookEntries"));
        AllItems("Hearts", _source.Items.Where(x => x.ItemCategory is "PiecesOfHeart" or "HeartContainers"));
        IntegerExpression remains = Number(0);
        var flags = new[] { "OneBossRemains", "TwoBossRemains", "ThreeBossRemains", "FourBossRemains" };
        for (var i = 0; i < flags.Length; i++) remains = IfNumber(Settings.Flag("VictoryMode", flags[i]), Number(i + 1), remains);
        result.Add(Count(_source.Items.Where(x => x.ItemCategory == "BossRemains").Select(x => x.Id), remains));
        return All(result);
    }

    private LogicExpression Ammo(string id)
    {
        var condition = id switch
        {
            "UpgradeBigQuiver" or "UpgradeBiggestQuiver" or "HeartPieceSwampArchery" =>
                If(Option("ProgressiveUpgrades"), ProgressiveItem(Upgrades[0], 2), Any(Reference("UpgradeBigQuiver"), Reference("UpgradeBiggestQuiver"))),
            "HeartPieceTownArchery" => If(Option("ProgressiveUpgrades"), ProgressiveItem(Upgrades[0], 3), Reference("UpgradeBiggestQuiver")),
            "HeartPieceHoneyAndDarling" => BombchuTen(),
            "MaskRomani" => Any(Reference("OtherArrow"), Reference("MaskCircusLeader")),
            _ => True,
        };
        return condition is ConstantExpression { Value: true } ? True : Any(Not(Settings.Boolean("ByoAmmo")), condition);
    }

    private LogicExpression BombchuTen() => Any(
        Any(new[] { "ChestInvertedStoneTowerBombchu10", "ChestLinkTrialBombchu10", "ShopItemBombsBombchu10" }.Select(Reference)),
        All(Settings.Boolean("BombchuDrops"), Any(_source.Items.Where(x => x.ItemCategory == "Bombchu").Select(x => Reference(x.Id)))));

    private LogicExpression Gibdo(MmrGibdoDoor door, LogicExpression original)
    {
        var fact = "gibdo:" + door.Id;
        var amount = "gibdo-amount:" + door.Id;
        LogicExpression Range(MmrGibdoClause clause) => All(
            clause.MinAmount == 0 ? True : Fact(amount, new NumberOptionValue(clause.MinAmount), ValueComparison.GreaterThanOrEqual),
            clause.MaxAmount == 0 ? True : Fact(amount, new NumberOptionValue(clause.MaxAmount), ValueComparison.LessThanOrEqual));
        var choices = _source.GibdoItems.Select(item =>
        {
            var requirements = item.Required.Select(c => Any(Not(Range(c)), Terms(c.Items, door.Id, false)));
            var conditionals = Any(Not(Any(item.Conditional.Select(Range))),
                Any(item.Conditional.Select(c => All(Range(c), Terms(c.Items, door.Id, true)))));
            return All(Fact(fact, new ChoiceOptionValue(item.Id)), All(requirements), conditionals,
                item.Reference is null ? True : RawRequirement(Rules[item.Reference], includeTime: false));
        });
        var originalRequest = All(Fact(fact, new ChoiceOptionValue(door.Item)), Fact(amount, new NumberOptionValue(door.Amount)));
        return If(originalRequest, original, Any(choices));
    }

    public (LogicExpression Warp, LogicExpression Door, List<EventDefinition> Events) BossApproaches(string id, string remains)
    {
        var events = new List<EventDefinition>();
        LogicExpression Access(bool hasRemains)
        {
            var prefix = $"{id}:{(hasRemains ? "warp" : "door")}:";
            var affected = new HashSet<string> { remains };
            bool changed;
            do
            {
                changed = false;
                foreach (var rule in Rules.Values.Where(x => !affected.Contains(x.Id) &&
                             Items.GetValueOrDefault(x.Id)?.Name is null &&
                             (x.Id == id || Items.GetValueOrDefault(x.Id)?.Entrance is null)))
                    if (rule.RequiredItems.Concat(rule.ConditionalItems.SelectMany(x => x)).Any(affected.Contains))
                        changed |= affected.Add(rule.Id);
            } while (changed);
            var emitted = new HashSet<string>();
            LogicExpression Visit(string reference)
            {
                if (reference == remains) return hasRemains ? True : False;
                var item = Items.GetValueOrDefault(reference);
                if (!affected.Contains(reference) || item?.Name is not null || (reference != id && item?.Entrance is not null))
                    return Reference(reference);
                if (emitted.Add(reference))
                {
                    var rule = Rules[reference];
                    events.Add(WorldBuilder.Event(prefix + reference, All(RawRequirement(rule, Visit),
                        rule.IsTrick ? Trick(rule.Id) : True, Settings.Parse(rule.SettingExpression))));
                }
                return Preserve(Event(prefix + reference));
            }
            return Visit(id);
        }
        return (Access(true), Access(false), events);
    }
}
