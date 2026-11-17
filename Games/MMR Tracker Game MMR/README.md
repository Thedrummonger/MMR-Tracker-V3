# Majora's Mask Randomizer

This module reads [MMR](https://github.com/ZoeyZolotova/mm-rando) logic files and
spoilers. `Logic Packs` contains the casual and glitched packs. Build a frontend
normally to install them and the game DLL; Core's existing extension build handles
the DLL. The game supports the tracker Co-op connection.

The catalogue and stock rules were exported from upstream commit
`0a2322ab36802c3ab2a0181434ab61c274622449`, logic-file version 31. The upstream
data and derived packs are covered by [MMR's GPLv3 license](Data/LICENSE).
You do not need the randomizer installed to use the tracker or convert a current
custom logic file.

## Item Pool setting strings

The Windows Forms Item Pool editor reads and writes MMR's hexadecimal location,
junk-location, and starting-item strings. Their bit positions come from MMR's
`AllLocations` and `CustomStartingItems` lists, not the order shown in the form.
Forced-junk checks remain in the randomized-location string. Repeated starting
items occupy separate slots; progressive upgrades share their inventory count.
Hints, entrances, and tracker-only checks are not changed by these strings.

## Convert a custom logic file

Run from the repository root:

```powershell
dotnet run --project "Games/MMR Tracker Game MMR" -- "MyLogic.json" "MyLogic.logicpack.json"
```

Open the resulting pack in any frontend. The converter also accepts a randomizer
configuration containing `GameplaySettings.Logic`. For an old randomizer logic
file, first open and save it in the current MMR Logic Editor.

The game module is also the command-line converter. From a distributed tracker's
folder, run it directly; no source checkout or SDK is needed:

```powershell
dotnet "MMR Tracker Game MMR.dll" "MyLogic.json" "MyLogic.logicpack.json"
```

On Windows you can also run `"MMR Tracker Game MMR.exe"` with the same arguments.
The module uses the tracker's .NET 8 runtime and its bundled catalogue. It remains
a normal game DLL when loaded by a frontend; loading it does not run the converter.

To regenerate the included packs:

```powershell
dotnet run --project "Games/MMR Tracker Game MMR" -- casual "Games/MMR Tracker Game MMR/Logic Packs/MMR-Casual.logicpack.json"
dotnet run --project "Games/MMR Tracker Game MMR" -- glitched "Games/MMR Tracker Game MMR/Logic Packs/MMR-Glitched.logicpack.json"
```

Custom fake entries become events. Tricks use the tracker's trick list. Item
requirements become inventory requirements; repeated interchangeable copies become
counts. `RequiredItems` are AND terms, while each `ConditionalItems` row is an
alternative AND group. An empty requirement list imposes no requirement.

For example, this custom entry means that either kind of spring water must be
available during the second day/night:

```json
{
  "Id": "My water route",
  "RequiredItems": [],
  "ConditionalItems": [["BottleCatchSpringWater"], ["BottleCatchHotSpringWater"]],
  "TimeAvailable": "Day2, Night2",
  "TimeNeeded": "None",
  "TimeSetup": "None",
  "IsTrick": false
}
```

MMR's six day/night windows become one pack state dimension. `TimeSetup` takes
precedence over `TimeAvailable`, as in MMR's playthrough calculation. `TimeNeeded`
is a generation-time placement constraint, not an additional runtime requirement.
Temporary items retain their source's time. Checked permanent items do not, but
unrandomized rewards still retain the time in which their source works.
Repeating the same item ID in one requirement does not require another copy;
different source IDs for equal-name items do count as separate copies.

Setting expressions support boolean settings, `!`, `&&`, `||`, parentheses,
comparisons with boolean/number/enum values, enum `HasFlag`, and
`settings.CustomItemList.Contains(Item.X)`. For example:

```csharp
settings.ProgressiveUpgrades && settings.RequiredBossRemains <= 3
settings.SmallKeyMode.HasFlag(SmallKeyMode.DoorsOpen)
!settings.CustomItemList.Contains(Item.ItemGreatBayBossKey)
```

The converter reports unsupported expression syntax rather than executing C#
from the file. Entrance-mode expressions read the native entrance pool, not a
separate randomization option.

## Import a seed

Choose the pack that matches the seed's logic, then import its text or JSON
spoiler. Import sets logic options, tricks, pools, starting inventory, placements,
entrance destinations, prices, Gibdo requirements, and hint text. It does not
check locations or confirm entrances for you.

MMR renames locations when their parent entrance moves. The importer resolves
those names back to the destination's stable check IDs. Unlisted vanilla rewards
come from the pack's original-item data. Removed rewards and Blitz/disabled-logic
checks are handled during import. Bottle catches are kept as usable logic sources
even if MMR labels them junk.

### Grotto-shuffled seeds

Import the web generator's downloaded JSON directly. MMR calls several different
interiors `Generic Grotto` or `Cow Grotto`, without identifying the original copy.
The importer assigns each one an unused interior of the same type, preferring a
matching randomized check pool. It then matches the spoiler's source-named checks
to that interior. For example, `Termina Field Upper Rock Grotto Chest` gets its
listed reward behind the Upper Rock entrance, whichever generic interior represents it.

The hidden original identity can differ. Omitted vanilla rewards use the selected
interior's original items, and custom rules tied to a particular original copy
cannot be distinguished from these names alone. Listed rewards still follow the
entrance named in the spoiler.

Standard rewards and Notebook rewards sometimes share a spoiler location name.
The importer uses the seed's item pool to select the active checks and distributes
the listed rewards between them. Without location IDs, the log does not say which
of two rewards belongs to which check. JSON keeps both rewards; text logs can
collapse them into one row, in which case the importer repeats the listed reward,
as the old tracker did. Prefer JSON for seeds with randomized Notebook entries.

Same-named Notebook checks are labelled `(Notebook)` in the tracker. Meeting-person entries
require the Notebook; quest-completion entries such as saving the Old Lady and
receiving the room key do not. This follows MMR's logic and item-grant code.

## Entrances and seed-specific rules

All entrance assignments use native tracker entrances. A shuffled boss has this
shape:

```text
Source temple -> assigned boss warp pad -> actual boss room
```

The pad-to-room step requires the destination boss's Remains when using the warp.
The normal boss-door route carries its source temple's access requirements through
the same assignment. Defeating the boss returns through the paired boss entrance,
then through the paired dungeon return. The cleared region therefore follows both
shuffles. Merely reaching a pad does not clear a dungeon.

The exporter also lowers MMR's generation-time logic changes: progressive upgrades,
open key doors, fairy modes, free hints, ammo requirements, variable egg/remain
counts, prices, Gibdo requests, and victory conditions. Seven unrandomized tracker
checks represent the separate Zora egg sources so the existing counted-item and
state-reference expressions can handle the requested egg count.

Custom Moon Access and Zora Egg All rules are kept when their counts are four
and seven respectively. Lower counts apply the same replacement as the randomizer.
Free hints, Direct to Credits, and similar edits affect the direct requirements
that MMR changes; they do not erase custom conditional branches. Removed dungeon
fairies also satisfy the Fairies victory condition in Chests Only mode.

Placement-time edits are separate. In particular, MMR's Song of Time moon/roof
escape restrictions are added after it captures the logic used by its tracker.
They constrain generation, not the exported access rules. The same is true of
`TimeNeeded` propagation and the fake trade/bottle placement requirements removed
by MMR's `ItemLogic` constructor.

Options only change logic. Pool changes and starting inventory belong to the Item
Pool editor; a spoiler import initializes them from that seed. Editing an option
afterward does not silently change a check's randomization status.

### Custom boss-dependent requirements

MMR's boss shuffle rewrites every Remains dependency, including custom rules
outside the boss approach. For example, with Goht behind Woodfall's boss entrance,
a custom rule requiring `RemainsOdolwa` becomes a requirement for `RemainsGoht`.
The exporter handles this with the tracker's `entranceDestination` condition and
ordinary item requirements. Standalone `OtherKill` references likewise select the
actual destination boss's defeat rule, retaining its time requirements. These
lookups use the native checked entrance assignment; merely importing a spoiler
does not confirm the destination. Vanilla entrances need no confirmation.

The physical boss pad always asks for its actual boss's Remains. Item names,
starting inventory, spoiler rewards, and total Remains counts retain their actual
identities. Only the MMR logic dependencies that generation remaps use the lookup.

## Presets

The Casual pack includes the 10 presets in MMR's
[web generator collection](https://github.com/ZoeyZolotova/mm-rando/blob/master/MMR.Web.Config/presets_default.json).
They appear in Logic options and apply their options, tricks, pools, and starting
items after confirmation. Checks and existing spoiler assignments are preserved;
the application can be undone. These source presets specify Casual logic, so they
are not included in the Glitched pack.

`MmrPresets.cs` feeds their settings through the same `ApplySettings` reader as
spoiler imports. `Data/presets.json` contains the upstream settings; `Tools/ReadSource.ps1`
refreshes it along with the catalogue and stock logic files. Random starting
items and Blitz's generated remains/dungeon junking still require a spoiler or
manual correction in Item Pool. A preset alone cannot determine those outcomes.

## Code map

- `Exporting/MmrSource.cs`: upstream catalogue and logic-file records.
- `Exporting/MmrSettingExpressions.cs`: setting-expression translation.
- `Exporting/MmrLogicTranslation.cs`: MMR requirements and generation adjustments.
- `Exporting/MmrPackBuilder.cs`: native checks, events, entrances, states, defaults.
- `MmrSpoilerDocument.cs`: text/JSON parsing.
- `MmrGameAdapter.cs`: seed import and pool inference using the existing solver.
- `Program.cs`: command-line entry point for the game module.
- `Tools/ReadSource.ps1`: developer-only upstream data refresh.

`Tools/ReadSource.ps1` is only needed when updating the bundled catalogue to a new
upstream randomizer revision, not when converting a user's custom logic. Build
that upstream checkout first, then run with PowerShell 7.4 or newer:

```powershell
pwsh -File "Games/MMR Tracker Game MMR/Tools/ReadSource.ps1"
```

Its default source path is `GameSources/mm-rando`; `-Source ...` selects another
built checkout and `-Output ...` selects the catalogue output file. The script
runs `ReadSource.csx` against that checkout's assemblies to read item/settings
attributes, prices, Gibdo metadata, stock logic, and presets. Rebuild the game
module and regenerate both packs afterward.
