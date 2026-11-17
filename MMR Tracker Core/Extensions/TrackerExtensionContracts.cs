using MMR_Tracker_Core.SpoilerLogHandling;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Extensions
{
    /// <summary>
    /// Base contract for optional tracker capabilities supplied by external assemblies.
    /// </summary>
    public interface ITrackerExtension
    {
        string Id { get; }
    }

    /// <summary>
    /// An extension whose behavior is selected from the currently loaded logic pack.
    /// </summary>
    public interface ILogicPackExtension : ITrackerExtension
    {
        bool Supports(LogicPackDefinition pack);
    }

    /// <summary>
    /// Imports a source-specific spoiler document into the core's canonical seed data.
    /// </summary>
    public interface ITrackerSpoilerImporter : ILogicPackExtension
    {
        string FileTypeName { get; }
        IReadOnlyList<string> FileExtensions { get; }
        bool CanImport(LogicPackDefinition pack, string text, string? sourceName = null) => Supports(pack);
        TrackerImportDefinition Import(LogicPackDefinition pack, string text, string? sourceName = null);
    }

    /// <summary>Supplies the game's native bit ordering for Item Pool setting strings.</summary>
    public interface ITrackerSettingStringProvider : ILogicPackExtension
    {
        SettingStringLayout GetSettingStringLayout(LogicPackDefinition pack);
    }

    /// <summary>
    /// Creates a logic pack from a source format owned by an external extension.
    /// </summary>
    public interface ILogicPackExporter : ITrackerExtension
    {
        string Name { get; }
        LogicPackExportResult Export(LogicPackExportRequest request);
    }

    public sealed record LogicPackExportRequest(string? SourcePath = null, string? OutputPath = null);

    public sealed record LogicPackExportResult(
        LogicPackDefinition Pack,
        string OutputPath,
        IReadOnlyList<string> Messages);

}

namespace MMR_Tracker_Core.SpoilerLogHandling
{
    /// <summary>
    /// Canonical result produced by a source-specific spoiler-log extension. The core and
    /// clients do not need to understand the source file's format after this boundary.
    /// </summary>
    public sealed record TrackerImportDefinition
    {
        public string PackId { get; init; } = string.Empty;
        public string SourceName { get; init; } = string.Empty;
        public LogicConfiguration Configuration { get; init; } = new();
        public ResolvedSeedFacts ResolvedFacts { get; init; } = new();
        public IReadOnlyDictionary<string, int> StartingItems { get; init; } =
            new Dictionary<string, int>();
        public IReadOnlyDictionary<string, RandomizedState> LocationPoolModes { get; init; } =
            new Dictionary<string, RandomizedState>();
        public IReadOnlyDictionary<string, RandomizedState> EntrancePoolModes { get; init; } =
            new Dictionary<string, RandomizedState>();
        public IReadOnlySet<string> EmptyLocations { get; init; } = new HashSet<string>();
        public IReadOnlyList<string> Warnings { get; init; } = [];
    }
}
