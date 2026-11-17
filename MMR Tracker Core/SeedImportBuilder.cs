using MMR_Tracker_Core.SpoilerLogHandling;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Building;

/// <summary>
/// Collects a game's parsed seed data into the existing import contract. It does not
/// apply the import, check locations, infer settings, or communicate with a server.
/// </summary>
public sealed class SeedImportBuilder(string packId, string sourceName)
{
    public Dictionary<string, OptionValue> Options { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, ResolvedFact> Facts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> StartingItems { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, RandomizedState> LocationPoolModes { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, RandomizedState> EntrancePoolModes { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> EntranceBindings { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> EntranceDestinationIds { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, LocationPlacementReference> LocationPlacements { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> HintTexts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, IReadOnlyDictionary<string, string>> HintedLocationItems { get; set; } = new(StringComparer.Ordinal);
    public HashSet<string> EmptyLocations { get; set; } = new(StringComparer.Ordinal);
    public List<string> Warnings { get; } = [];

    public LogicConfiguration Configuration => new() { Values = Options };
    public ResolvedSeedFacts ResolvedFacts => new()
    {
        Values = Facts,
        EntranceBindings = EntranceBindings,
        EntranceDestinationIds = EntranceDestinationIds,
        LocationPlacements = LocationPlacements,
        HintTexts = HintTexts,
        HintedLocationItems = HintedLocationItems,
    };

    public void SetFact(string id, OptionValue value, FactProvenance provenance) =>
        Facts[id] = new ResolvedFact { Value = value, Provenance = provenance };

    public void BindEntrance(string sourceId, string targetAreaId, string destinationEntranceId)
    {
        EntranceBindings[sourceId] = targetAreaId;
        EntranceDestinationIds[sourceId] = destinationEntranceId;
    }

    /// <summary>Finish populating the builder before handing its data to the tracker.</summary>
    public TrackerImportDefinition Build() => new()
    {
        PackId = packId,
        SourceName = sourceName,
        Configuration = Configuration,
        ResolvedFacts = ResolvedFacts,
        StartingItems = StartingItems,
        LocationPoolModes = LocationPoolModes,
        EntrancePoolModes = EntrancePoolModes,
        EmptyLocations = EmptyLocations,
        Warnings = Warnings.Distinct(StringComparer.Ordinal).ToArray(),
    };
}
