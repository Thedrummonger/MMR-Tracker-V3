using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MMR_Tracker_Game_MMR.Exporting;

public sealed class MmrSource
{
    public List<MmrItem> Items { get; set; } = [];
    public List<MmrSetting> Settings { get; set; } = [];
    public JsonElement Defaults { get; set; }
    public List<MmrPrice> Prices { get; set; } = [];
    public List<MmrGibdoDoor> GibdoDoors { get; set; } = [];
    public List<MmrGibdoItem> GibdoItems { get; set; } = [];

    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    public static readonly MmrSource Catalogue = JsonSerializer.Deserialize<MmrSource>(Resource("catalogue.json"), Json)!;

    public static string Resource(string name)
    {
        using var stream = typeof(MmrSource).Assembly.GetManifestResourceStream($"MMR_Tracker_Game_MMR.Data.{name}")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Words(string id) => Regex.Replace(id, "(?<=[a-z0-9])(?=[A-Z])", " ");

    public bool HasFlag(JsonElement settings, string name, string flag) =>
        settings.TryGetProperty(name, out var value) &&
        MmrSettingExpressions.ToFlags(Settings.Single(x => x.Id == name), value.ToString()).Values.Contains(flag);

    public bool IsRemoved(MmrItem item, JsonElement settings) =>
        (item.ItemCategory == "DungeonKeys" && HasFlag(settings, item.Id.Contains("BossKey") ? "BossKeyMode" : "SmallKeyMode", "DoorsOpen")) ||
        (item.ItemCategory == "StrayFairies" && item.Id != "CollectibleStrayFairyClockTown" && HasFlag(settings, "StrayFairyMode", "ChestsOnly"));

    public IEnumerable<MmrItem> DecodePool(string value, bool starting = false)
    {
        var blocks = value.Split('-').Reverse().Select(x => x.Length == 0 ? 0u : Convert.ToUInt32(x, 16)).ToArray();
        return Items.Where(item =>
        {
            var index = starting ? item.StartingIndex : item.PoolIndex;
            return index >= 0 && index / 32 < blocks.Length && (blocks[index / 32] & (1u << (index % 32))) != 0;
        });
    }
}

public sealed class MmrItem
{
    public string Id { get; set; } = "";
    public int Index { get; set; }
    public string? Name { get; set; }
    public string? ProgressiveName { get; set; }
    public string? Location { get; set; }
    public string? LocationSuffix { get; set; }
    public string? LocationReference { get; set; }
    public string? Region { get; set; }
    public string? RegionId { get; set; }
    public string? RegionReference { get; set; }
    public string? ItemCategory { get; set; }
    public string? LocationCategory { get; set; }
    public string? ClassicCategory { get; set; }
    public string? MainLocation { get; set; }
    public string[] SubLocations { get; set; } = [];
    public string? Entrance { get; set; }
    public string? Exit { get; set; }
    public string? EntranceType { get; set; }
    public bool Temporary { get; set; }
    public JsonElement[] TemporaryArguments { get; set; } = [];
    public bool CanStart { get; set; }
    public bool BottleContent { get; set; }
    public string[] HintIds { get; set; } = [];
    public int PoolIndex { get; set; } = -1;
    public int StartingIndex { get; set; } = -1;
}

public sealed class MmrSetting
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public JsonElement Default { get; set; }
    public string? Description { get; set; }
    public bool Flags { get; set; }
    public List<MmrEnumValue> Values { get; set; } = [];
}

public sealed record MmrEnumValue(string Id, long Value);
public sealed record MmrPrice(string Id, string? Name, int Cost, string Category, string[] Locations, string[] Items);
public sealed record MmrGibdoDoor(string Id, string Item, int Amount);
public sealed record MmrGibdoClause(int MinAmount, int MaxAmount, string[] Items);
public sealed record MmrGibdoItem(string Id, string? Reference, MmrGibdoClause[] Required, MmrGibdoClause[] Conditional);

public sealed class MmrLogicFile
{
    public int Version { get; set; }
    public List<MmrRule> Logic { get; set; } = [];

    public static MmrLogicFile Read(string text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (root.TryGetProperty("GameplaySettings", out var settings)) root = settings;
        if (root.TryGetProperty("Logic", out var embedded) && embedded.ValueKind == JsonValueKind.String)
            return Read(embedded.GetString()!);
        return root.Deserialize<MmrLogicFile>(MmrSource.Json)
            ?? throw new FormatException("The file does not contain MMR logic.");
    }
}

public sealed class MmrRule
{
    public string Id { get; set; } = "";
    public List<string> RequiredItems { get; set; } = [];
    public List<List<string>> ConditionalItems { get; set; } = [];
    public MmrTime TimeNeeded { get; set; }
    public MmrTime TimeAvailable { get; set; }
    public MmrTime TimeSetup { get; set; }
    public bool IsTrick { get; set; }
    public string? SettingExpression { get; set; }
    public string? TrickTooltip { get; set; }
    public string? TrickCategory { get; set; }
    public string? TrickUrl { get; set; }
}

[Flags, JsonConverter(typeof(JsonStringEnumConverter<MmrTime>))]
public enum MmrTime
{
    None = 0, Day1 = 1, Night1 = 2, Day2 = 4, Night2 = 8, Day3 = 16, Night3 = 32, All = 63,
}
