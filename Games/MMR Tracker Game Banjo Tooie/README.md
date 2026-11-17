# Banjo-Tooie logic pack

This project contains the tracker integration for the Banjo-Tooie Archipelago
world. `Logic Packs/BanjoTooie.logicpack.json` is self-contained at runtime.

The pack exposes only Archipelago settings used by access-rule calculation or
core-supported item transformation behavior. Check and entrance pool membership
is configured separately in the Item Pool Options form; item-pool composition,
filler settings, and fixed placements are intentionally omitted from the logic
settings.
Archipelago's custom world-cost list fills the nine world-cost facts.

Settings describe how the seed was configured. Random results produced from
those settings are represented separately in the tracker's resolved-seed-fact
editor. World and Jamjars cost facts start at their vanilla costs, and the game
adapter replaces them with values from Archipelago slot data. Jamjars costs are
actual note counts: a cost of 500 means 500 notes. Treble Clefs contribute 20 notes,
Bass Clefs 10, and five-note items 5. Starting attacks, eggs, and pre-opened silos arrive as
AP item receipts, alongside items received during play.
World and boss loading zones use paired entrances in the entrance tracker.
Importing a destination fills both directions without checking either one.
Boss entry requirements live on the receiving side of the graph, so manual
destination assignments use the same rules as imported assignments.

The tracker-only `Hag 1 Defeated` check defaults to unrandomized. Its fixed
`Kick Around` reward makes the HAG1 goal winnable when its access rules are met;
it does not depend on an item receipt from Archipelago.

Archipelago defaults `Randomize World Order` to off. In that mode Mayahem Temple
opens at one Jiggy, matching the randomizer. With the setting enabled, Jiggies
only reach the numbered world-unlock checks; those checks accept only typed
world-unlock items, and the corresponding item opens the world.

Archipelago source placements are exported only as original-item reference
data. They are not fixed, precollected, assigned, or checked by the logic pack.
The adapter imports AP placements as seed data without checking or marking them.
It imports pool modes separately from logic options; Core handles local checks and
remote receipts through its existing batched network updates.

Goal-specific Mumbo Token checks use the existing Item Pool Options system.
The default HAG1 goal leaves all 32 boss, minigame, and Jinjo-family token checks
as forced junk. The slot importer sets their pool modes from the seed's victory
condition, using the exported `pool-goal:` tags.
Changing a logic option does not change their pool modes; offline setup remains
under the player's control in Item Pool Options.

Regenerate the pack with the Python exporter, using `GameSources/Archipelago`
and its `.venv`, plus `GameSources/banjo_tooie.apworld`. The output goes to this
project's `Logic Packs` folder. Python and the Archipelago checkout are only
needed to build the pack.

To use another Archipelago checkout or APWorld archive, run the tool directly:

```powershell
& <Archipelago>/.venv/Scripts/python.exe Tools/export_logic_pack.py `
  <Archipelago> <path-to-banjo_tooie.apworld>
```

The exporter uses Archipelago itself to construct the world, then converts the
legacy Python access predicates to declarative tracker expressions. Banjo-Tooie
does not currently use Archipelago's serializable rule-builder API.

`Tools/export_logic_pack.py` uses the shared JSON construction helpers in
`MMR Tracker Core/Tools/logic_pack_builder.py`; its game-specific rule translation
remains here. `BanjoTooieGameAdapter` collects parsed slot data with Core's
`SeedImportBuilder`.
