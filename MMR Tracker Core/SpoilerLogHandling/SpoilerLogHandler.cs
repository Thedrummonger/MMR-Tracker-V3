using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.SpoilerLogHandling;

public static class SpoilerLogHandler
{
    public static TrackerImportDefinition ReadSpoiler(
        TrackerExtensionCatalog extensions,
        LogicPackDefinition pack,
        string text,
        string sourceName)
    {
        var importer = extensions.ForPack<ITrackerSpoilerImporter>(pack)
            .FirstOrDefault(x => x.CanImport(pack, text, sourceName));
        if (importer is null)
            throw new InvalidDataException($"No installed extension can import this spoiler for pack '{pack.Id}'.");

        var import = importer.Import(pack, text, sourceName);
        if (!StringComparer.Ordinal.Equals(import.PackId, pack.Id))
            throw new InvalidDataException(
                $"Extension '{importer.Id}' returned data for pack '{import.PackId}' while '{pack.Id}' is loaded.");
        return import;
    }

    public static TrackerSessionState CreateImportedSession(
        TrackerSessionState previous,
        TrackerImportDefinition import)
    {
        var result = new TrackerSessionState();
        CopySet(previous.CheckedLocations, result.CheckedLocations);
        CopySet(previous.MarkedLocations, result.MarkedLocations);
        CopySet(previous.ManualEvents, result.ManualEvents);
        CopySet(previous.StarredLocations, result.StarredLocations);
        CopySet(previous.HiddenLocations, result.HiddenLocations);
        CopyDictionary(previous.HintTexts, result.HintTexts);
        CopyDictionary(previous.LocationNames, result.LocationNames);
        CopyDictionary(previous.EntranceNames, result.EntranceNames);
        CopyDictionary(previous.ItemNames, result.ItemNames);
        CopyDictionary(previous.AreaNames, result.AreaNames);
        CopySet(previous.StarredEntrances, result.StarredEntrances);
        CopySet(previous.HiddenEntrances, result.HiddenEntrances);
        CopyDictionary(previous.ReceivedItems, result.ReceivedItems);
        CopyDictionary(import.StartingItems, result.ItemAdjustments);
        result.StartingItemsConfigured = true;
        CopyDictionary(import.LocationPoolModes, result.LocationPoolModes);
        CopyDictionary(import.EntrancePoolModes, result.EntrancePoolModes);
        CopySet(import.EmptyLocations, result.EmptyLocations);
        foreach (var id in import.EmptyLocations) result.EmptyLocationSources[id] = FactProvenance.SpoilerLog;

        foreach (var entranceId in previous.EntranceBindings.Keys)
        {
            if (!import.ResolvedFacts.EntranceBindings.TryGetValue(entranceId, out var target)) continue;
            result.EntranceBindings[entranceId] = target;
            result.PendingEntranceBindings[entranceId] = target;
            if (import.ResolvedFacts.EntranceDestinationIds.TryGetValue(entranceId, out var destinationId))
                result.EntranceDestinationIds[entranceId] = destinationId;
        }
        foreach (var entranceId in previous.MarkedEntrances)
        {
            if (!import.ResolvedFacts.EntranceBindings.TryGetValue(entranceId, out var target)) continue;
            result.MarkedEntrances.Add(entranceId);
            result.PendingEntranceBindings[entranceId] = target;
            if (import.ResolvedFacts.EntranceDestinationIds.TryGetValue(entranceId, out var destinationId))
                result.EntranceDestinationIds[entranceId] = destinationId;
        }
        return result;
    }

    public static TrackerSessionState MergeProgress(
        TrackerSessionState baseline,
        TrackerSaveDefinition current)
    {
        var result = baseline.Copy();
        CopySet(current.Session.CheckedLocations, result.CheckedLocations);
        CopySet(current.Session.MarkedLocations, result.MarkedLocations);
        CopySet(current.Session.ManualEvents, result.ManualEvents);
        CopySet(current.Session.StarredLocations, result.StarredLocations);
        CopySet(current.Session.HiddenLocations, result.HiddenLocations);
        CopyDictionary(current.Session.HintTexts, result.HintTexts);
        CopyDictionary(current.Session.LocationNames, result.LocationNames);
        CopyDictionary(current.Session.EntranceNames, result.EntranceNames);
        CopyDictionary(current.Session.ItemNames, result.ItemNames);
        CopyDictionary(current.Session.AreaNames, result.AreaNames);
        CopySet(current.Session.StarredEntrances, result.StarredEntrances);
        CopySet(current.Session.HiddenEntrances, result.HiddenEntrances);
        CopyDictionary(current.Session.EntranceBindings, result.EntranceBindings);
        CopyDictionary(current.Session.PendingEntranceBindings, result.PendingEntranceBindings);
        CopyDictionary(current.Session.EntranceDestinationIds, result.EntranceDestinationIds);
        CopySet(current.Session.MarkedEntrances, result.MarkedEntrances);
        CopyDictionary(current.Session.ReceivedItems, result.ReceivedItems);

        foreach (var id in current.Session.CheckedLocations.Concat(current.Session.MarkedLocations))
        {
            if (current.Session.LocationPlacements.TryGetValue(id, out var manualItem))
            {
                result.LocationPlacements[id] = manualItem;
                result.EmptyLocations.Remove(id);
                result.EmptyLocationSources.Remove(id);
            }
            else if (current.Session.EmptyLocations.Contains(id))
            {
                // A newly learned empty reward replaces both baseline and spoiler items.
                result.LocationPlacements.Remove(id);
                result.EmptyLocations.Add(id);
                if (current.Session.EmptyLocationSources.TryGetValue(id, out var source))
                    result.EmptyLocationSources[id] = source;
                else
                    result.EmptyLocationSources.Remove(id);
            }
            else if (current.ResolvedFacts.LocationPlacements.TryGetValue(id, out var spoilerItem))
            {
                result.LocationPlacements[id] = spoilerItem;
                result.EmptyLocations.Remove(id);
                result.EmptyLocationSources.Remove(id);
            }
        }
        return result;
    }

    private static void CopySet<T>(IEnumerable<T> source, HashSet<T> target)
    {
        target.Clear();
        target.UnionWith(source);
    }

    private static void CopyDictionary<TKey, TValue>(
        IEnumerable<KeyValuePair<TKey, TValue>> source,
        Dictionary<TKey, TValue> target) where TKey : notnull
    {
        target.Clear();
        foreach (var pair in source) target[pair.Key] = pair.Value;
    }
}
