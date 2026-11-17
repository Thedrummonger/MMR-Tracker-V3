# OoTRR integration

Supports [OoTRR 0.6.2](https://github.com/REALAZK/ootrr/releases/tag/v0.6.2),
source revision `a32352fa311dea8abdacf10f2db770ea1beb1dd7`.

Build the tracker normally, select **Ocarina of Time Remake Randomizer**, and use
**Import Spoiler Log** / **Import spoiler** to open the generator's `.ootrr` file.
The ordinary pack and DLL discovery systems install the game in Windows Forms,
the CLI, and the browser frontend. No Python, randomizer executable, game dump,
or access to the game machine is needed to use the pack or import a seed.

The pack also works manually. Its initial item pool matches OoTRR's Default
preset; Default and Keysanity are available as tracker presets. Imported seed
data supplies the actual pool, logic settings, starting inventory, shop stock
and prices, and dungeon entrance mapping. Importing a seed does not collect
its rewards or confirm its randomized entrances. Check entrances normally to
discover their imported destinations.

Shop rows show only their price in the seed-fact summary, for example
`[Price: 120]`. Stock and bottle/bomb requirements remain available in the
check's fact editor and continue to control its logic.

## Implementation

The structure follows the existing OoTMM implementation: source expressions
become ordinary pack expressions; graph regions become areas; logical milestones
and `here()` / `at()` subrules become native events; age and time use path-state
dimensions. Core owns solving, inventory, checking, explanations, saving, and
undo. Shared seed-fact summary labels keep shop rows compact in each frontend.

`Tools/source_logic.py` translates the source expression language and rejects
unknown constructs. `Tools/export_logic_pack.py` assembles the source world,
including optional remake pickups, strict skulltula rules, potion-shop checks,
and seed-dependent shop requirements. There are 298 source item identities,
2,139 check definitions (including optional and vanilla checks), 342 source
regions, 64 independently configurable shop shelves, and 98 `here()` / `at()`
subrules. Shop stock uses ordinary one-check area overlays so each seed can
change its vanilla reward without a separate inventory system.

`OotrrGameAdapter` implements `ITrackerSpoilerImporter`. It reads version 1 seed
JSON, verifies the seed SHA-256 and settings-string checksum, decodes the native
base32/TLV settings using the bundled schema's wire defaults, and builds a
`SeedImportBuilder`. Unsupported generator versions, missing mappings, malformed
settings, and inconsistent shop/entrance tables fail before changing the tracker.
The settings mapping follows `Plan::logic` in the pinned source; it does not
apply inactive UI settings that this randomizer version ignores. Starting tiers,
removed boss keys, song grants, and the deterministic start reward are included.

The source's `LIKELY` / `GUESS` physical mappings and experimental gameplay
behavior remain upstream limitations. This pack follows the generator's logic;
it does not establish that every generated placement is obtainable in the game.
The source's Easy, Full shuffle, and Open world presets contain settings that
0.6.2 rejects during generation, so those presets are not advertised by the pack.

## Auto tracking

Open the network client and select **OoTRR API (Auto Tracker)**. Connect prompts
for the `.ootrr` seed when needed, imports it through the normal importer, and
continues connecting. Canceling the picker cancels the connection. An existing
matching import is reused; older tracker saves may request the seed once more.

Run the OoTRR 0.6.2 server on the game machine and configure its Tracker page to
watch the correct Longshot save folder and slot. Use its browser link as the
tracker's **Server address** (including `#token=...`), or enter the host, port
(normally 7878), and **API token** separately. **Save slot** is optional; leaving
it blank pins the slot active when connecting. The browser frontend connects
from the tracker server, so use an address reachable from that server.

For a game running on another computer, start OoTRR with `ootrr serve --lan`
and use that computer's numeric IP address. Longshot's Linux saves are under
`~/.local/share/longshot/save/`. The token is in OoTRR's startup link and changes
when its server restarts.

The connection loads the matching seed into OoTRR's Tracker when it has none
and enables all check kinds in its visibility filters. These configure the
upstream tracker; they do not write the game or its saves. A different loaded
seed is not replaced automatically: Connect requests its matching seed instead.

Long-poll events wake a full check/inventory snapshot immediately when the save
changes. Complete snapshots also reconcile missed events, reconnects, and save
rollbacks. A slot or seed switch pauses synchronization. Transient failures retry
automatically; a changed token needs a new connection. **Process incoming data
automatically** can be disabled to stage the latest snapshot until **Process data**.

Only confirmed checks collect their imported rewards. Weak evidence and
undetectable checks remain manual. Saved equipment, progressive tiers, bottles,
songs, medallions, tokens, and boss keys can supplement rewards whose source
cannot be detected; Core receipts subtract starting items and checked rewards
to prevent double counting. Current ammunition and unspent small keys cannot
establish lifetime acquisitions, so they are not imported as extra progression.
The source table maps 1,290 physical targets to this pack; support still depends
on upstream detection flags and its `LIKELY` / `GUESS` mappings.

This is saved-progress tracking. Unsaved pickups wait until the game saves.
OoTRR's API does not report entrance traversals or a complete seed document;
entrance discovery remains manual, and the `.ootrr` file supplies seed setup.
The extension uses `ITrackerConnectionModule` / `ITrackerConnectionSetup` and
the existing connection UI, import, batched progress, receipts, and history APIs
in Windows Forms, the CLI, and the browser frontend.

## Regeneration

Use Python 3.10+ and a checkout of the pinned source:

```powershell
py -3 "Games/MMR Tracker Game OOTRR/Tools/export_logic_pack.py" "path/to/ootrr"
```

The checked-in schema and baseline fixtures are sufficient. To refresh the
schema, its wire defaults, and supported native preset fixtures, supply the
official matching CLI (verify its release checksum before running it):

```powershell
py -3 "Games/MMR Tracker Game OOTRR/Tools/export_logic_pack.py" "path/to/ootrr" --ootrr "path/to/ootrr.exe"
```

Both commands accept Linux executable paths; use `python3` instead of `py -3`
there. The randomizer is used only as a maintainer tool and never builds a mod.
For the standard exporter menu, `OotrrPackExporter` compiles and writes the
bundled pack. It is also callable directly:

```text
dotnet "MMR Tracker Game OOTRR.dll" output.logicpack.json
```

Upstream data and translated semantics are attributed in
[OOTRR-NOTICE](Data/OOTRR-NOTICE) and distributed with
[OOTRR-LICENSE](Data/OOTRR-LICENSE). Both notices are embedded in the extension
DLL as well as included in this project's source/output.
