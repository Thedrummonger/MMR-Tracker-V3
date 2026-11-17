using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core;

public sealed record InstalledLogicPack(string Path, LogicPackDefinition Pack);

/// <summary>
/// Locates installed logic packs by their declared identity rather than by a
/// game-specific filename or application constant.
/// </summary>
public sealed class InstalledLogicPackCatalog
{
    private InstalledLogicPackCatalog(
        IReadOnlyList<InstalledLogicPack> packs,
        IReadOnlyList<string> diagnostics)
    {
        Packs = packs;
        Diagnostics = diagnostics;
    }

    public IReadOnlyList<InstalledLogicPack> Packs { get; }
    public IReadOnlyList<string> Diagnostics { get; }

    public static InstalledLogicPackCatalog Discover(params string[] searchDirectories)
    {
        var diagnostics = new List<string>();
        var found = new List<InstalledLogicPack>();
        var directories = (searchDirectories.Length == 0
                ? DefaultSearchDirectories()
                : searchDirectories)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(Path.GetFullPath)
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var directory in directories)
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.logicpack.json", SearchOption.AllDirectories))
            {
                try
                {
                    var pack = LogicPackSerializer.Deserialize(File.ReadAllText(path));
                    found.Add(new InstalledLogicPack(Path.GetFullPath(path), pack));
                }
                catch (Exception exception)
                {
                    diagnostics.Add($"Could not load logic pack '{path}': {exception.Message}");
                }
            }
        }

        var groups = found.GroupBy(x => x.Pack.Id, StringComparer.Ordinal).ToArray();
        foreach (var group in groups.Where(x => x.Count() > 1))
        {
            diagnostics.Add(
                $"Multiple installed logic packs declare ID '{group.Key}'; using '{group.First().Path}'.");
        }

        var unique = groups
            .Select(group => group.First())
            .OrderBy(x => x.Pack.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Pack.Id, StringComparer.Ordinal)
            .ToArray();
        return new InstalledLogicPackCatalog(unique, diagnostics);
    }

    public InstalledLogicPack? Find(string packId) =>
        Packs.FirstOrDefault(x => StringComparer.Ordinal.Equals(x.Pack.Id, packId));

    private static string[] DefaultSearchDirectories()
    {
        var root = AppContext.BaseDirectory;
        return
        [
            Path.Combine(root, "Resources", "Logic Packs"),
            Path.Combine(root, "Recources", "Logic Packs"),
            Path.Combine(root, "Logic Packs"),
            Path.Combine(root, "Extensions"),
            Path.Combine(root, "Plugins"),
        ];
    }
}
