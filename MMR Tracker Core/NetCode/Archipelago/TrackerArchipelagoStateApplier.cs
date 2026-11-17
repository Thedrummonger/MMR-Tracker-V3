using MMR_Tracker_Core;
using MMR_Tracker_Core.TrackerObjects;
using System.Globalization;

namespace MMR_Tracker_Core.NetCode;

/// <summary>
/// Projects one complete Archipelago client snapshot into a tracker runtime. The
/// game adapter owns slot-data interpretation; this class owns the provider rules
/// shared by every game: local source locations become checked placements, received
/// remote items become receipts, and all packet data is committed in bulk.
/// </summary>
public static class TrackerArchipelagoStateApplier
{
    public static InstanceUpdateResult Apply(
        InstanceContainer runtime,
        TrackerArchipelagoSnapshot snapshot,
        string? sessionId = null)
    {
        if (runtime.World is null)
            return new InstanceUpdateResult { ErrorMessage = "No tracker world is loaded." };

        var providerId = TrackerArchipelagoProtocol.ProviderId;
        var stableSessionId = string.IsNullOrWhiteSpace(sessionId)
            ? (!string.IsNullOrWhiteSpace(snapshot.Seed)
                ? snapshot.Seed
                : $"{snapshot.GameName}:{snapshot.Team}:{snapshot.LocalPlayer}")
            : sessionId.Trim();
        var localSlot = snapshot.LocalPlayer.ToString(CultureInfo.InvariantCulture);
        var players = new Dictionary<int, TrackerPlayer>();
        foreach (var player in snapshot.Players)
        {
            var reference = new TrackerPlayerReference
            {
                ProviderId = providerId,
                SessionId = stableSessionId,
                PlayerId = player.Slot.ToString(CultureInfo.InvariantCulture),
                Name = FirstNonEmpty(player.Alias, player.Name, $"Player {player.Slot}"),
                GameId = player.Game,
                IsLocal = player.Slot == snapshot.LocalPlayer,
            };
            players[player.Slot] = runtime.RegisterPlayer(reference);
        }

        if (!players.TryGetValue(snapshot.LocalPlayer, out var localPlayer))
        {
            localPlayer = runtime.RegisterPlayer(new TrackerPlayerReference
            {
                ProviderId = providerId,
                SessionId = stableSessionId,
                PlayerId = localSlot,
                Name = $"Player {snapshot.LocalPlayer}",
                GameId = snapshot.GameName,
                IsLocal = true,
            });
            players[snapshot.LocalPlayer] = localPlayer;
        }

        var changes = new Dictionary<string, LocationTrackingChange>(StringComparer.Ordinal);
        var receipts = new List<TrackerItemReceiptReference>();
        var checkedNetworkLocations = snapshot.CheckedLocations
            .Concat(snapshot.ReceivedItems.Where(x => x.Player == snapshot.LocalPlayer && x.LocationId >= 0)
                .Select(x => x.LocationId))
            .ToHashSet();
        var hintedLocations = snapshot.Hints
            .Where(x => x.FindingPlayer == snapshot.LocalPlayer && !x.Found)
            .Select(x => x.LocationId).ToHashSet();

        // Seed placements are imported by the game. This batch changes progress.
        var scoutedLocationIds = snapshot.ScoutedLocations
            .Select(x => x.LocationId)
            .ToHashSet();
        var placements = snapshot.ScoutedLocations
            .Where(x => checkedNetworkLocations.Contains(x.LocationId) || hintedLocations.Contains(x.LocationId))
            .Concat(snapshot.Hints
                .Where(x => x.FindingPlayer == snapshot.LocalPlayer && !x.Found)
                .Where(x => !scoutedLocationIds.Contains(x.LocationId))
                .Select(ToItem));
        foreach (var placement in placements)
        {
            var location = ResolveLocalLocation(runtime, placement.LocationId);
            if (location is null || !location.Active || location.IsUnrandomized()) continue;

            var recipient = EnsurePlayer(placement.Player, placement.ItemGame);
            changes[location.ID] = new LocationTrackingChange(
                location,
                checkedNetworkLocations.Contains(placement.LocationId) || location.CheckState == CheckState.Checked
                    ? CheckState.Checked
                    : CheckState.Marked)
            {
                HasPlacementAssignment = true,
                Item = ResolveItem(placement, location),
                Recipient = recipient,
                Provenance = FactProvenance.NetworkSlotData,
            };
        }

        foreach (var (item, index) in snapshot.ReceivedItems.Select((value, index) => (value, index)))
        {
            // Local-source items are counted on their checks, not as receipts.
            if (item.Player == snapshot.LocalPlayer && item.LocationId >= 0) continue;

            var sender = EnsurePlayer(item.Player, item.LocationGame);
            var source = CreateSourceLocation(snapshot, stableSessionId, item, sender);
            receipts.Add(new TrackerItemReceiptReference
            {
                ProviderId = providerId,
                ReceiptId = CreateReceiptId(item, index),
                Item = ResolveItem(item).Reference,
                Sender = sender.Reference,
                SourceLocation = source,
                Amount = 1,
            });
        }

        foreach (var locationId in checkedNetworkLocations)
        {
            AddCheckedLocation(ResolveLocalLocation(runtime, locationId), locationId);
        }

        void AddCheckedLocation(LocationObject? location, long networkLocationId)
        {
            if (location is null || !location.Active || location.IsUnrandomized() ||
                changes.ContainsKey(location.ID)) return;

            if (location.HasItem())
            {
                changes[location.ID] = new LocationTrackingChange(
                    location,
                    CheckState.Checked)
                {
                    HasPlacementAssignment = false,
                    Provenance = FactProvenance.NetworkSlotData,
                };
                return;
            }

            var placeholder = runtime.RegisterAdHocItem(TrackerItemReference.AdHoc(
                providerId,
                $"checked:{networkLocationId.ToString(CultureInfo.InvariantCulture)}",
                "Archipelago Item",
                runtime.World!.GameId,
                new[] { "item" }.Concat(location.ValidItemTypes).Distinct(StringComparer.Ordinal)));
            changes[location.ID] = new LocationTrackingChange(
                location,
                CheckState.Checked)
            {
                HasPlacementAssignment = true,
                Item = placeholder,
                Recipient = localPlayer,
                Provenance = FactProvenance.NetworkSlotData,
            };
        }

        var mutation = runtime.ApplyNetworkBatch(changes.Values, providerId, receipts);
        return !mutation.Success && mutation.ErrorMessage is null
            ? mutation with { ErrorMessage = "Could not apply Archipelago state." }
            : mutation;

        TrackerPlayer EnsurePlayer(int slot, string game)
        {
            if (players.TryGetValue(slot, out var existing)) return existing;
            var created = runtime.RegisterPlayer(new TrackerPlayerReference
            {
                ProviderId = providerId,
                SessionId = stableSessionId,
                PlayerId = slot.ToString(CultureInfo.InvariantCulture),
                Name = slot == 0 ? "Server" : $"Player {slot}",
                GameId = game,
                IsLocal = slot == snapshot.LocalPlayer,
            });
            players[slot] = created;
            return created;
        }

        ItemObject ResolveItem(TrackerArchipelagoItem item, LocationObject? location = null)
        {
            var sameGame = string.IsNullOrWhiteSpace(item.ItemGame) ||
                StringComparer.OrdinalIgnoreCase.Equals(item.ItemGame, snapshot.GameName);
            var itemId = item.ItemId.ToString(CultureInfo.InvariantCulture);
            var itemName = FirstNonEmpty(item.ItemDisplayName, item.ItemName, $"Archipelago Item {item.ItemId}");
            var itemReference = sameGame
                ? TrackerItemReference.External(
                    providerId,
                    runtime.World!.GameId,
                    itemId,
                    itemName,
                    ["item"],
                    [itemId])
                : TrackerItemReference.AdHoc(providerId, itemId, itemName, item.ItemGame, ["item"]);
            var resolved = sameGame
                ? runtime.Instance.ResolveNetworkItem(itemReference, runtime.World!)
                : runtime.RegisterAdHocItem(itemReference);
            resolved ??= runtime.RegisterExternalItem(itemReference);
            if (resolved is ExternalItem && location is not null && location.ValidItemTypes.Count > 0 &&
                !location.ValidItemTypes.Overlaps(resolved.Tags))
            {
                resolved = runtime.RegisterExternalItem(itemReference with
                {
                    Tags = new[] { "item" }.Concat(location.ValidItemTypes).Distinct(StringComparer.Ordinal).ToArray(),
                });
            }
            return resolved;
        }
    }

    private static LocationObject? ResolveLocalLocation(InstanceContainer runtime, long locationId)
    {
        var id = locationId.ToString(CultureInfo.InvariantCulture);
        // Keep location resolution in InstanceContainer. The old tracker used one
        // canonical lookup entry when a game exposed duplicate network IDs; a
        // strict "exactly one" check silently discarded all of those AP events.
        return runtime.ResolveNetworkLocation(null, [id]);
    }

    private static TrackerArchipelagoItem ToItem(TrackerArchipelagoHint hint) => new()
    {
        ItemId = hint.ItemId,
        LocationId = hint.LocationId,
        Player = hint.ReceivingPlayer,
        ItemName = hint.ItemName,
        ItemDisplayName = hint.ItemName,
        LocationName = hint.LocationName,
        LocationDisplayName = hint.LocationName,
        ItemGame = hint.ItemGame,
        LocationGame = hint.LocationGame,
    };

    private static ExternalLocationReference? CreateSourceLocation(
        TrackerArchipelagoSnapshot snapshot,
        string sessionId,
        TrackerArchipelagoItem item,
        TrackerPlayer owner)
    {
        if (item.Player == 0 || item.LocationId < 0 || string.IsNullOrWhiteSpace(item.LocationName)) return null;
        var id = item.LocationId.ToString(CultureInfo.InvariantCulture);
        return new ExternalLocationReference
        {
            ProviderId = TrackerArchipelagoProtocol.ProviderId,
            SessionId = sessionId,
            WorldId = FirstNonEmpty(item.LocationGame, item.ItemGame, snapshot.GameName),
            PlayerId = owner.PlayerId,
            LocationId = id,
            Name = item.LocationName,
            GameId = FirstNonEmpty(item.LocationGame, item.ItemGame, snapshot.GameName),
            NetworkIds = [id],
        };
    }

    private static string CreateReceiptId(TrackerArchipelagoItem item, int index) =>
        $"item:{index.ToString(CultureInfo.InvariantCulture)}:{item.LocationId.ToString(CultureInfo.InvariantCulture)}:{item.ItemId.ToString(CultureInfo.InvariantCulture)}:{item.Player.ToString(CultureInfo.InvariantCulture)}";

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? string.Empty;
}
