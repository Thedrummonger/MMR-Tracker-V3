using Avalonia.Controls;
using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;
using CheckState = MMR_Tracker_Core.TrackerObjects.CheckState;

namespace MMR_Tracker_Frontend;

public partial class MainInterface
{
    internal void BuildCoreContextMenu(ListBox list)
    {
        var selected = list.SelectedItems.Cast<object>().ToArray();
        var rows = selected.OfType<CoreLocationListEntry>().DistinctBy(x => x.Key).ToArray();
        var locations = rows.DistinctBy(x => x.Id).ToArray();
        var itemLocations = locations.Where(x => x.ItemLocation is not null).ToArray();
        var hints = locations.Where(x => x.IsHint).ToArray();
        var entrances = selected.OfType<CoreEntranceListEntry>().DistinctBy(x => x.Id).ToArray();
        var headers = selected.OfType<CoreAreaHeader>().ToArray();
        var options = selected.Where(x => x is CoreOptionListEntry or CoreSetOptionChoiceListEntry).ToArray();
        var checkables = locations.Where(x => x.ItemLocation is null || !CoreTracker.IsNetworkManagedLocation(x.ItemLocation))
            .Cast<object>().Concat(entrances).ToArray();
        var menu = new ContextMenu();
        Add("Refresh", async () => { await ShowCoreError(CoreTracker.Refresh()); UpdateUI(); });
        if (headers.Length > 0)
        {
            AddAction("Filter Areas", () => SearchBoxFor(list).Text = string.Join(" | ", headers.Select(x => "#" + x.AreaName)));
            if (headers.Any(x => !CoreCollapsedHeaders.Contains(CoreHeaderKey(list, x.AreaName))))
                AddAction("Minimize Areas", () => SetHeadersCollapsed(true));
            if (headers.Any(x => CoreCollapsedHeaders.Contains(CoreHeaderKey(list, x.AreaName))))
                AddAction("Maximize Areas", () => SetHeadersCollapsed(false));
        }
        if (headers.Length == 1 && headers[0].NavigationArea is not null)
            AddAction("Navigate to " + headers[0].AreaName, () => NavigatePathfinderToArea(headers[0].NavigationArea));
        if (checkables.Any(x => StateOf(x) != CheckState.Checked))
            Add("Check", () => HandleItemSelect(checkables.Where(x => StateOf(x) != CheckState.Checked), CheckState.Checked, listBox: list));
        if (checkables.Any(x => StateOf(x) != CheckState.Marked))
            Add("Mark", () => HandleItemSelect(checkables.Where(x => StateOf(x) != CheckState.Marked), CheckState.Marked, true, list));
        if (checkables.Any(x => StateOf(x) == CheckState.Checked))
            Add("Uncheck", () => HandleItemSelect(checkables.Where(x => StateOf(x) == CheckState.Checked), CheckState.Unchecked, listBox: list));
        if (checkables.Any(x => StateOf(x) == CheckState.Marked))
            Add("Unmark", () => HandleItemSelect(checkables.Where(x => StateOf(x) == CheckState.Marked), CheckState.Unchecked, listBox: list));
        if (locations.Length + entrances.Length > 0)
        {
            var starred = locations.All(x => x.IsStarred) && entrances.All(x => x.IsStarred);
            Add(starred ? "Unstar" : "Star", async () =>
            {
                await ShowCoreError(CoreTracker.SetStarred(locations.Select(x => x.Id).Concat(entrances.Select(x => x.Id)), !starred));
                UpdateUI();
            });
            var hidden = locations.All(x => x.IsHidden) && entrances.All(x => x.IsHidden);
            Add(hidden ? "Unhide" : "Hide", async () =>
            {
                await ShowCoreError(CoreTracker.SetHidden(locations.Select(x => x.Id).Concat(entrances.Select(x => x.Id)), !hidden));
                UpdateUI();
            });
        }
        var editable = itemLocations.Where(x => x.PoolMode == RandomizedState.Randomized && x.ItemLocation.HasItem()
            && !CoreTracker.IsNetworkManagedLocation(x.ItemLocation)).ToArray();
        if (editable.Length > 0) Add("Edit Assigned Item", () => EditLocationAssignments(editable));
        if (hints.Length > 0) Add("Edit Assigned Hint", () => EditHints(hints));
        var facts = rows.SelectMany(x => x.Facts).Concat(entrances.SelectMany(x => x.Facts)).ToArray();
        if (facts.Length > 0)
        {
            var factMenu = new MenuItem { Header = "Edit Linked Facts" };
            AddCoreResolvedFactMenus(factMenu, facts);
            menu.Items.Add(factMenu);
        }
        if (entrances.Length > 0) Add("Edit Assigned Destination", () => EditEntranceAssignments(entrances));
        foreach (var group in options.GroupBy(x => x switch
        {
            CoreSetOptionChoiceListEntry => "Edit Selected Multi Select Options",
            CoreOptionListEntry { Definition: BooleanOptionDefinition } => "Edit Selected Toggle Options",
            CoreOptionListEntry { Definition: NumberOptionDefinition } => "Edit Selected Int Options",
            CoreOptionListEntry { Definition: ChoiceOptionDefinition } => "Edit Selected Choice Options",
            _ => "Edit Selected Options",
        })) Add(group.Key, () => EditCoreOptions(group));
        if (itemLocations.Length == 1 && itemLocations[0].ItemLocation.HasItem())
            Add("Is Item At Check?", async () =>
            {
                var item = await SelectItem();
                if (item is not null) await ShowItemQueryResult(ReferenceEquals(itemLocations[0].ItemLocation.GetItemAtCheck(), item), item.GetName(), itemLocations[0].Name);
            });
        if (rows.Length == 1 && rows[0].NavigationArea is not null)
            AddAction("Navigate to " + rows[0].AreaName, () => NavigatePathfinderToArea(rows[0].NavigationArea));
        if (rows.Length == 1 && entrances.Length == 0 && rows[0].Available)
            Add("What Unlocked This?", () =>
            {
                var unlocks = CoreTracker.GetLocationUnlockExplanations(rows[0].Id)
                    .Where(x => rows[0].LogicEntries.Any(entry => entry.Area.ID == x.Target.AreaId)).ToArray();
                return TrackerDialog.ShowText(this, unlocks.Length == 0 ? "No unlock explanation is available." :
                    string.Join("\n\n" + new string('-', 72) + "\n\n", unlocks.Select(CoreTracker.FormatUnlockExplanation)), "What Unlocked This?");
            });
        if (entrances.Length == 1 && locations.Length == 0 && entrances[0].Available)
            Add("What Unlocked This?", () =>
            {
                var unlock = CoreTracker.GetEntranceUnlockExplanation(entrances[0].Id);
                return TrackerDialog.ShowText(this, unlock is null ? "No unlock explanation is available." : CoreTracker.FormatUnlockExplanation(unlock), "What Unlocked This?");
            });
        if (headers.Length == 1) Add("Is Item In Area?", async () =>
        {
            var item = await SelectItem();
            if (item is not null) await ShowItemQueryResult(CoreTracker.GetLocations().Any(x =>
                x.AreaId == headers[0].AreaId && ReferenceEquals(x.ItemLocation?.GetItemAtCheck(), item)), item.GetName(), headers[0].AreaName);
        });
        list.ContextMenu = menu;
        menu.Open(list);

        void Add(string text, Func<Task> action) => menu.Items.Add(FrontendUtils.Menu(text, action));
        void AddAction(string text, Action action) => Add(text, () => { action(); return Task.CompletedTask; });
        void SetHeadersCollapsed(bool collapsed)
        {
            foreach (var header in headers)
            {
                var key = CoreHeaderKey(list, header.AreaName);
                if (collapsed) CoreCollapsedHeaders.Add(key); else CoreCollapsedHeaders.Remove(key);
            }
            CoreTracker.MarkUiOptionsChanged();
            PrintToListBox([list]);
            SetTrackerTitle();
        }
    }

    private TextBox SearchBoxFor(ListBox list) => list == LBValidEntrances ? TXTEntSearch : list == LBCheckedLocations ? TXTCheckedSearch : TXTLocSearch;

    private static CheckState StateOf(object entry) => entry switch
    {
        CoreLocationListEntry row => row.State,
        CoreEntranceListEntry row => row.State,
        _ => CheckState.Unchecked,
    };

    private async Task EditLocationAssignments(IEnumerable<CoreLocationListEntry> locations)
    {
        var picker = new CheckItemForm(locations, CoreTracker);
        await picker.ShowDialog(this);
        if (picker.CoreCancelled) return;
        var assignments = picker.CoreResults.ToDictionary(x => x.Location, x => x.Item);
        await ShowCoreError(CoreTracker.SetLocationState(assignments.Keys, null, assignments, true));
        UpdateUI();
    }

    private async Task EditHints(IEnumerable<CoreLocationListEntry> hints)
    {
        var rows = hints.ToArray();
        var input = new VariableInputWindow(rows, CoreTracker);
        await input.ShowDialog(this);
        if (input.CoreCancelled) return;
        await ShowCoreError(CoreTracker.SetHintStates(rows.Select(x => new CoreHintChange(x.Hint,
            x.State == CheckState.Unchecked ? CheckState.Marked : x.State, input.CoreHintResults.GetValueOrDefault(x.Id)))));
        UpdateUI();
    }

    private async Task EditEntranceAssignments(IEnumerable<CoreEntranceListEntry> entrances)
    {
        var rows = entrances.ToArray();
        var picker = new CheckItemForm(rows, CoreTracker);
        await picker.ShowDialog(this);
        if (picker.CoreCancelled) return;
        var assignments = picker.CoreEntranceResults.ToDictionary(x => x.Entrance.ID);
        await ShowCoreError(CoreTracker.SetEntranceStates(rows.Where(x => assignments.ContainsKey(x.Id)).Select(x =>
            new EntranceTrackingChange(x.EntranceRandoExit, x.State == CheckState.Unchecked ? CheckState.Marked : x.State)
                { Destination = assignments[x.Id].Destination })));
        UpdateUI();
    }

    private async Task<ItemObject> SelectItem()
    {
        var picker = new CheckItemForm(CoreTracker);
        await picker.ShowDialog(this);
        return picker.CoreCancelled ? null : picker.SelectedCoreItem;
    }

    private Task ShowItemQueryResult(bool found, string name, string place) => TrackerDialog.Show(this,
        found ? $"{name} can be found at {place}." : $"{name} cannot be found at {place}.", found ? "Item Found" : "Item Not Found");
}
