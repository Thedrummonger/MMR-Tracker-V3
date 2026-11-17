using System.Text.RegularExpressions;
using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.Building;

namespace MMR_Tracker_Game_OOTMM.Exporting;

/// <summary>
/// OoTMM price definitions and seed-setting import. Requirements read the stored price.
/// </summary>
internal sealed class OOTMMPriceCatalog
{
    private readonly IReadOnlyDictionary<string, IReadOnlyList<int>> ranges;

    public OOTMMPriceCatalog(string sourceRoot)
    {
        var raw = ReadRawPrices(Path.Combine(sourceRoot, "packages", "logic", "src", "price.ts"));
        ranges = BuildRanges(raw);
    }

    public IReadOnlyList<ResolvedFactDefinition> FactDefinitions => ranges
        .OrderBy(x => x.Key, StringComparer.Ordinal)
        .SelectMany((range, rangeIndex) => range.Value.Select((price, index) =>
        {
            var label = PriceLabel(range.Key, index);
            return FactBuilder.Number($"price:{range.Key}:{index}", $"{label.Name} Rupee Cost")
                .Default(price)
                .Description($"Price in rupees for {label.Name}.")
                .Category($"seed.prices.{range.Key.ToLowerInvariant()}.{label.Category}")
                .Order(rangeIndex * 1000 + index).Minimum(0).Maximum(9999);
        }))
        .ToArray();

    public LogicExpression Requirement(string range, int id, int maximum)
    {
        if (!ranges.TryGetValue(range, out var prices) || id < 0 || id >= prices.Count)
        {
            throw new InvalidDataException($"Unknown OOTMM price index '{range}:{id}'.");
        }

        return new FactExpression
        {
            FactId = $"price:{range}:{id}",
            Comparison = ValueComparison.LessThanOrEqual,
            Value = new NumberOptionValue(maximum),
        };
    }

    internal static readonly IReadOnlyDictionary<string, string> PriceSettings = new Dictionary<string, string>
    {
        ["OOT_SHOPS"] = "priceOotShops", ["OOT_SCRUBS"] = "priceOotScrubs",
        ["OOT_MERCHANTS"] = "priceOotMerchants", ["MM_SHOPS"] = "priceMmShops",
        ["MM_SHOPS_EX"] = "priceMmShops", ["MM_TINGLE"] = "priceMmTingle",
    };

    internal static Dictionary<string, OptionValue> SeedPrices(LogicPackDefinition pack,
        IReadOnlyDictionary<string, OptionValue> settings)
    {
        var values = pack.ResolvedFactDefinitions.Where(x => x.Id.StartsWith("price:", StringComparison.Ordinal))
            .ToDictionary(x => x.Id, x => x.DefaultValue, StringComparer.Ordinal);
        var mq = settings.GetValueOrDefault("mqDungeons") as SetOptionValue;
        foreach (var (index, dungeon, cost) in new[] { (27, "DT", 50), (30, "DC", 50), (31, "DC", 40), (32, "JJ", 0), (37, "Ganon", 20) })
            if (mq is { Mode: SetSelectionMode.All } || mq?.Values.Contains(dungeon) == true || mq?.Set.Contains(dungeon) == true)
                values[$"price:OOT_SCRUBS:{index}"] = new NumberOptionValue(cost);
        foreach (var (range, setting) in PriceSettings)
            if (settings.GetValueOrDefault(setting) is ChoiceOptionValue { Value: "affordable" })
                foreach (var id in values.Keys.Where(x => x.StartsWith($"price:{range}:", StringComparison.Ordinal)).ToArray())
                    values[id] = new NumberOptionValue(10);
        return values;
    }

    private static IReadOnlyDictionary<string, int[]> ReadRawPrices(string path)
    {
        var text = File.ReadAllText(path);
        var match = Regex.Match(
            text,
            @"export\s+const\s+PRICES_RAW\s*=\s*\{(?<body>.*?)\};",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            throw new InvalidDataException("Could not read PRICES_RAW from the OOTMM source.");
        }

        return Regex.Matches(
                match.Groups["body"].Value,
                @"(?m)^\s*(?<id>[A-Z0-9_]+)\s*:\s*\[(?<values>[^\]]*)\]")
            .Cast<Match>()
            .ToDictionary(
                x => x.Groups["id"].Value,
                x => Regex.Matches(x.Groups["values"].Value, @"-?\d+")
                    .Select(number => int.Parse(number.Value))
                    .ToArray(),
                StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<int>> BuildRanges(
        IReadOnlyDictionary<string, int[]> raw)
    {
        var ootShops = new[]
            {
                "OOT_SHOP_KOKIRI", "OOT_SHOP_BOMBCHU", "OOT_SHOP_ZORA", "OOT_SHOP_GORON",
                "OOT_SHOP_BAZAAR", "OOT_SHOP_POTION", "OOT_SHOP_BAZAAR", "OOT_SHOP_POTION",
            }
            .SelectMany(x => raw[x])
            .ToArray();

        var ootScrubs = new[] { "OOT_SCRUBS_OVERWORLD", "OOT_SCRUBS_DT", "OOT_SCRUBS_DC", "OOT_SCRUBS_JJ", "OOT_SCRUBS_GC" }
            .SelectMany(x => raw[x]).ToArray();

        return new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal)
        {
            ["OOT_SHOPS"] = ootShops,
            ["OOT_SCRUBS"] = ootScrubs,
            ["OOT_MERCHANTS"] = raw["OOT_MERCHANTS"],
            ["MM_SHOPS"] = new[]
                {
                    "MM_SHOP_BOMB", "MM_SHOP_CURIOSITY", "MM_SHOP_TRADING",
                    "MM_SHOP_POTION", "MM_SHOP_GORON", "MM_SHOP_ZORA",
                }
                .SelectMany(x => raw[x]).ToArray(),
            ["MM_SHOPS_EX"] = raw["MM_SHOP_EX_CURIOSITY"],
            ["MM_TINGLE"] = raw["MM_TINGLE"],
        };
    }

    private static (string Category, string Name) PriceLabel(string range, int index)
    {
        return range switch
        {
            "OOT_SHOPS" => Grouped(index, 8,
                "Kokiri Shop", "Bombchu Shop", "Zora Shop", "Goron Shop",
                "Market Bazaar", "Market Potion Shop", "Kakariko Bazaar", "Kakariko Potion Shop"),
            "OOT_SCRUBS" when index < 27 => ("overworld", $"Overworld Scrub {index + 1}"),
            "OOT_SCRUBS" when index < 28 => ("deku_tree", "Deku Tree Scrub"),
            "OOT_SCRUBS" when index < 32 => ("dodongos_cavern", $"Dodongo's Cavern Scrub {index - 27}"),
            "OOT_SCRUBS" when index < 33 => ("jabu_jabu", "Jabu-Jabu Scrub"),
            "OOT_SCRUBS" => ("ganons_castle", $"Ganon's Castle Scrub {index - 32}"),
            "MM_SHOPS" when index < 4 => ("bomb_shop", $"Bomb Shop Slot {index + 1}"),
            "MM_SHOPS" when index < 5 => ("curiosity_shop", "Curiosity Shop Slot"),
            "MM_SHOPS" when index < 13 => ("trading_post", $"Trading Post Slot {index - 4}"),
            "MM_SHOPS" when index < 16 => ("potion_shop", $"Potion Shop Slot {index - 12}"),
            "MM_SHOPS" when index < 19 => ("goron_shop", $"Goron Shop Slot {index - 15}"),
            "MM_SHOPS" => ("zora_shop", $"Zora Shop Slot {index - 18}"),
            "MM_SHOPS_EX" => ("curiosity_shop", "Curiosity Shop Special Slot"),
            "OOT_MERCHANTS" => ("merchants", $"Merchant {index + 1}"),
            "MM_TINGLE" => ("tingle", new[]
            {
                "North Clock Town Tingle - Clock Town Map",
                "North Clock Town Tingle - Woodfall Map",
                "Road to Southern Swamp Tingle - Woodfall Map",
                "Road to Southern Swamp Tingle - Snowhead Map",
                "Twin Islands Tingle - Snowhead Map",
                "Twin Islands Tingle - Ranch Map",
                "Milk Road Tingle - Ranch Map",
                "Milk Road Tingle - Great Bay Map",
                "Great Bay Coast Tingle - Great Bay Map",
                "Great Bay Coast Tingle - Ikana Map",
                "Ikana Canyon Tingle - Ikana Map",
                "Ikana Canyon Tingle - Clock Town Map",
            }[index]),
            _ => ("other", $"Slot {index + 1}"),
        };

        static (string Category, string Name) Grouped(int index, int size, params string[] groups)
        {
            var group = groups[index / size];
            return (Regex.Replace(group.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_'), $"{group} Slot {(index % size) + 1}");
        }
    }
}
