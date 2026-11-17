using MMR_Tracker_Core;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Game_OOTMM.NetCode;

// INFO_ITEM contains the awarded GI, after the game resolves progressive upgrades.
internal static class OotmmClientItems
{
    public static ItemObject? Resolve(InstanceContainer runtime, string id, LocationObject location)
    {
        if (!id.StartsWith("OOT_", StringComparison.Ordinal) && !id.StartsWith("MM_", StringComparison.Ordinal))
            return runtime.Instance!.ItemPool.GetValueOrDefault(id);
        var game = id.StartsWith("OOT_", StringComparison.Ordinal) ? "OOT" : "MM";
        var suffix = id[(game.Length + 1)..];
        var gameOption = game == "OOT" ? "Oot" : "Mm";
        bool Enabled(string name) => runtime.World!.Configuration.Values.GetValueOrDefault(name) is BooleanOptionValue { Value: true };
        string? Choice(string name) => (runtime.World!.Configuration.Values.GetValueOrDefault(name) as ChoiceOptionValue)?.Value;

        if (suffix == "SHIELD_MIRROR" && Choice("progressiveShields" + gameOption) is null ||
            game == "MM" && suffix == "GREAT_FAIRY_SWORD" && Choice("progressiveGFS") is null)
            return null;

        suffix = suffix switch
        {
            "LONGSHOT" or "HOOKSHOT_SHORT" => "HOOKSHOT",
            "OCARINA_TIME" or "OCARINA_OF_TIME" or "OCARINA_FAIRY" => "OCARINA",
            "QUIVER2" or "QUIVER3" => "BOW",
            "BULLET_BAG" or "BULLET_BAG2" or "BULLET_BAG3" => "SLINGSHOT",
            "BOMB_BAG2" or "BOMB_BAG3" => "BOMB_BAG",
            "GORON_BRACELET" or "SILVER_GAUNTLETS" or "GOLDEN_GAUNTLETS" => "STRENGTH",
            "SCALE_BRONZE" or "SCALE_SILVER" or "SCALE_GOLDEN" => "SCALE",
            "WALLET2" or "WALLET3" or "WALLET4" or "WALLET5" => "WALLET",
            "MAGIC_UPGRADE2" => "MAGIC_UPGRADE",
            "NUT_UPGRADE2" or "NUT_UPGRADE3" => "NUT_UPGRADE",
            "STICK_UPGRADE2" or "STICK_UPGRADE3" => "STICK_UPGRADE",
            "BOMBCHU_BAG2" or "BOMBCHU_BAG3" => "BOMBCHU_BAG",
            "BOMBCHU_BAG_FIRST_1" => "BOMBCHU",
            "BOMBCHU_BAG_FIRST_5" => "BOMBCHU_5",
            "BOMBCHU_BAG_FIRST_10" => "BOMBCHU_10",
            "BOMBCHU_BAG_FIRST_20" => "BOMBCHU_20",
            "TC_SMALL_KEY" => "SMALL_KEY_TCG",
            "TC_RUPEE_GREEN" => "RUPEE_GREEN",
            "TC_RUPEE_BLUE" => "RUPEE_BLUE",
            "TC_RUPEE_RED" or "RUPEE_RED_10" => "RUPEE_RED",
            "TC_RUPEE_PURPLE" => "RUPEE_PURPLE",
            "TC_HEART_PIECE" => "HEART_PIECE",
            "HEART_CONTAINER2" => "HEART_CONTAINER",
            "UNUSED_ICE_TRAP" => "TRAP_ICE",
            "PROGRESSIVE_SHIELD_DEKU" or "PROGRESSIVE_SHIELD_HYLIAN" or "PROGRESSIVE_SHIELD_HERO" => "SHIELD",
            "SHIELD_MIRROR" when Choice("progressiveShields" + gameOption) == "progressive" => "SHIELD",
            "SWORD_KOKIRI" or "SWORD_RAZOR" or "SWORD_GILDED" when game == "MM" => "SWORD",
            "SWORD_RAZOR" or "SWORD_GILDED" when game == "OOT" => "SWORD_KOKIRI",
            "SWORD_KOKIRI" or "SWORD_MASTER" or "SWORD_KNIFE" or "SWORD_BIGGORON"
                when game == "OOT" && Choice("progressiveSwordsOot") == "progressive" => "SWORD",
            "SWORD_KNIFE" or "SWORD_BIGGORON" when game == "OOT" && Choice("progressiveSwordsOot") == "goron" => "SWORD_GORON",
            "GREAT_FAIRY_SWORD" when game == "MM" && Choice("progressiveGFS") == "progressive" => "SWORD",
            "SONG_GORON" when Choice("progressiveGoronLullaby" + gameOption) == "progressive" => "SONG_GORON_HALF",
            "CLOCK1" or "CLOCK2" or "CLOCK3" or "CLOCK4" or "CLOCK5" or "CLOCK6"
                when Choice("progressiveClocks") is "ascending" or "descending" => "CLOCK",
            _ => suffix,
        };

        if (suffix is "SMALL_KEY" or "BOSS_KEY" or "KEY_RING" or "MAP" or "COMPASS" or "STRAY_FAIRY")
        {
            var dungeon = location.Tags.FirstOrDefault(tag => tag.StartsWith("dungeon:", StringComparison.Ordinal))?[8..];
            if (dungeon == "IST") dungeon = "ST";
            if (dungeon is null && location.ID.StartsWith("OOT Gerudo Fortress", StringComparison.Ordinal)) dungeon = "GF";
            if (dungeon is null && location.ID.StartsWith("OOT Treasure Chest Game", StringComparison.Ordinal)) dungeon = "TCG";
            if (dungeon is null && suffix == "STRAY_FAIRY" && location.ID == "MM Clock Town Stray Fairy") dungeon = "TOWN";
            if (dungeon is null) return null;
            suffix += "_" + dungeon.ToUpperInvariant();
        }

        var sharedSuffix = suffix switch
        {
            "RUPEE_HUGE" => "RUPEE_GOLD",
            "SHIELD_HERO" => "SHIELD_HYLIAN",
            "NUTS_5_ALT" => "NUTS_5",
            _ => suffix,
        };
        var setting = SharedSetting(sharedSuffix);
        var shared = runtime.Instance!.ItemPool.GetValueOrDefault("SHARED_" + sharedSuffix);
        if (shared is not null && !sharedSuffix.StartsWith("TRIFORCE", StringComparison.Ordinal) &&
            !runtime.World!.Configuration.Values.ContainsKey(setting))
            return null;
        if (Enabled(setting) || sharedSuffix.StartsWith("TRIFORCE", StringComparison.Ordinal) ||
            sharedSuffix == "FAIRY_BIG" && Enabled("sharedHealth") && Enabled("sharedMagic"))
        {
            if (shared is not null) return shared;
        }
        return runtime.Instance!.ItemPool.GetValueOrDefault(game + "_" + suffix);
    }

    private static string SharedSetting(string suffix)
    {
        if (suffix.StartsWith("SOUL_", StringComparison.Ordinal))
        {
            var group = suffix.Split('_')[1];
            return "sharedSouls" + Capitalize(group);
        }
        if (suffix.StartsWith("SONG_NOTE_", StringComparison.Ordinal)) suffix = "SONG_" + suffix[10..];
        return suffix switch
        {
            "SWORD" => "sharedSwords",
            "BOW" or "ARROWS_5" or "ARROWS_10" or "ARROWS_30" or "ARROWS_40" => "sharedBows",
            "BOMB_BAG" or "BOMB" or "BOMBS_5" or "BOMBS_10" or "BOMBS_20" or "BOMBS_30" => "sharedBombBags",
            "BOMBCHU" or "BOMBCHU_5" or "BOMBCHU_10" or "BOMBCHU_20" or "BOMBCHU_BAG" => "sharedBombchu",
            "MAGIC_UPGRADE" or "MAGIC_JAR_SMALL" or "MAGIC_JAR_LARGE" => "sharedMagic",
            "ARROW_FIRE" => "sharedMagicArrowFire",
            "ARROW_ICE" => "sharedMagicArrowIce",
            "ARROW_LIGHT" => "sharedMagicArrowLight",
            "NUT" or "NUTS_5" or "NUTS_10" or "STICK" or "STICKS_5" or "STICKS_10" or "NUT_UPGRADE" or "STICK_UPGRADE" => "sharedNutsSticks",
            "WALLET" or "RUPEE_GREEN" or "RUPEE_BLUE" or "RUPEE_RED" or "RUPEE_PURPLE" or "RUPEE_SILVER" or "RUPEE_GOLD" or "RUPEE_RAINBOW" => "sharedWallets",
            "HEART_PIECE" or "HEART_CONTAINER" or "RECOVERY_HEART" or "DEFENSE_UPGRADE" => "sharedHealth",
            "SCALE" => "sharedScales",
            "SHIELD" or "SHIELD_DEKU" or "SHIELD_HYLIAN" or "SHIELD_MIRROR" => "sharedShields",
            "GREAT_FAIRY_SWORD" => "sharedGFS",
            "STONE_OF_AGONY" => "sharedStoneAgony",
            "SLINGSHOT" or "DEKU_SEEDS_5" or "DEKU_SEEDS_30" => "sharedSlingshot",
            "SONG_EMPTINESS" => "sharedSongElegy",
            "SONG_GORON_HALF" => "sharedSongGoron",
            "SONG_ZELDA" => "sharedSongZeldaLullaby",
            "SONG_SARIA" => "sharedSongSarias",
            "SONG_TP_FOREST" => "sharedSongMinuet",
            "SONG_TP_FIRE" => "sharedSongBolero",
            "SONG_TP_WATER" => "sharedSongSerenade",
            "SONG_TP_SPIRIT" => "sharedSongRequiem",
            "SONG_TP_SHADOW" => "sharedSongNocturne",
            "SONG_TP_LIGHT" => "sharedSongPrelude",
            "POTION_RED" or "POTION_GREEN" or "POTION_BLUE" or "FAIRY" or "MILK" or "CHATEAU" or "POE" or "BLUE_FIRE" or "BUGS" or "FISH" => "sharedBottles",
            _ when suffix.StartsWith("BOTTLE", StringComparison.Ordinal) => "sharedBottles",
            _ when suffix.StartsWith("OCARINA_BUTTON", StringComparison.Ordinal) => "sharedOcarinaButtons",
            _ => "shared" + string.Concat(suffix.Split('_').Select(Capitalize)),
        };
    }

    private static string Capitalize(string word) => word[0] + word[1..].ToLowerInvariant();
}
