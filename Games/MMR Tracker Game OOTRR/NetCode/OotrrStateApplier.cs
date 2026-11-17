using System.Text.Json;
using MMR_Tracker_Core;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Game_OOTRR.NetCode;

internal static class OotrrStateApplier
{
    public const string Provider = "ootrr.client";
    private sealed record Target(string Location, string How);
    private static readonly IReadOnlyDictionary<string, Target> Targets = OotrrData.Metadata.GetProperty("trackerTargets")
        .EnumerateObject().ToDictionary(p => p.Name,
            p => new Target(p.Value.GetProperty("location").GetString()!, p.Value.GetProperty("how").GetString()!), StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, CheckState> LocationStates(OotrrSnapshot snapshot)
    {
        var states = new Dictionary<string, CheckState>(StringComparer.Ordinal);
        foreach (var group in snapshot.State.GetProperty("locations").EnumerateObject()
                     .Where(p => Targets.ContainsKey(p.Name))
                     .GroupBy(p => Targets[p.Name].Location, StringComparer.Ordinal))
        {
            // A weak item flag cannot prove which of several rewards was taken.
            // Undetectable checks remain manual unless explicitly marked upstream.
            var detectable = group.Where(p => Targets[p.Name].How != "none" ||
                p.Value.TryGetProperty("by", out var by) && by.GetString() == "user" ||
                p.Value.TryGetProperty("at", out var at) && at.GetInt64() > 0).ToArray();
            if (detectable.Length == 0) continue;
            bool found = detectable.Any(p => p.Value.GetProperty("s").GetString() == "found");
            if (!found && detectable.Any(p => p.Value.GetProperty("s").GetString() == "weak")) continue;
            states[group.Key] = found ? CheckState.Checked : CheckState.Unchecked;
        }
        return states;
    }

    public static string? SeedFact(InstanceContainer runtime, string id) =>
        (runtime.CaptureSave().ResolvedFacts.Values.GetValueOrDefault(id)?.Value as ChoiceOptionValue)?.Value;

    public static InstanceUpdateResult Apply(InstanceContainer runtime, OotrrSnapshot snapshot, out bool changed)
    {
        changed = false;
        if (!StringComparer.OrdinalIgnoreCase.Equals(SeedFact(runtime, "ootrr:checksum"), snapshot.Checksum))
            return new() { ErrorMessage = "The tracker seed changed. Reconnect using the matching OoTRR seed." };
        var states = LocationStates(snapshot);
        var changes = new List<LocationTrackingChange>();
        foreach (var (id, state) in states)
        {
            var location = runtime.Instance.LocationPool.GetValueOrDefault(id);
            if (location is null || !location.Active || !location.IsRandomized() || location.CheckState == state) continue;
            // The validated seed supplies rewards. Do not guess a placement from
            // an inventory flag or overwrite a manually corrected reward.
            if (state == CheckState.Checked && !location.HasItem()) continue;
            changes.Add(new(location, state)
            {
                HasPlacementAssignment = state == CheckState.Checked && location.Randomizeditem.Item is not null,
                Item = location.Randomizeditem.Item, Recipient = location.Randomizeditem.OwningPlayer,
                Provenance = FactProvenance.NetworkSlotData,
            });
        }

        // Only supplement inventory not already supplied by starting items,
        // checked rewards, or other providers. Receipts are replaced, not added.
        // Current ammunition and unspent small keys are not lifetime acquisitions.
        var receipts = new List<TrackerItemReceiptReference>();
        var inventory = snapshot.Items.GetProperty("state");
        foreach (var (cell, itemId, offset, counted) in InventoryMappings)
        {
            if (!inventory.TryGetProperty(cell, out var value)) continue;
            var item = runtime.Instance.ItemPool.GetValueOrDefault(itemId);
            if (item is null) continue;
            var raw = value.GetProperty(counted ? "n" : "lv");
            if (raw.ValueKind != JsonValueKind.Number) continue;
            int observed = Math.Max(0, raw.GetInt32() - offset);
            int deficit = Math.Max(0, observed - PredictedCount(item));
            if (deficit == 0) continue;
            receipts.Add(new() { ProviderId = Provider, ReceiptId = itemId, Item = item.Reference, Amount = deficit });
        }
        if (inventory.TryGetProperty("bottle_1", out _))
        {
            int observed = Enumerable.Range(1, 5).Count(i => inventory.TryGetProperty("bottle_" + i, out var b) && b.GetProperty("lv").GetInt32() > 0);
            int existing = runtime.Instance.ItemPool.Values.Where(i => i.ID == "Bottle" || i.ID.StartsWith("Bottle with ", StringComparison.Ordinal)).Sum(PredictedCount);
            if (observed > existing && runtime.Instance.ItemPool.TryGetValue("Bottle", out var bottle))
                receipts.Add(new() { ProviderId = Provider, ReceiptId = "Bottle", Item = bottle.Reference, Amount = observed - existing });
        }

        int PredictedCount(ItemObject item)
        {
            int count = item.GetTotalUsable() - item.AquiredOnline.Where(r => r.Reference.ProviderId == Provider).Sum(r => r.Amount);
            foreach (var change in changes)
            {
                if (!change.Location.IsOwnedByLocalPlayer() || change.Location.GetItemAtCheck()?.LogicItem != item.LogicItem) continue;
                count += (change.State == CheckState.Checked ? 1 : 0) - (change.Location.CheckState == CheckState.Checked ? 1 : 0);
            }
            return count;
        }

        var existingReceipts = runtime.Instance.ReceivedItems.Values.Where(r => r.Reference.ProviderId == Provider)
            .ToDictionary(r => r.Reference.ReceiptId, r => (r.Item?.ID, r.Amount), StringComparer.Ordinal);
        changed = changes.Count > 0 || existingReceipts.Count != receipts.Count || receipts.Any(r =>
            !existingReceipts.TryGetValue(r.ReceiptId, out var current) || current != (r.Item.ItemId, r.Amount));
        return changed ? runtime.ApplyNetworkBatch(changes, Provider, receipts) : new() { Success = true };
    }

    private static readonly (string Cell, string Item, int Offset, bool Counted)[] InventoryMappings =
    [
        ("slingshot", "Slingshot", 0, false), ("boomerang", "Boomerang", 0, false),
        ("bombs", "Bomb Bag", 0, false), ("bow", "Bow", 0, false),
        ("fire_arrow", "Fire Arrows", 0, false), ("ice_arrow", "Ice Arrows", 0, false), ("light_arrow", "Light Arrows", 0, false),
        ("hookshot", "Progressive Hookshot", 0, false), ("hammer", "Megaton Hammer", 0, false), ("lens", "Lens of Truth", 0, false),
        ("ocarina", "Ocarina", 0, false), ("magic", "Magic Meter", 0, false),
        ("dins_fire", "Dins Fire", 0, false), ("farores_wind", "Farores Wind", 0, false), ("nayrus_love", "Nayrus Love", 0, false),
        ("kokiri_sword", "Kokiri Sword", 0, false), ("biggoron_sword", "Biggoron Sword", 1, false),
        ("deku_shield", "Deku Shield", 0, false), ("hylian_shield", "Hylian Shield", 0, false), ("mirror_shield", "Mirror Shield", 0, false),
        ("goron_tunic", "Goron Tunic", 0, false), ("zora_tunic", "Zora Tunic", 0, false),
        ("iron_boots", "Iron Boots", 0, false), ("hover_boots", "Hover Boots", 0, false),
        ("strength", "Progressive Strength Upgrade", 0, false), ("scale", "Progressive Scale", 0, false), ("wallet", "Progressive Wallet", 1, false),
        ("gerudo_card", "Gerudo Membership Card", 0, false), ("skulltulas", "Gold Skulltula Token", 0, true),
        ("zeldas_lullaby", "Zeldas Lullaby", 0, false), ("eponas_song", "Eponas Song", 0, false), ("sarias_song", "Sarias Song", 0, false),
        ("suns_song", "Suns Song", 0, false), ("song_of_time", "Song of Time", 0, false), ("song_of_storms", "Song of Storms", 0, false),
        ("minuet", "Minuet of Forest", 0, false), ("bolero", "Bolero of Fire", 0, false), ("serenade", "Serenade of Water", 0, false),
        ("requiem", "Requiem of Spirit", 0, false), ("nocturne", "Nocturne of Shadow", 0, false), ("prelude", "Prelude of Light", 0, false),
        ("kokiri_emerald", "Kokiri Emerald", 0, false), ("goron_ruby", "Goron Ruby", 0, false), ("zora_sapphire", "Zora Sapphire", 0, false),
        ("forest_medallion", "Forest Medallion", 0, false), ("fire_medallion", "Fire Medallion", 0, false), ("water_medallion", "Water Medallion", 0, false),
        ("shadow_medallion", "Shadow Medallion", 0, false), ("spirit_medallion", "Spirit Medallion", 0, false), ("light_medallion", "Light Medallion", 0, false),
        ("forest_boss_key", "Boss Key (Forest Temple)", 0, false), ("fire_boss_key", "Boss Key (Fire Temple)", 0, false),
        ("water_boss_key", "Boss Key (Water Temple)", 0, false), ("shadow_boss_key", "Boss Key (Shadow Temple)", 0, false),
        ("spirit_boss_key", "Boss Key (Spirit Temple)", 0, false), ("ganon_boss_key", "Boss Key (Ganons Castle)", 0, false),
    ];
}
