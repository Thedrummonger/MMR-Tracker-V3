using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using MMR.Common.Extensions;
using MMR.Randomizer.Attributes;
using MMR.Randomizer.Attributes.Entrance;
using MMR.Randomizer.Attributes.Gibdo;
using MMR.Randomizer.Extensions;
using MMR.Randomizer.GameObjects;
using MMR.Randomizer.Models.Settings;
using MMR.Randomizer.Utils;

public static class MmrSourceReader
{
    public static void Export(string outputPath, string presetsPath)
    {
        var defaults = new GameplaySettings();
        ItemExtensions.PrepareSettings(defaults);
        var items = Enum.GetValues<Item>().Where(x => (int)x >= 0).ToArray();
        var allLocations = ItemUtils.AllLocations().ToArray();
        var startingItems = ItemUtils.CustomStartingItems().ToArray();
        var catalogue = new
        {
            Items = items.Select(item =>
            {
                var field = typeof(Item).GetField(item.ToString())!;
                var region = item.GetAttribute<RegionAttribute>();
                var temporary = field.GetCustomAttributesData().FirstOrDefault(x => x.AttributeType == typeof(TemporaryAttribute));
                return new
                {
                    Id = item.ToString(), Index = (int)item,
                    Name = item.Name(), ProgressiveName = item.ProgressiveUpgradeName(true), Location = item.Location(),
                    LocationSuffix = item.GetAttribute<LocationNameAttribute>()?.Name,
                    LocationReference = region?.PassToLocation == true ? region.Reference?.ToString() : null,
                    Region = item.Region(null)?.Name(), RegionId = item.Region(null)?.ToString(),
                    RegionReference = region?.Reference?.ToString(),
                    ItemCategory = item.ItemCategory()?.ToString(), LocationCategory = item.LocationCategory()?.ToString(),
                    ClassicCategory = item.ClassicCategory()?.ToString(),
                    MainLocation = item.MainLocation()?.ToString(),
                    SubLocations = item.GetAttribute<MultiLocationAttribute>()?.Locations.Select(x => x.ToString()).ToArray() ?? [],
                    Entrance = item.Entrance(), Exit = item.Exit(), EntranceType = item.EntranceType()?.ToString(),
                    Temporary = item.IsTemporary(),
                    TemporaryArguments = temporary?.ConstructorArguments.Select(x => x.Value).ToArray() ?? [],
                    CanStart = item.CanBeStartedWith(), BottleContent = item.IsBottleCatchContent(),
                    HintIds = Enum.GetValues<GossipQuote>().Where(x => x.GetAttribute<GossipStoneAttribute>()?.Item == item)
                        .Select(x => x.ToString()).ToArray(),
                    PoolIndex = Array.IndexOf(allLocations, item), StartingIndex = Array.IndexOf(startingItems, item),
                };
            }),
            Settings = typeof(GameplaySettings).GetProperties()
                .Where(p => p.PropertyType == typeof(bool) || p.PropertyType.IsEnum ||
                            p.PropertyType == typeof(byte) || p.PropertyType == typeof(int))
                .Select(p => new
                {
                    Id = p.Name, Type = p.PropertyType.IsEnum ? "choice" : p.PropertyType == typeof(bool) ? "boolean" : "number",
                    Default = p.GetValue(defaults), Description = p.GetCustomAttribute<DescriptionAttribute>()?.Description,
                    Flags = p.PropertyType.IsDefined(typeof(FlagsAttribute)),
                    Values = p.PropertyType.IsEnum ? Enum.GetValues(p.PropertyType).Cast<object>()
                        .Select(x => new { Id = x.ToString(), Value = Convert.ToInt64(x) }).ToArray() : [],
                }),
            Defaults = JsonDocument.Parse(defaults.ToString()).RootElement,
            Prices = MessageCost.MessageCosts.Select((p, i) => new
            {
                Id = $"price:{i}", Name = PriceName(p, i), p.Cost, Category = p.Category.ToString(),
                Locations = p.LocationsAffected.Select(x => x.ToString()), Items = p.ItemsAffected.Select(x => x.ToString()),
            }),
            GibdoDoors = GibdoRequirement.GibdoRequirements.Where(x => x.LogicEntry.HasValue)
                .Select(x => new { Id = x.LogicEntry.ToString(), Item = x.ItemRequired.ToString(), Amount = x.ItemRequired.GetAttribute<ItemGibdoAmountAttribute>()?.DefaultAmount ?? 1 }),
            GibdoItems = Enum.GetValues<GibdoRequirement.GibdoRequirementItem>().Select(x => new
            {
                Id = x.ToString(), Reference = x.GetAttribute<ItemGibdoLogicReferenceAttribute>()?.Reference.ToString(),
                Required = x.GetAttributes<ItemGibdoLogicRequirementsAttribute>().Select(a => new
                    { a.MinAmount, a.MaxAmount, Items = a.Items.Select(i => i.ToString()) }),
                Conditional = x.GetAttributes<ItemGibdoLogicConditionalAttribute>().Select(a => new
                    { a.MinAmount, a.MaxAmount, Items = a.Items.Select(i => i.ToString()) }),
            }),
        };
        var options = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        options.Converters.Add(new JsonStringEnumConverter());
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(catalogue, options));
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        File.WriteAllText(Path.Combine(directory, "casual.logic.json"), MMR.Randomizer.Properties.Resources.REQ_CASUAL);
        File.WriteAllText(Path.Combine(directory, "glitched.logic.json"), MMR.Randomizer.Properties.Resources.REQ_GLITCH);
        File.Copy(presetsPath, Path.Combine(directory, "presets.json"), true);
        Console.WriteLine($"Exported {items.Length} entries to {Path.GetFullPath(outputPath)}");
    }

    static string PriceName(MessageCost price, int index)
    {
        if (!string.IsNullOrWhiteSpace(price.Name)) return price.Name;
        if (price.LocationsAffected.Count == 0) return $"Message Cost [{index}]";
        var location = price.LocationsAffected[0];
        return location.MainLocation() is { } main
            ? $"{main.Location()} ({location.ToString().Replace(main.ToString(), "")})"
            : location.Location();
    }
}
