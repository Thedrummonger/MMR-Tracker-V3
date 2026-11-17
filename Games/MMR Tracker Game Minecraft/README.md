# Minecraft (NeoForge Archipelago)

Load `Logic Packs/Minecraft.logicpack.json`, then connect through the existing
Archipelago network module using your room address and Minecraft slot name.
The game name is `Minecraft`. No separate spoiler file is needed.

This pack targets the `minecraft.apworld` supplied with
[NeoForgeAP v2.2.1](https://github.com/qixils/NeoForgeAP/releases/tag/v2.2.1).
That release contains APWorld version 2.2.0, with 138 advancement checks and
54 item types. The Minecraft mod, Archipelago server, and tracker remain
separate applications.

## What comes from the room

`MinecraftGameAdapter` imports logic settings and structure destinations from
slot data. Scouted item placements use the usual spoiler import fields;
importing them does not check their locations. Core's Archipelago module handles
checked advancements, hints, and received items in batches.

Local items belong to their source checks. Remote items retain their sender and
source location. Server grants remain received items, including grants made
after play has started. The slot's `starting_items` list describes vanilla
Minecraft stacks, not Archipelago recipe unlocks; it is not imported as tracker
starting items.

Hard, unreasonable, and postgame exclusions are imported as Forced Junk using
the APWorld's category lists and slot settings. These checks remain in the world
but are hidden from the normal location list. If AP reports one checked, it is
recorded and counted normally. Changing a logic option does not change pool
modes; offline pool changes belong in Item Pool Options.

## Structures and the goal

The five shuffled structure connections use the native entrance tracker. Slot
data supplies their destinations; the player still checks each entrance when
they discover it. Compass requirements apply to the destination structure.
Village logic also accounts for the dimension containing its entrance.

The goal requires the configured number of **checked** advancements, the required
Dragon Egg Shards, and access to defeat the selected bosses. Reachable or hinted
advancements do not count as completed. As with other tracker goals, being
winnable is not a report that the game has sent its completion status.

## Regenerating the pack

From the repository root, with Python 3 installed:

```powershell
py -3 "Games/MMR Tracker Game Minecraft/Tools/export_logic_pack.py" "GameSources/NeoForgeAP/minecraft.apworld"
```

The exporter reads the release archive directly. It translates the APWorld's
rules into native expressions and keeps shared rule helpers as pack symbols.
No Archipelago installation or Python packages are needed for export, and
Python is not needed to run the tracker.

Game-specific translation stays in this project. The exporter uses Core's JSON
builders, and the adapter uses `SeedImportBuilder` and the existing connection
callback. Core's extension build target distributes the game DLL to frontends.
