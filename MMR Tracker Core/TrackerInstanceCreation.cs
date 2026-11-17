using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core;

/// <summary>Builds live objects from compiled logic and restores their saved state and object references.</summary>
internal static class TrackerInstanceCreation
{
    public static TrackerInstance CreateInstance(
        InstanceContainer Container,
        LogicPackDefinition Pack,
        CompiledWorld World,
        TrackerSessionState Save,
        TrackerInstance? Previous = null)
    {
        var Instance = new TrackerInstance(Container);
        if (Previous is not null)
        {
            foreach (var Item in Previous.ItemPool.Values.Where(Item => Item is ExternalItem || Item.PackId == World.PackId))
            {
                if (Item is not ExternalItem) Item.Active = false;
                Instance.ItemPool[Item.ID] = Item;
            }
            foreach (var Player in Previous.Players) Instance.Players.Add(Player.Key, Player.Value);
            foreach (var Location in Previous.ExternalLocations) Instance.ExternalLocations.Add(Location.Key, Location.Value);
        }
        foreach (var Item in World.Items.Values) Instance.ItemPool[Item.ID] = Item;
        foreach (var Item in Instance.ItemPool.Values) Item.SetParent(Instance);
        foreach (var Entrance in World.Entrances.Values)
            Instance.ExitPool.Add(Entrance.ID, new EntranceRandoExit(Instance, Entrance,
                World.EntranceDestinations.GetValueOrDefault(Entrance.ID)));

        var Definitions = new[] { Pack.BaseWorld }
            .Concat(Pack.VariantGroups.SelectMany(x => x.Variants).Select(x => x.World))
            .Concat(Pack.Overlays.Select(x => x.World)).ToArray();
        foreach (var Definition in Definitions.SelectMany(x => x.Items))
        {
            if (Instance.ItemPool.ContainsKey(Definition.Id)) continue;
            var Item = new ItemObject(Pack.Id, Pack.GameId, Definition.Id, Definition.Name,
                Definition.Tags, Definition.NetworkIds)
            {
                Active = false,
                StartingItemAllowed = Definition.ValidStartingItem,
                MaxAmountInWorld = Definition.MaxAmountInWorld,
            };
            Item.SetParent(Instance);
            Instance.ItemPool.Add(Item.ID, Item);
        }
        foreach (var Item in Instance.ItemPool.Values)
        {
            Item.LogicItem = Item;
            Item.AliasedItems.Clear();
        }
        foreach (var Alias in World.ItemAliases)
        {
            var TargetID = Alias.Value;
            while (World.ItemAliases.TryGetValue(TargetID, out var NextID)) TargetID = NextID;
            if (!Instance.ItemPool.TryGetValue(Alias.Key, out var Item) ||
                !Instance.ItemPool.TryGetValue(TargetID, out var Target)) continue;
            Item.LogicItem = Target;
            Target.AliasedItems.Add(Item);
        }
        foreach (var Entry in World.LocationLogicEntries)
            AddCheck(Entry.Key, Entry.Value[0].GetName(), Entry.Value, true);
        foreach (var Area in World.Areas.Values)
        {
            Instance.AreaPool[Area.ID] = Area;
        }
        foreach (var Definition in Definitions.SelectMany(x => x.Areas))
        {
            if (!Instance.AreaPool.ContainsKey(Definition.Id))
                Instance.AreaPool.Add(Definition.Id, new EntranceRandoArea(Definition.Id, Definition.Name,
                    false, [], [], [], [], [], [], Definition.Tags) { Active = false });
        }
        foreach (var Area in Instance.AreaPool.Values) Area.SetParent(Instance);
        foreach (var Area in Definitions.SelectMany(x => x.Areas))
        {
            foreach (var Definition in Area.Locations)
            {
                if (Instance.GetCheckableLocationByID(Definition.Id) is not null) continue;
                var LogicEntry = new CompiledLocationLogic(Definition.Id, Definition.Name, Definition.DisplayArea, Definition.Kind,
                    Definition.ValidItemTypes, LogicExpression.False,
                    Definition.OriginalItemId, Definition.Tags, Definition.NetworkIds) { FactIds = Definition.FactIds };
                LogicEntry.AttachToArea(Instance.AreaPool[Area.Id]);
                AddCheck(Definition.Id, Definition.Name, [LogicEntry], false);
            }
            foreach (var Definition in Area.Entrances)
            {
                if (Instance.ExitPool.ContainsKey(Definition.Id)) continue;
                var Entrance = new CompiledEntrance(Definition.Id, Definition.Name, Definition.DisplayArea,
                    Definition.ReverseEntranceId, Definition.TargetAreaId, Definition.TargetAreaId,
                    LogicExpression.False, Definition.CanShuffle, [], Definition.Tags) { FactIds = Definition.FactIds };
                Entrance.AttachToArea(Instance.AreaPool[Area.Id]);
                Entrance.LinkAreas(Instance.AreaPool);
                var Destination = Entrance.OriginalTargetArea is null ? null : new EntranceRandoDestination(Entrance);
                Instance.ExitPool.Add(Definition.Id, new EntranceRandoExit(Instance, Entrance, Destination) { Active = false });
            }
        }
        foreach (var ID in Save.CheckedLocations.Concat(Save.MarkedLocations).Concat(Save.LocationPlacements.Keys)
            .Concat(Save.LocationPoolModes.Keys).Concat(Save.EmptyLocations).Concat(Save.StarredLocations)
            .Concat(Save.HiddenLocations).Concat(Save.HintTexts.Keys).Concat(Save.LocationNames.Keys)
            .Concat(World.ResolvedFacts.LocationPlacements.Keys).Concat(World.ResolvedFacts.HintTexts.Keys)
            .Concat(World.ResolvedFacts.HintedLocationItems.Keys).Distinct())
        {
            if (Instance.GetCheckableLocationByID(ID) is not null) continue;
            var OldHint = Previous?.HintPool.GetValueOrDefault(ID);
            if (OldHint is not null || Save.HintTexts.ContainsKey(ID) || World.ResolvedFacts.HintTexts.ContainsKey(ID)
                || World.ResolvedFacts.HintedLocationItems.ContainsKey(ID))
            {
                Instance.HintPool.Add(ID, new HintObject(Instance, ID, OldHint?.GetName() ?? ID,
                    OldHint?.LogicEntries ?? []) { Active = false });
                continue;
            }
            var OldLocation = Previous?.LocationPool.GetValueOrDefault(ID);
            var OriginalItem = OldLocation?.OriginalItem is { } Item ? Instance.ResolveItem(Item.Reference, World) : null;
            Instance.LocationPool.Add(ID, new LocationObject(Instance, ID, OldLocation?.GetName() ?? ID,
                OldLocation?.LogicEntries.OfType<CompiledLocationLogic>().ToArray() ?? [], OriginalItem) { Active = false });
        }
        if (Previous is not null)
        {
            foreach (var Exit in Previous.ExitPool.Values.Where(x => !Instance.ExitPool.ContainsKey(x.ID)))
                Instance.ExitPool.Add(Exit.ID, new EntranceRandoExit(Instance, Exit.Entrance, Exit.OriginalDestination) { Active = false });
        }
        ApplySession(World, Instance, Save);
        return Instance;

        void AddCheck(string ID, string Name, IReadOnlyList<CompiledLocationLogic> LogicEntries, bool Active)
        {
            if (LogicEntries[0].Kind == LocationDefinitionKind.Hint)
                Instance.HintPool.Add(ID, new HintObject(Instance, ID, Name, LogicEntries) { Active = Active });
            else
            {
                var OriginalItemID = LogicEntries.Select(x => x.OriginalItemId).FirstOrDefault(x => x is not null);
                var OriginalItem = OriginalItemID is null ? null : Instance.ItemPool.GetValueOrDefault(OriginalItemID);
                Instance.LocationPool.Add(ID, new LocationObject(Instance, ID, Name, LogicEntries, OriginalItem) { Active = Active });
            }
        }
    }

    public static void ApplySession(
        CompiledWorld World,
        TrackerInstance Instance,
        TrackerSessionState Save)
    {
        foreach (var Location in Instance.LocationPool.Values.Cast<CheckableLocation>().Concat(Instance.HintPool.Values))
        {
            Location.CheckState = Save.CheckedLocations.Contains(Location.ID) ? CheckState.Checked :
                Save.MarkedLocations.Contains(Location.ID) ? CheckState.Marked : CheckState.Unchecked;
            Location.Starred = Save.StarredLocations.Contains(Location.ID);
            Location.Hidden = Save.HiddenLocations.Contains(Location.ID);
            Location.DisplayName = Save.LocationNames.GetValueOrDefault(Location.ID);
        }
        foreach (var Hint in Instance.HintPool.Values)
        {
            Hint.RandomizedState = Save.LocationPoolModes.GetValueOrDefault(Hint.ID,
                World.DefaultTrackerState.LocationPoolModes.GetValueOrDefault(Hint.ID, World.DefaultTrackerState.DefaultLocationPoolMode));
            Hint.HintText = Save.HintTexts.GetValueOrDefault(Hint.ID);
        }
        foreach (var Location in Instance.LocationPool.Values)
        {
            Location.RandomizedState = Save.LocationPoolModes.GetValueOrDefault(Location.ID,
                World.DefaultTrackerState.LocationPoolModes.GetValueOrDefault(Location.ID, World.DefaultTrackerState.DefaultLocationPoolMode));
            var Assignment = Save.LocationPlacements.GetValueOrDefault(Location.ID);
            Location.Randomizeditem.Item = Assignment is null ? null : Instance.ResolveItem(Assignment.Item, World);
            Location.Randomizeditem.OwningPlayer = Instance.ResolvePlayer(Assignment?.Recipient);
            Location.Randomizeditem.ItemSource = Assignment?.Provenance ??
                Save.EmptyLocationSources.GetValueOrDefault(Location.ID, FactProvenance.Manual);
            Location.Randomizeditem.IsEmpty = Save.EmptyLocations.Contains(Location.ID);
        }
        foreach (var Exit in Instance.ExitPool.Values)
        {
            Exit.CheckState = Save.EntranceBindings.ContainsKey(Exit.ID) ? CheckState.Checked :
                Save.MarkedEntrances.Contains(Exit.ID) ? CheckState.Marked : CheckState.Unchecked;
            Exit.RandomizedState = !Exit.IsRandomizableEntrance() ? RandomizedState.Unrandomized : Save.EntrancePoolModes.GetValueOrDefault(Exit.ID,
                World.DefaultTrackerState.EntrancePoolModes.GetValueOrDefault(Exit.ID, World.DefaultTrackerState.DefaultEntrancePoolMode));
            Exit.Starred = Save.StarredEntrances.Contains(Exit.ID);
            Exit.Hidden = Save.HiddenEntrances.Contains(Exit.ID);
            Exit.DisplayName = Save.EntranceNames.GetValueOrDefault(Exit.ID);
            var DestinationID = Save.EntranceDestinationIds.GetValueOrDefault(Exit.ID);
            var AreaID = Save.EntranceBindings.GetValueOrDefault(Exit.ID) ?? Save.PendingEntranceBindings.GetValueOrDefault(Exit.ID);
            Exit.DestinationExit = GetDestination(Instance, DestinationID, AreaID);
        }
        foreach (var Item in Instance.ItemPool.Values)
        {
            Item.AmountInStartingpool = 0;
        }
        foreach (var Area in Instance.AreaPool.Values) Area.DisplayName = Save.AreaNames.GetValueOrDefault(Area.ID);
        foreach (var StartingItem in Save.ItemAdjustments)
        {
            if (Instance.ItemPool.TryGetValue(StartingItem.Key, out var Item))
                Item.AmountInStartingpool += StartingItem.Value;
        }
        Instance.StartingItemsConfigured = Save.StartingItemsConfigured;
        Instance.ManualEvents.Clear();
        Instance.ManualEvents.UnionWith(Save.ManualEvents);
        Instance.ReceivedItems.Clear();
        foreach (var Receipt in Save.ReceivedItems.Values)
        {
            var Sender = Instance.ResolvePlayer(Receipt.Sender);
            Instance.ReceivedItems.Add(Receipt.CatalogKey, new TrackerItemReceipt(Receipt,
                Instance.ResolveNetworkItem(Receipt.Item, World), Sender, Instance.ResolveExternalLocation(Receipt.SourceLocation, Sender)));
        }
        foreach (var Item in Instance.ItemPool.Values) Item.DisplayName = Save.ItemNames.GetValueOrDefault(Item.ID);
    }

    public static void ApplySpoiler(TrackerInstance Instance, ResolvedSeedFacts Spoiler, CompiledWorld World)
    {
        foreach (var Location in Instance.LocationPool.Values)
        {
            var Item = Spoiler.LocationPlacements.GetValueOrDefault(Location.ID);
            Location.Randomizeditem.SpoilerLogGivenItem = Item is null ? null : Instance.ResolveItem(Item.Item, World);
            Location.Randomizeditem.SpoilerLogOwningPlayer = Instance.ResolvePlayer(Item?.Recipient);
            Location.Randomizeditem.SpoilerLogItemSource = Item?.Provenance ?? FactProvenance.SpoilerLog;
        }
        foreach (var Hint in Instance.HintPool.Values)
        {
            Hint.SpoilerHintText = Spoiler.HintTexts.GetValueOrDefault(Hint.ID);
            Hint.ParsedHintData = Spoiler.HintedLocationItems.GetValueOrDefault(Hint.ID)
                ?? new Dictionary<string, string>();
        }
        foreach (var Exit in Instance.ExitPool.Values)
        {
            var DestinationID = Spoiler.EntranceDestinationIds.GetValueOrDefault(Exit.ID);
            var AreaID = Spoiler.EntranceBindings.GetValueOrDefault(Exit.ID);
            Exit.SpoilerDefinedDestinationExit = GetDestination(Instance, DestinationID, AreaID);
        }
    }

    private static EntranceRandoDestination? GetDestination(TrackerInstance Instance, string? DestinationID, string? AreaID)
    {
        var Destination = DestinationID is null ? null : Instance.ExitPool.GetValueOrDefault(DestinationID)?.OriginalDestination;
        if (Destination is not null) return Destination;
        return AreaID is not null && Instance.AreaPool.TryGetValue(AreaID, out var Area) ? new EntranceRandoDestination(Area) : null;
    }

    public static void ApplyReachability(TrackerInstance Instance, ReachabilityResult Reachability)
    {
        foreach (var Location in Instance.LocationPool.Values.Cast<CheckableLocation>().Concat(Instance.HintPool.Values))
        {
            Location.Available = Reachability.ReachableLocationAreas.ContainsKey(Location.ID);
            Location.ReachableAreaIds = Reachability.ReachableLocationAreas.GetValueOrDefault(Location.ID)
                ?? new HashSet<string>(StringComparer.Ordinal);
        }
        foreach (var Entrance in Instance.ExitPool.Values)
            Entrance.Available = Reachability.ReachableEntrances.Contains(Entrance.ID);
        foreach (var Area in Instance.AreaPool.Values) Area.AquiredLocally.Clear();
        foreach (var Exit in Instance.ExitPool.Values)
            if (Exit.IsChecked() && Exit.Available && Exit.Entrance.TargetArea is { } Area)
                Area.AquiredLocally.Add(Exit);
        Instance.TotalLocationCount = Instance.LocationPool.Values.Count(x => x.IsTrackable);
        Instance.CheckedLocationCount = Instance.LocationPool.Values.Count(x => x.IsTrackable && x.IsChecked());
        Instance.MarkedLocationCount = Instance.LocationPool.Values.Count(x => x.IsTrackable && x.CheckState == CheckState.Marked);
        Instance.ReachableUncompletedLocationCount = Instance.LocationPool.Values.Count(x => x.IsTrackable && x.Available && !x.IsChecked());
        Instance.HasCompletionObjectives = Reachability.HasCompletionObjectives;
        Instance.CompletionObjectivesSatisfied = Reachability.IsComplete;
        Instance.PoolModesChanged = false;
    }
}
