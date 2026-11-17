using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core;

/// <summary>Shared actions for frontends and network batches; update objects here so logic stays in sync.</summary>
public static class LocationChecker
{
    public static InstanceUpdateResult RecordLocation(this InstanceContainer container, LocationObject location, CheckState state, ItemObject? item, TrackerPlayer? recipient = null, FactProvenance provenance = FactProvenance.Manual)
        => container.RecordLocations([new(location, state)
        {
            HasPlacementAssignment = state != CheckState.Unchecked,
            Item = item,
            Recipient = recipient,
            Provenance = provenance,
        }]);

    /// <summary>
    /// Validates and applies many location changes as one transaction, then rebuilds
    /// item sources and solves reachability exactly once.
    /// </summary>
    public static InstanceUpdateResult RecordLocations(this InstanceContainer container, IEnumerable<LocationTrackingChange> changes)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            return RecordLocationsCore(container, changes, refresh: true);
        }
    }

    /// <summary>Record a user's batch, enforcing item limits and confirming Coop placements as local evidence.</summary>
    public static InstanceUpdateResult RecordManualLocations(this InstanceContainer container, IEnumerable<LocationTrackingChange> changes)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            var Batch = changes.Select(Change => !Change.HasPlacementAssignment && Change.State == CheckState.Checked &&
                Change.Location.GetItemSource() == LocationPlacementSource.Network
                    ? Change with
                    {
                        HasPlacementAssignment = true,
                        Item = Change.Location.GetItemAtCheck(),
                        Recipient = Change.Location.GetOwningPlayer(),
                        Provenance = FactProvenance.Manual,
                    }
                    : Change).ToArray();
            var Error = container.Instance.GetPlacementLimitError(Batch);
            return Error is null ? RecordLocationsCore(container, Batch, refresh: true) : ActionFailure(Error);
        }
    }

    private static InstanceUpdateResult RecordLocationsCore(InstanceContainer container, IEnumerable<LocationTrackingChange> changes, bool refresh)
    {
        var Batch = changes.ToArray();
        if (Batch.Length == 0)
        {
            return container.CurrentUpdate();
        }

        if (Batch.Select(x => x.Location.ID).Distinct(StringComparer.Ordinal).Count() != Batch.Length)
        {
            return ActionFailure("A location can only appear once in an atomic tracking batch.");
        }

        var Normalized = new List<LocationTrackingChange>(Batch.Length);
        foreach (var Change in Batch)
        {
            if (!container.Instance!.LocationPool.TryGetValue(Change.Location.ID, out var Location) || !Location.Active)
            {
                return ActionFailure($"The active world has no location '{Change.Location.ID}'.");
            }

            if (Location.RandomizedState == RandomizedState.Unrandomized)
            {
                return ActionFailure($"Location '{Location.ID}' cannot be manually changed while its pool mode is '{Location.RandomizedState}'.");
            }

            if (Location.IsUnrandomized() && Change.HasPlacementAssignment)
            {
                return ActionFailure($"Unrandomized location '{Location.ID}' uses its original item.");
            }

            var Item = Change.Item;
            var Recipient = Change.Recipient;
            if (Change.HasPlacementAssignment)
            {
                var ObjectError = NormalizePlacementObjects(container, ref Item, ref Recipient);
                if (ObjectError is not null)
                {
                    return ObjectError;
                }

                var PlacementError = ValidateLocationPlacement(Location, Item);
                if (PlacementError is not null)
                    return PlacementError;
            }

            if (Change.State != CheckState.Unchecked && !Change.HasPlacementAssignment && !Location.HasItem())
            {
                return ActionFailure($"Location '{Location.ID}' needs an item or explicit empty assignment before it can be {Change.State.ToString().ToLowerInvariant()}.");
            }

            Normalized.Add(Change with { Location = Location, Item = Item, Recipient = Recipient });
        }

        foreach (var Change in Normalized)
        {
            if (Change.HasPlacementAssignment)
            {
                SetManualPlacement(Change.Location, Change.Item, Change.Recipient, Change.Provenance);
            }

            SetLocationStateCore(Change.Location, Change.State, ClearManualAssignment: !Change.HasPlacementAssignment);
        }

        return refresh ? container.RefreshCore() : container.CurrentUpdate();
    }

    public static InstanceUpdateResult AssignLocationItem(this InstanceContainer container, LocationObject location, ItemObject? item, TrackerPlayer? recipient = null, FactProvenance provenance = FactProvenance.Manual)
    {
        lock (container.SyncRoot)
        {
            if (!container.Instance!.LocationPool.TryGetValue(location.ID, out var CurrentLocation) || !CurrentLocation.Active)
                return ActionFailure($"The active world has no location '{location.ID}'.");
            location = CurrentLocation;
            if (location.IsUnrandomized())
                return ActionFailure($"Unrandomized location '{location.ID}' uses its original item.");
            var ObjectError = NormalizePlacementObjects(container, ref item, ref recipient);
            if (ObjectError is not null)
                return ObjectError;
            var PlacementError = ValidateLocationPlacement(location, item);
            if (PlacementError is not null)
                return PlacementError;
            SetManualPlacement(location, item, recipient, provenance);
            return container.RefreshCore();
        }
    }

    public static InstanceUpdateResult ClearLocationAssignment(this InstanceContainer container, string locationId)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            if (!container.Instance!.LocationPool.TryGetValue(locationId, out var Location) || !Location.Active)
                return ActionFailure($"The active world has no location '{locationId}'.");

            ClearManualPlacement(Location);
            return container.RefreshCore();
        }
    }

    public static InstanceUpdateResult SetRandomizedState(this InstanceContainer container,
        IEnumerable<string> checkIds, RandomizedState state)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            var Locations = new List<CheckableLocation>();
            foreach (var ID in checkIds.Distinct(StringComparer.Ordinal))
            {
                var Location = container.Instance!.GetCheckableLocationByID(ID);
                if (Location is null || !Location.Active)
                    return ActionFailure($"The active world has no check '{ID}'.");
                if (Location is LocationObject { OriginalItem: null } &&
                    state is RandomizedState.Unrandomized or RandomizedState.UnrandomizedManual)
                    return ActionFailure($"Location '{Location.ID}' has no original item.");
                if (Location is EntranceRandoExit Exit && !Exit.IsRandomizableEntrance())
                    return ActionFailure($"Entrance '{Location.ID}' is not randomizable.");
                Locations.Add(Location);
            }
            if (Locations.Count == 0) return container.CurrentUpdate();

            var Previous = container.CaptureSession();
            foreach (var Location in Locations) Location.SetRandomizedState(state);
            var Update = container.RecompileCore(container.Pack!, container.Configuration!, container.ResolvedFacts);
            if (Update.Success) return Update;
            container.RestoreSession(Previous);
            return ActionFailure($"The selected checks could not use randomized state '{state}'.", Update);
        }
    }

    public static InstanceUpdateResult SetStarred(this InstanceContainer container, string locationId, bool starred) => SetStarred(container, [locationId], starred);
    public static InstanceUpdateResult SetStarred(this InstanceContainer container, IEnumerable<string> locationIds, bool starred)
        => SetCheckableFlag(container, locationIds, Location => Location.Starred = starred);

    public static InstanceUpdateResult SetHidden(this InstanceContainer container, string locationId, bool hidden) => SetHidden(container, [locationId], hidden);
    public static InstanceUpdateResult SetHidden(this InstanceContainer container, IEnumerable<string> locationIds, bool hidden)
        => SetCheckableFlag(container, locationIds, Location => Location.Hidden = hidden);

    public static InstanceUpdateResult SetHint(this InstanceContainer container, HintObject hint, CheckState state,
        string? hintText, bool markHintedLocations = false, Func<LocationObject, bool>? canMarkLocation = null)
        => container.RecordHints([new(hint, state, hintText)], markHintedLocations, canMarkLocation);

    public static InstanceUpdateResult RecordHints(this InstanceContainer container, IEnumerable<HintTrackingChange> changes,
        bool markHintedLocations = false, Func<LocationObject, bool>? canMarkLocation = null)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            var Hints = new List<HintTrackingChange>();
            foreach (var Change in changes)
            {
                if (!container.Instance!.HintPool.TryGetValue(Change.Hint.ID, out var Hint) || !Hint.Active)
                    return ActionFailure($"The active world has no hint '{Change.Hint.ID}'.");
                var Text = string.IsNullOrWhiteSpace(Change.Text) ? Hint.SpoilerHintText : Change.Text.Trim();
                if (Change.State != CheckState.Unchecked && string.IsNullOrWhiteSpace(Text))
                    return ActionFailure($"Hint '{Hint.ID}' needs hint text before it can be recorded.");
                Hints.Add(new(Hint, Change.State, Text));
            }

            foreach (var Change in Hints)
            {
                Change.Hint.CheckState = Change.State;
                Change.Hint.HintText = Change.State == CheckState.Unchecked ? null : Change.Text;
            }
            var Locations = markHintedLocations
                ? GetHintedLocationsToUpdate(Hints.Select(x => x.Hint))
                    .Where(x => canMarkLocation?.Invoke(x) != false).ToArray()
                : [];
            return Locations.Length == 0 ? container.CurrentUpdate() :
                container.RecordLocations(Locations.Select(x => new LocationTrackingChange(x, CheckState.Marked)));
        }
    }

    public static IEnumerable<LocationObject> GetHintedLocationsToUpdate(IEnumerable<HintObject> Hints)
    {
        var Locations = new HashSet<LocationObject>();
        foreach (var Hint in Hints.Where(Hint => Hint.CheckState == CheckState.Checked))
        {
            foreach (var Claim in Hint.ParsedHintData)
            {
                var Location = Hint.GetParent().LocationPool.GetValueOrDefault(Claim.Key);
                if (Location is { Active: true, CheckState: CheckState.Unchecked } && !Location.IsUnrandomized() &&
                    Location.GetItemAtCheck()?.ID == Claim.Value) Locations.Add(Location);
            }
        }
        return Locations;
    }

    public static InstanceUpdateResult SetStartingItemCount(this InstanceContainer container, string itemId, int startingCount)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            if (!TryResolveItem(container, itemId, out var ResolvedItemId))
            {
                return ActionFailure($"The active world has no item '{itemId}'.");
            }

            if (startingCount < 0)
            {
                return ActionFailure($"'{container.Instance!.ItemPool[ResolvedItemId].GetName()}' cannot have a negative starting count.");
            }

            container.Instance!.ItemPool[ResolvedItemId].AmountInStartingpool = startingCount;
            container.Instance.StartingItemsConfigured = true;

            return container.RefreshCore();
        }
    }

    /// <summary>
    /// Replaces all starting-item counts and calculates logic once.
    /// </summary>
    public static InstanceUpdateResult ReplaceStartingItemCounts(this InstanceContainer container, IReadOnlyDictionary<string, int> startingCounts)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            var Normalized = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var Pair in startingCounts)
            {
                if (!TryResolveItem(container, Pair.Key, out var ResolvedItemId))
                {
                    return ActionFailure($"The active world has no item '{Pair.Key}'.");
                }

                if (Pair.Value < 0)
                {
                    return ActionFailure($"'{container.Instance!.ItemPool[ResolvedItemId].GetName()}' cannot have a negative starting count.");
                }

                if (Pair.Value == 0)
                    Normalized.Remove(ResolvedItemId);
                else
                    Normalized[ResolvedItemId] = Pair.Value;
            }

            foreach (var Item in container.Instance!.ItemPool.Values)
                Item.AmountInStartingpool = Normalized.GetValueOrDefault(Item.ID);
            container.Instance.StartingItemsConfigured = true;
            return container.RefreshCore();
        }
    }

    public static InstanceUpdateResult ReplaceReceivedItems(this InstanceContainer container, string providerId, IEnumerable<TrackerItemReceiptReference> receipts)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            var Validation = NormalizeReceivedItems(container, providerId, receipts, out var Values);
            if (Validation is not null)
                return Validation;
            ApplyReceivedItems(container, providerId, Values);
            return container.RefreshCore();
        }
    }

    /// <summary>
    /// Applies a provider's location placements and receipts as one runtime
    /// transaction. Network clients can process a complete packet or Archipelago
    /// snapshot without solving once per item or notifying the UI for each item.
    /// </summary>
    public static InstanceUpdateResult ApplyNetworkBatch(this InstanceContainer container, IEnumerable<LocationTrackingChange> locations, string providerId, IEnumerable<TrackerItemReceiptReference> receipts)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            var Validation = NormalizeReceivedItems(container, providerId, receipts, out var NormalizedReceipts);
            if (Validation is not null)
                return Validation;
            var LocationResult = RecordLocationsCore(container, locations, refresh: false);
            if (!LocationResult.Success)
                return LocationResult;
            ApplyReceivedItems(container, providerId, NormalizedReceipts);
            return container.RefreshCore();
        }
    }

    /// <summary>
    /// Validates the complete entrance batch before applying it. Existing compiled
    /// destinations need only a refresh; topology changes compile once per batch.
    /// </summary>
    public static InstanceUpdateResult RecordEntrances(this InstanceContainer container, IEnumerable<EntranceTrackingChange> changes,
        bool checkEntrancePairs = false)
    {
        lock (container.SyncRoot)
        {
            container.EnsureLoaded();
            var Batch = changes.ToArray();
            if (Batch.Length == 0) return container.CurrentUpdate();
            if (Batch.Select(Change => Change.Entrance.ID).Distinct(StringComparer.Ordinal).Count() != Batch.Length)
                return ActionFailure("An entrance can only appear once in an atomic tracking batch.");

            var Normalized = new List<EntranceTrackingChange>(Batch.Length);
            foreach (var Change in Batch)
            {
                if (!container.Instance!.ExitPool.TryGetValue(Change.Entrance.ID, out var Entrance) || !Entrance.Active)
                    return ActionFailure($"The active world has no entrance '{Change.Entrance.ID}'.");

                var Destination = Entrance.IsUnrandomized() ? Entrance.OriginalDestination : Change.Destination ?? Entrance.Destination;
                if (Change.State != CheckState.Unchecked)
                {
                    if (Destination is null)
                        return ActionFailure($"Entrance '{Entrance.ID}' needs a destination before it can be {Change.State.ToString().ToLowerInvariant()}.");
                    if (Destination.Entrance is { } DestinationEntrance)
                    {
                        if (!container.World!.EntranceDestinations.TryGetValue(DestinationEntrance.ID, out Destination))
                            return ActionFailure($"The active world has no destination entrance '{DestinationEntrance.ID}'.");
                    }
                    else
                    {
                        var AreaID = Destination.Area.ID;
                        if (!container.World!.Areas.TryGetValue(AreaID, out var Area))
                            return ActionFailure($"The active world has no area '{AreaID}'.");
                        Destination = new EntranceRandoDestination(Area);
                    }
                }
                Normalized.Add(new EntranceTrackingChange(Entrance, Change.State) { Destination = Destination });
            }

            var Previous = container.CaptureSession();
            var RequiresRecompile = false;
            foreach (var Change in Normalized)
            {
                var Entrance = Change.Entrance;
                var WasChecked = Entrance.CheckState == CheckState.Checked;
                Entrance.CheckState = Change.State;
                if (Change.State == CheckState.Unchecked)
                {
                    Entrance.DestinationExit = null;
                    RequiresRecompile |= WasChecked &&
                        (!StringComparer.Ordinal.Equals(Entrance.Entrance.TargetAreaId, Entrance.DestinationArea?.ID) ||
                         Entrance.SpoilerDefinedDestinationExit is null);
                }
                else
                {
                    Entrance.DestinationExit = Change.Destination;
                    RequiresRecompile |= Change.State == CheckState.Checked &&
                        !StringComparer.Ordinal.Equals(Entrance.Entrance.TargetAreaId, Change.Destination!.Area.ID);
                }
            }

            var Update = RequiresRecompile
                ? container.RecompileCore(container.Pack!, container.Configuration!, container.ResolvedFacts)
                : container.RefreshCore();
            if (Update.Success && checkEntrancePairs)
            {
                var Pairs = GetEntrancePairsToUpdate(Normalized.Select(Change => container.Instance!.ExitPool[Change.Entrance.ID]));
                if (Pairs.Count > 0)
                {
                    var Result = container.RecordEntrances(Pairs.Select(Pair => new EntranceTrackingChange(Pair.Key,
                        Pair.Key.Available ? CheckState.Checked : CheckState.Marked)
                    { Destination = Pair.Value }));
                    if (!Result.Success)
                        container.RecompileCore(container.Pack!, container.Configuration!, container.ResolvedFacts,
                            Save: Previous);
                    return Result;
                }
            }
            if (Update.Success) return Update;
            container.RestoreSession(Previous);
            return ActionFailure("The entrance changes did not produce a valid tracker world.", Update);
        }
    }

    public static Dictionary<EntranceRandoExit, EntranceRandoDestination> GetEntrancePairsToUpdate(IEnumerable<EntranceRandoExit> Exits)
    {
        var Pairs = new Dictionary<EntranceRandoExit, EntranceRandoDestination>();
        foreach (var Exit in Exits)
        {
            if (Exit.CheckState != CheckState.Checked || !Exit.IsTrackable ||
                Exit.Destination?.Entrance?.ReverseEntranceId is not { } PairID ||
                Exit.Entrance.ReverseEntranceId is not { } DestinationID) continue;
            var Pair = Exit.GetParent().ExitPool.GetValueOrDefault(PairID);
            var Destination = Exit.GetParent().ExitPool.GetValueOrDefault(DestinationID)?.OriginalDestination;
            if (Pair is not { IsTrackable: true } || Destination is null || Pair.CheckState == CheckState.Checked) continue;
            if (Pair.Destination is { } Known && (Known.Area.ID != Destination.Area.ID ||
                Known.Entrance is not null && Known.Id != Destination.Id)) continue;
            if (Pair.CheckState == CheckState.Marked && !Pair.Available) continue;
            Pairs[Pair] = Destination;
        }
        return Pairs;
    }

    private static InstanceUpdateResult SetCheckableFlag(InstanceContainer Container, IEnumerable<string> IDs,
        Action<CheckableLocation> SetFlag)
    {
        lock (Container.SyncRoot)
        {
            Container.EnsureLoaded();
            var Locations = new List<CheckableLocation>();
            foreach (var ID in IDs.Where(ID => !string.IsNullOrWhiteSpace(ID)).Distinct(StringComparer.Ordinal))
            {
                var Location = Container.Instance.GetCheckableLocationByID(ID);
                if (Location is not { Active: true }) return ActionFailure($"The active world has no check '{ID}'.");
                Locations.Add(Location);
            }
            foreach (var Location in Locations) SetFlag(Location);
            return Container.CurrentUpdate();
        }
    }

    private static bool TryResolveItem(InstanceContainer container, string itemId, out string resolvedItemId)
    {
        resolvedItemId = itemId;
        if (container.Instance!.ItemPool.ContainsKey(itemId)) return true;
        while (container.World!.ItemAliases.TryGetValue(resolvedItemId, out var Target))
        {
            resolvedItemId = Target;
        }

        return container.Instance!.ItemPool.ContainsKey(resolvedItemId);
    }

    private static void SetManualPlacement(LocationObject Location, ItemObject? Item, TrackerPlayer? Recipient, FactProvenance Provenance)
    {
        Location.Randomizeditem.Item = Item;
        Location.Randomizeditem.OwningPlayer = Item is null ? null : Recipient;
        Location.Randomizeditem.IsEmpty = Item is null;
        Location.Randomizeditem.ItemSource = Provenance;
    }

    private static void ClearManualPlacement(LocationObject Location)
    {
        Location.Randomizeditem.Item = null;
        Location.Randomizeditem.OwningPlayer = null;
        Location.Randomizeditem.IsEmpty = false;
        Location.Randomizeditem.ItemSource = FactProvenance.Manual;
    }

    private static InstanceUpdateResult? NormalizePlacementObjects(InstanceContainer container, ref ItemObject? item, ref TrackerPlayer? recipient)
    {
        if (item is not null)
        {
            var SuppliedName = item.GetName();
            item = container.Instance.ResolveItem(item.Reference, container.World!);
            if (item is null)
                return ActionFailure($"The active world has no item matching '{SuppliedName}'.");
        }

        recipient = container.Instance.ResolvePlayer(recipient?.Reference);
        return null;
    }

    private static InstanceUpdateResult? NormalizeReceivedItems(InstanceContainer Container, string ProviderId, IEnumerable<TrackerItemReceiptReference> receipts, out TrackerItemReceipt[] Values)
    {
        Values = [];
        var References = receipts.ToArray();
        if (References.Any(Receipt => !StringComparer.Ordinal.Equals(Receipt.ProviderId, ProviderId)))
            return ActionFailure("Every synchronized receipt must belong to the requested provider.");
        if (References.Any(Receipt => Receipt.SourceLocation is not null &&
            !StringComparer.Ordinal.Equals(Receipt.SourceLocation.ProviderId, ProviderId)))
            return ActionFailure("Every receipt source location must belong to the requested provider.");

        Values = References.Select(Reference =>
        {
            var Item = Container.Instance.ResolveNetworkItem(Reference.Item, Container.World!);
            Item ??= Container.Instance.ResolveItem(Reference.Item, Container.World!);
            var Sender = Container.Instance.ResolvePlayer(Reference.Sender);
            var Source = Container.Instance.ResolveExternalLocation(Reference.SourceLocation, Sender);
            return new TrackerItemReceipt(Reference, Item, Sender, Source);
        }).ToArray();
        return null;
    }

    private static void ApplyReceivedItems(InstanceContainer Container, string ProviderId, IEnumerable<TrackerItemReceipt> Values)
    {
        var ReceivedItems = Container.Instance!.ReceivedItems;
        foreach (var Key in ReceivedItems.Where(Pair => StringComparer.Ordinal.Equals(Pair.Value.Reference.ProviderId, ProviderId))
                     .Select(Pair => Pair.Key).ToArray())
            ReceivedItems.Remove(Key);
        foreach (var Receipt in Values.Where(Receipt => Receipt.Amount > 0))
            ReceivedItems[Receipt.Reference.CatalogKey] = Receipt;
    }

    private static InstanceUpdateResult? ValidateLocationPlacement(LocationObject location, ItemObject? item)
    {
        if (location.CanContainItem(item))
            return null;
        return ActionFailure($"'{item!.GetName()}' cannot be placed at '{location.GetName()}'.");
    }

    private static void SetLocationStateCore(LocationObject Location, CheckState State, bool ClearManualAssignment = true)
    {
        Location.CheckState = State;
        if (State == CheckState.Unchecked && ClearManualAssignment) ClearManualPlacement(Location);
    }

    private static InstanceUpdateResult ActionFailure(string message, InstanceUpdateResult? update = null) => new()
    {
        Success = false,
        ErrorMessage = message,
        Diagnostics = update?.Diagnostics ?? [],
    };
}
