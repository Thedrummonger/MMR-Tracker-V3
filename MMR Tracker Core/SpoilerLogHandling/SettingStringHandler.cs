using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.SpoilerLogHandling;

public sealed record SettingStringLayout(IReadOnlyList<string> Locations, IReadOnlyList<string> StartingItems);

public static class SettingStringHandler
{
    public static SettingStringLayout DefaultLayout(LogicPackDefinition pack)
    {
        var worlds = new[] { pack.BaseWorld }
            .Concat(pack.VariantGroups.SelectMany(group => group.Variants).Select(variant => variant.World))
            .Concat(pack.Overlays.Select(overlay => overlay.World)).ToArray();
        var locations = worlds.SelectMany(world => world.Areas).SelectMany(area => area.Locations)
            .Where(location => location.Kind == LocationDefinitionKind.Item).Select(location => location.Id).Distinct().ToArray();
        var starting = worlds.SelectMany(world => world.Items).Select(item => item.Id).Distinct()
            .SelectMany(id => Enumerable.Repeat(id, 5)).ToArray();
        return new(locations, starting);
    }

    public static string CreateSettingString(int itemCount, IEnumerable<int> selected)
    {
        var blocks = new uint[(itemCount + 31) / 32];
        foreach (var index in selected) blocks[index / 32] |= 1u << (index % 32);
        return string.Join("-", blocks.Reverse().Select(value => value == 0 ? "" : value.ToString("x")));
    }

    public static HashSet<int> ParseSettingString(string text, int itemCount)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var sections = text.Trim().Split('-').Reverse().ToArray();
        if (sections.Length != (itemCount + 31) / 32)
            throw new FormatException($"Expected {(itemCount + 31) / 32} hexadecimal sections, separated by '-'.");
        var blocks = sections.Select(section => section.Length == 0 ? 0u : Convert.ToUInt32(section, 16)).ToArray();
        return Enumerable.Range(0, itemCount).Where(index => (blocks[index / 32] & (1u << (index % 32))) != 0).ToHashSet();
    }
}
