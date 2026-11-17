using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Building;

/// <summary>
/// Fluent construction of pack records. Calls return copies; collection methods
/// replace the collection. Pass an enumerable when exporting many definitions.
/// </summary>
public static class WorldBuilder
{
    public static LogicPackDefinition Pack(string id, string gameId, string name, string version) =>
        new() { Id = id, GameId = gameId, Name = name, Version = version };
    public static TrackerPresetDefinition Preset(string id, string name, LogicConfiguration configuration, TrackerDefaultState trackerState) =>
        new() { Id = id, Name = name, Configuration = configuration, TrackerState = trackerState };
    public static LogicPackDefinition Presets(this LogicPackDefinition pack, params TrackerPresetDefinition[] presets) =>
        pack.Presets((IEnumerable<TrackerPresetDefinition>)presets);
    public static LogicPackDefinition Presets(this LogicPackDefinition pack, IEnumerable<TrackerPresetDefinition> presets) =>
        pack with { Presets = presets.ToArray() };
    public static WorldFragmentDefinition World() => new();
    public static ItemDefinition Item(string id, string name) => new() { Id = id, Name = name };
    public static ItemDefinition ValidStartingItem(this ItemDefinition item, bool value = true) => item with { ValidStartingItem = value };
    public static ItemDefinition MaxAmountInWorld(this ItemDefinition item, int value) => item with { MaxAmountInWorld = value };
    public static AreaDefinition Area(string id, string name) => new() { Id = id, Name = name };
    public static LocationDefinition Location(string id, string name) => new() { Id = id, Name = name };
    public static LocationDefinition Hint(string id, string name) => Location(id, name) with { Kind = LocationDefinitionKind.Hint };
    public static EventDefinition Event(string id, LogicExpression requirement) => new() { Id = id, Requirement = requirement };
    public static EntranceDefinition Entrance(string id, string name, string? targetAreaId) =>
        new() { Id = id, Name = name, TargetAreaId = targetAreaId };
    public static ObjectiveDefinition Objective(string id, string name, LogicExpression requirement) =>
        new() { Id = id, Name = name, Requirement = requirement };
    public static WorldVariantDefinition Variant(string id, string name, LogicExpression selectedWhen, WorldFragmentDefinition world) =>
        new() { Id = id, Name = name, SelectedWhen = selectedWhen, World = world };
    public static WorldVariantGroupDefinition VariantGroup(string id, params WorldVariantDefinition[] variants) =>
        new() { Id = id, Variants = variants };
    public static WorldOverlayDefinition Overlay(string id, LogicExpression selectedWhen, WorldFragmentDefinition world) =>
        new() { Id = id, SelectedWhen = selectedWhen, World = world };

    public static LogicPackDefinition BaseWorld(this LogicPackDefinition pack, WorldFragmentDefinition world) => pack with { BaseWorld = world };
    public static LogicPackDefinition DefaultTrackerState(this LogicPackDefinition pack, TrackerDefaultState defaults) => pack with { DefaultTrackerState = defaults };
    public static LogicPackDefinition AreaOrder(this LogicPackDefinition pack, params string[] values) => pack.AreaOrder((IEnumerable<string>)values);
    public static LogicPackDefinition AreaOrder(this LogicPackDefinition pack, IEnumerable<string> values) => pack with { AreaOrder = values.ToArray() };
    public static LogicPackDefinition Options(this LogicPackDefinition pack, params OptionDefinition[] values) => pack.Options((IEnumerable<OptionDefinition>)values);
    public static LogicPackDefinition Options(this LogicPackDefinition pack, IEnumerable<OptionDefinition> values) => pack with { Options = values.ToArray() };
    public static LogicPackDefinition Tricks(this LogicPackDefinition pack, params TrickDefinition[] values) => pack.Tricks((IEnumerable<TrickDefinition>)values);
    public static LogicPackDefinition Tricks(this LogicPackDefinition pack, IEnumerable<TrickDefinition> values) => pack with { Tricks = values.ToArray() };
    public static LogicPackDefinition ResolvedFactDefinitions(this LogicPackDefinition pack, params ResolvedFactDefinition[] values) => pack.ResolvedFactDefinitions((IEnumerable<ResolvedFactDefinition>)values);
    public static LogicPackDefinition ResolvedFactDefinitions(this LogicPackDefinition pack, IEnumerable<ResolvedFactDefinition> values) => pack with { ResolvedFactDefinitions = values.ToArray() };
    public static LogicPackDefinition StateDimensions(this LogicPackDefinition pack, params StateDimensionDefinition[] values) => pack.StateDimensions((IEnumerable<StateDimensionDefinition>)values);
    public static LogicPackDefinition StateDimensions(this LogicPackDefinition pack, IEnumerable<StateDimensionDefinition> values) => pack with { StateDimensions = values.ToArray() };
    public static LogicPackDefinition Objectives(this LogicPackDefinition pack, params ObjectiveDefinition[] values) => pack.Objectives((IEnumerable<ObjectiveDefinition>)values);
    public static LogicPackDefinition Objectives(this LogicPackDefinition pack, IEnumerable<ObjectiveDefinition> values) => pack with { Objectives = values.ToArray() };
    public static LogicPackDefinition VariantGroups(this LogicPackDefinition pack, params WorldVariantGroupDefinition[] values) => pack.VariantGroups((IEnumerable<WorldVariantGroupDefinition>)values);
    public static LogicPackDefinition VariantGroups(this LogicPackDefinition pack, IEnumerable<WorldVariantGroupDefinition> values) => pack with { VariantGroups = values.ToArray() };
    public static LogicPackDefinition Overlays(this LogicPackDefinition pack, params WorldOverlayDefinition[] values) => pack.Overlays((IEnumerable<WorldOverlayDefinition>)values);
    public static LogicPackDefinition Overlays(this LogicPackDefinition pack, IEnumerable<WorldOverlayDefinition> values) => pack with { Overlays = values.ToArray() };
    public static LogicPackDefinition OptionNormalizationRules(this LogicPackDefinition pack, IEnumerable<OptionNormalizationRule> values) => pack with { OptionNormalizationRules = values.ToArray() };
    public static LogicPackDefinition TransformRules(this LogicPackDefinition pack, params WorldTransformRule[] values) => pack.TransformRules((IEnumerable<WorldTransformRule>)values);
    public static LogicPackDefinition TransformRules(this LogicPackDefinition pack, IEnumerable<WorldTransformRule> values) => pack with { TransformRules = values.ToArray() };
    public static LogicPackDefinition Symbols(this LogicPackDefinition pack, IEnumerable<KeyValuePair<string, LogicExpression>> values) =>
        pack with { Symbols = values.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal) };
    public static LogicPackDefinition Symbol(this LogicPackDefinition pack, string id, LogicExpression expression) =>
        pack with { Symbols = new Dictionary<string, LogicExpression>(pack.Symbols, StringComparer.Ordinal) { [id] = expression } };

    public static WorldFragmentDefinition Items(this WorldFragmentDefinition world, params ItemDefinition[] values) => world.Items((IEnumerable<ItemDefinition>)values);
    public static WorldFragmentDefinition Items(this WorldFragmentDefinition world, IEnumerable<ItemDefinition> values) => world with { Items = values.ToArray() };
    public static WorldFragmentDefinition Areas(this WorldFragmentDefinition world, params AreaDefinition[] values) => world.Areas((IEnumerable<AreaDefinition>)values);
    public static WorldFragmentDefinition Areas(this WorldFragmentDefinition world, IEnumerable<AreaDefinition> values) => world with { Areas = values.ToArray() };

    public static AreaDefinition Start(this AreaDefinition area, params IReadOnlyDictionary<string, string>[] initialStates) => area with { IsStart = true, InitialStates = initialStates };
    public static AreaDefinition Locations(this AreaDefinition area, params LocationDefinition[] values) => area.Locations((IEnumerable<LocationDefinition>)values);
    public static AreaDefinition Locations(this AreaDefinition area, IEnumerable<LocationDefinition> values) => area with { Locations = values.ToArray() };
    public static AreaDefinition Events(this AreaDefinition area, params EventDefinition[] values) => area.Events((IEnumerable<EventDefinition>)values);
    public static AreaDefinition Events(this AreaDefinition area, IEnumerable<EventDefinition> values) => area with { Events = values.ToArray() };
    public static AreaDefinition Entrances(this AreaDefinition area, params EntranceDefinition[] values) => area.Entrances((IEnumerable<EntranceDefinition>)values);
    public static AreaDefinition Entrances(this AreaDefinition area, IEnumerable<EntranceDefinition> values) => area with { Entrances = values.ToArray() };
    public static AreaDefinition StateTransitions(this AreaDefinition area, params StateTransitionDefinition[] values) => area.StateTransitions((IEnumerable<StateTransitionDefinition>)values);
    public static AreaDefinition StateTransitions(this AreaDefinition area, IEnumerable<StateTransitionDefinition> values) => area with { StateTransitions = values.ToArray() };
    public static AreaDefinition StateExpansions(this AreaDefinition area, params AreaStateExpansionDefinition[] values) => area.StateExpansions((IEnumerable<AreaStateExpansionDefinition>)values);
    public static AreaDefinition StateExpansions(this AreaDefinition area, IEnumerable<AreaStateExpansionDefinition> values) => area with { StateExpansions = values.ToArray() };

    public static LocationDefinition DisplayArea(this LocationDefinition location, string? value) => location with { DisplayArea = value };
    public static LocationDefinition OriginalItem(this LocationDefinition location, string? itemId) => location with { OriginalItemId = itemId };
    public static T Facts<T>(this T entry, params string[] ids) where T : LogicEntryDefinition => entry.Facts((IEnumerable<string>)ids);
    public static T Facts<T>(this T entry, IEnumerable<string> ids) where T : LogicEntryDefinition => entry with { FactIds = ids.ToArray() };
    public static LocationDefinition ValidItemTypes(this LocationDefinition location, params string[] values) => location with { ValidItemTypes = new(values, StringComparer.Ordinal) };
    public static EntranceDefinition DisplayArea(this EntranceDefinition entrance, string? value) => entrance with { DisplayArea = value };
    public static EntranceDefinition ReverseEntrance(this EntranceDefinition entrance, string? id) => entrance with { ReverseEntranceId = id };
    public static EntranceDefinition CanShuffle(this EntranceDefinition entrance, bool value = true) => entrance with { CanShuffle = value };
    public static EntranceDefinition StateEffects(this EntranceDefinition entrance, params StateEffectDefinition[] values) => entrance with { StateEffects = values };
    public static ObjectiveDefinition RequiredForCompletion(this ObjectiveDefinition objective, bool value) => objective with { RequiredForCompletion = value };
    public static WorldVariantGroupDefinition Required(this WorldVariantGroupDefinition group, bool value) => group with { Required = value };

    public static LocationDefinition Requirement(this LocationDefinition location, LogicExpression value) => location with { Requirement = value };
    public static EntranceDefinition Requirement(this EntranceDefinition entrance, LogicExpression value) => entrance with { Requirement = value };
    public static ItemDefinition EnabledWhen(this ItemDefinition item, LogicExpression value) => item with { EnabledWhen = value };
    public static AreaDefinition EnabledWhen(this AreaDefinition area, LogicExpression value) => area with { EnabledWhen = value };
    public static LocationDefinition EnabledWhen(this LocationDefinition location, LogicExpression value) => location with { EnabledWhen = value };
    public static EventDefinition EnabledWhen(this EventDefinition definition, LogicExpression value) => definition with { EnabledWhen = value };
    public static EntranceDefinition EnabledWhen(this EntranceDefinition entrance, LogicExpression value) => entrance with { EnabledWhen = value };
    public static ObjectiveDefinition EnabledWhen(this ObjectiveDefinition objective, LogicExpression value) => objective with { EnabledWhen = value };

    public static ItemDefinition Tags(this ItemDefinition item, params string[] values) => item.Tags((IEnumerable<string>)values);
    public static ItemDefinition Tags(this ItemDefinition item, IEnumerable<string> values) => item with { Tags = new(values, StringComparer.Ordinal) };
    public static AreaDefinition Tags(this AreaDefinition area, params string[] values) => area.Tags((IEnumerable<string>)values);
    public static AreaDefinition Tags(this AreaDefinition area, IEnumerable<string> values) => area with { Tags = new(values, StringComparer.Ordinal) };
    public static LocationDefinition Tags(this LocationDefinition location, params string[] values) => location.Tags((IEnumerable<string>)values);
    public static LocationDefinition Tags(this LocationDefinition location, IEnumerable<string> values) => location with { Tags = new(values, StringComparer.Ordinal) };
    public static EntranceDefinition Tags(this EntranceDefinition entrance, params string[] values) => entrance.Tags((IEnumerable<string>)values);
    public static EntranceDefinition Tags(this EntranceDefinition entrance, IEnumerable<string> values) => entrance with { Tags = new(values, StringComparer.Ordinal) };
    public static ItemDefinition NetworkIds(this ItemDefinition item, params string[] values) => item.NetworkIds((IEnumerable<string>)values);
    public static ItemDefinition NetworkIds(this ItemDefinition item, IEnumerable<string> values) => item with { NetworkIds = new(values, StringComparer.Ordinal) };
    public static LocationDefinition NetworkIds(this LocationDefinition location, params string[] values) => location.NetworkIds((IEnumerable<string>)values);
    public static LocationDefinition NetworkIds(this LocationDefinition location, IEnumerable<string> values) => location with { NetworkIds = new(values, StringComparer.Ordinal) };

    public static TrackerDefaultState Defaults(RandomizedState locations = RandomizedState.Randomized,
        RandomizedState entrances = RandomizedState.Unrandomized) =>
        new() { DefaultLocationPoolMode = locations, DefaultEntrancePoolMode = entrances };
    public static TrackerDefaultState LocationMode(this TrackerDefaultState defaults, string id, RandomizedState mode) =>
        defaults with { LocationPoolModes = new Dictionary<string, RandomizedState>(defaults.LocationPoolModes, StringComparer.Ordinal) { [id] = mode } };
    public static TrackerDefaultState EntranceMode(this TrackerDefaultState defaults, string id, RandomizedState mode) =>
        defaults with { EntrancePoolModes = new Dictionary<string, RandomizedState>(defaults.EntrancePoolModes, StringComparer.Ordinal) { [id] = mode } };
    public static TrackerDefaultState StartingItem(this TrackerDefaultState defaults, string id, int count) =>
        defaults with { StartingItems = new Dictionary<string, int>(defaults.StartingItems, StringComparer.Ordinal) { [id] = count } };
}
