# OOTMM integration

`Exporting/OOTMMExpressionParser.cs` translates OOTMM source expressions into
ordinary pack records through Core's `LogicBuilder`. `OOTMMCorePackBuilder.cs`
assembles the world and uses `StateBuilder` for age transitions, OoT time values,
and MM's ordered time expansion with per-slice continuation requirements.

`OotmmGameAdapter.cs` parses text spoilers into `SeedImportBuilder`. It supplies
configuration, resolved facts, location placements, entrance topology, starting
inventory, and independent pool settings. It does not implement another solver.

`OOTMMOptionCatalog.LogicSettings` selects the generator settings used by the
pack's access rules. Special-condition counts and item groups are added separately.
Some shuffle settings also change requirements (for example, removed keys open
doors), so those remain logic options. They do not change the tracker item pool;
placements and pool modes come from the spoiler importer or Item Pool editor.

`OotmmLogicPackExporter` implements the standard `ILogicPackExporter` interface.
Give its export request an OOTMM source directory/ZIP and an output pack filename.
The exporter reads item definitions from `packages/logic/src/items` and check
metadata from `data/checks/**/*.xml`.
The checked-in pack was regenerated from OoTMM master `10d3d03` (2026-09-23;
32.3 plus unreleased changes). Upstream has changed some entrance areas, so use
a fresh tracker with this pack rather than a save made against an older layout.

## Presets

Logic options includes the 11 presets from OoTMM's
[website preset collection](https://github.com/OoTMM/OoTMM/blob/master/packages/generator/lib/combo/presets.ts).
Applying one replaces logic options, tricks, item/entrance pools, and starting
items. Checks, assignments, received items, and existing spoiler data are kept.
The confirmation describes unresolved seed choices, and Undo restores the prior state.

A preset is not a generated seed. Random layouts keep the current logic selection;
random bottles, clocks, and pre-completed dungeon rewards need the actual spoiler
or manual correction. Both vanilla and alternate layout pools are exported, so
changing a layout does not accidentally turn its checks into vanilla items.

`Data/Presets.json` is embedded in the game DLL and copied into exported packs.
Ordinary pack builds and tracker use do not need Node. To refresh presets after
updating the OoTMM source, install Node 22 or newer and run from the repository root:

```powershell
npm ci --prefix "Games/MMR Tracker Game OOTMM/Tools"
node "Games/MMR Tracker Game OOTMM/Tools/export_presets.mjs" "GameSources/OoTMM"
```

Rebuild the game DLL and regenerate the pack with `OotmmLogicPackExporter` afterward. The tool
runs OoTMM's own `worldState` pool transforms without generating item placements
or a ROM. It reads tracker option IDs from the checked-in pack; when updating
those definitions too, export the updated pack before refreshing presets, then
rebuild and export once more to include the new preset data.

## Go client auto-tracking

Run the stock [OoTMM Go client](https://github.com/OoTMM/multiplayer/tree/master/client)
with your patch and game, then open the tracker's connection window and select
**OoTMM Go Client (Auto Tracker)**. Leave **Client ID** empty when one game is
connected and click **Connect**. If several clients are running, the connection
log lists their IDs; enter the one you want in **Client ID**.

The connection defaults to `127.0.0.1:39278`. **Server Address** and **Port** can
be changed before connecting. Both client discovery and the event subscription
use that address. This is the Go client's tracker API, not a multiplayer room
server. The stock Go daemon binds its API to loopback; using it from another
computer requires a tunnel or proxy that makes the API reachable there.

`NetCode/OotmmConnection.cs` is a normal `ITrackerConnectionModule`. It discovers
clients with `GET /clients` and listens to `/clients/{id}/events` over WebSocket.
It does not connect to the multiplayer server or write to the game. Core and the
frontends do not need any OoTMM-specific connection code.

- `INFO_ITEM` checks the named location. Existing spoiler items and recipients
  are preserved. Without a spoiler assignment, the reported item is assigned to
  the check when its identity can be determined from the reported award and logic
  options. Some awards do not distinguish shared items or progressive upgrades;
  those keep the reported name and need a manual assignment. The Go client does
  not supply the placement settings needed to distinguish them. Duplicate check
  events do not give extra items.
- Items belonging to someone else are shown as **Another player**, since the
  API supplies `self`, not the recipient's identity. They never enter your logic
  inventory. The module does not invent remote receipts from events without a
  source location.
- `INFO_ENTRANCE` records the reported `original` entrance's destination through
  the native entrance system. A newly observed shuffled entrance is made
  randomized. Respawns and age changes without `original` are ignored; reverse
  connections are not guessed.
- Updates arriving together are batched. Turn off **Auto Process Data** to
  stage events and apply them with **Process Data** instead. Manual tracking
  remains available.

Entrance events are wired up in the current upstream source, not just declared
in the API. OoTMM's [transition handler](https://github.com/OoTMM/OoTMM/blob/10d3d03/packages/generator/src/common/play.c)
calls `Multi_InfoEntrance` in both games; it sends while the game is connected
to the Go client. The [Go client handler](https://github.com/OoTMM/multiplayer/blob/87de409/client/internal/game/session.go)
forwards those packets to the daemon as `INFO_ENTRANCE`. This was verified from
source, not a live emulator session; older ROM patches or client builds may differ.

The [stock API](https://github.com/OoTMM/multiplayer/blob/87de409/client/internal/daemon/http.go)
has no history endpoint or initial replay. Connect before collecting checks;
checks missed while disconnected need manual correction. It also does not send
seed settings or the item pool. Import your spoiler, or configure those in the
existing forms before tracking. Unrandomized and forced-junk locations keep their
normal tracker behavior.

If an item cannot be identified from the event and current settings, its reported
name stays on the check as an external item and the log asks for a manual
assignment. It is not silently converted into a usable item or junk. Some
in-game awards have no location at all (such as a condition-granted boss key);
version 1 ignores those events rather than guessing which check earned them.
