using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Media;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.SpoilerLogHandling;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Frontend;

public partial class RandomizedStateEditor : Window
{
    private readonly CoreTrackerController _controller;
    private readonly SettingStringLayout _settingStrings;
    private readonly HashSet<string> _checkedLocations = new(StringComparer.Ordinal);
    private readonly HashSet<string> _checkedEntrances = new(StringComparer.Ordinal);
    public bool ChangesMade { get; private set; }

    public RandomizedStateEditor(CoreTrackerController controller)
    {
        _controller = controller;
        _settingStrings = controller.Extensions.ForPack<ITrackerSettingStringProvider>(controller.Pack)
            .FirstOrDefault()?.GetSettingStringLayout(controller.Pack) ?? SettingStringHandler.DefaultLayout(controller.Pack);
        InitializeComponent();
        lvLocationList.ItemTemplate = new FuncDataTemplate<PoolEntry>((row, _) =>
        {
            if (row is null) return null;
            var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,*,55") };
            var check = new CheckBox { Content = row.Name, IsChecked = row.Entrance ? _checkedEntrances.Contains(row.Id) : _checkedLocations.Contains(row.Id) };
            check.IsCheckedChanged += (_, _) =>
            {
                var selected = row.Entrance ? _checkedEntrances : _checkedLocations;
                if (check.IsChecked == true) selected.Add(row.Id); else selected.Remove(row.Id);
            };
            var vanilla = new TextBlock { Text = row.Vanilla, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var state = new TextBlock { Text = PoolModeName(row.Mode), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            Grid.SetColumn(vanilla, 1); Grid.SetColumn(state, 2);
            panel.Children.Add(check); panel.Children.Add(vanilla); panel.Children.Add(state);
            ToolTip.SetTip(panel, $"{row.Name}\nVanilla: {row.Vanilla}\nState: {PoolModeName(row.Mode)}");
            return panel;
        });
        lvTricks.ItemTemplate = new FuncDataTemplate<TrickDefinition>((trick, _) =>
        {
            if (trick is null) return null;
            var check = new CheckBox { Content = trick.Name,
                IsChecked = (_controller.Runtime.World.Configuration.Values.GetValueOrDefault(trick.Id) as BooleanOptionValue)?.Value ?? trick.Default };
            ToolTip.SetTip(check, trick.Description);
            check.IsCheckedChanged += async (_, _) =>
            {
                var result = controller.UpdateOption(trick.Id, new BooleanOptionValue(check.IsChecked == true), false);
                await ApplyChange(result);
            };
            var context = new ContextMenu();
            context.Items.Add(FrontendUtils.Menu("Toggle", () => { check.IsChecked = check.IsChecked != true; return Task.CompletedTask; }));
            check.ContextMenu = context;
            return check;
        });
        var types = new List<string> { "Item Locations" };
        if (controller.GetEntrances(true).Count > 0) types.Add("Entrances");
        if (controller.GetLocations().Any(x => x.IsHint)) types.Add("Hints");
        cmbLocationType.ItemsSource = types;
        cmbLocationType.SelectedIndex = 0;
        cmbLocationType.SelectionChanged += (_, _) => { _checkedLocations.Clear(); _checkedEntrances.Clear(); PrintToLocationList(); };
        TxtLocationSearch.TextChanged += (_, _) => PrintToLocationList();
        foreach (var check in new[] { chkShowRand, chkShowUnrand, chkShowManual, chkShowJunk })
            check.IsCheckedChanged += (_, _) => PrintToLocationList();
        txtSearchAvailableStarting.TextChanged += (_, _) => PrintStartingItemData();
        txtSearchCurrentStarting.TextChanged += (_, _) => PrintStartingItemData();
        txtTrickSearch.TextChanged += (_, _) => PrinttrickData();
        foreach (var list in new[] { lvLocationList, lvTricks, lbAvailableStarting, lbCurrentStarting }) FrontendUtils.ApplyFont(list, controller.UiOptions);
        RefreshLists();
    }

    private void RefreshLists()
    {
        PrintToLocationList();
        PrintStartingItemData();
        PrinttrickData();
        UpdatedSettingStrings();
    }

    private void PrintToLocationList()
    {
        var type = cmbLocationType.SelectedItem as string;
        var hints = type == "Hints";
        btnSetUnRandomized.IsEnabled = btnSetManual.IsEnabled = chkShowManual.IsEnabled = chkShowUnrand.IsEnabled = !hints;
        IEnumerable<PoolEntry> rows = type == "Entrances"
            ? _controller.GetEntrances(true).Select(x => new PoolEntry(x.Id, x.Name, x.Entrance.OriginalTargetArea?.GetName() ?? "", x.SourceAreaName, x.PoolMode, true))
            : _controller.GetLocations().Where(x => hints ? x.IsHint : x.ItemLocation is not null).DistinctBy(x => x.Id)
                .Select(x => new PoolEntry(x.Id, x.Name, x.ItemLocation?.OriginalItem?.GetName() ?? "", x.AreaName,
                    x.PoolMode, false, string.Join(' ', x.Location.Tags)));
        lvLocationList.ItemsSource = rows.Where(x => x.Mode switch
        {
            RandomizedState.Randomized => chkShowRand.IsChecked == true,
            RandomizedState.Unrandomized => chkShowUnrand.IsChecked == true,
            RandomizedState.UnrandomizedManual => chkShowManual.IsChecked == true,
            _ => chkShowJunk.IsChecked == true,
        }).Where(x => CoreTrackerController.Matches(TxtLocationSearch.Text, x.Name, x.Id, x.Area, x.Tags)).ToArray();
    }

    private void PrintStartingItemData()
    {
        var items = _controller.Runtime.Instance.ItemPool.Values.Where(x => x.ValidStartingItem() || x.AmountInStartingpool > 0)
            .OrderBy(x => x.GetName()).ThenBy(x => x.ID).ToArray();
        lbAvailableStarting.ItemsSource = items.Where(x => x.AmountInStartingpool < x.GetMaxStartingItemCount())
            .Where(x => CoreTrackerController.Matches(txtSearchAvailableStarting.Text, x.GetName(), x.ID))
            .Select(x => new CoreStartingItemEntry(x.ID, x.GetName(), x.AmountInStartingpool)).ToArray();
        lbCurrentStarting.ItemsSource = items.Where(x => x.AmountInStartingpool > 0)
            .Where(x => CoreTrackerController.Matches(txtSearchCurrentStarting.Text, x.GetName(), x.ID))
            .Select(x => new CoreStartingItemEntry(x.ID, x.GetName(), x.AmountInStartingpool)).ToArray();
    }

    private void PrinttrickData() => lvTricks.ItemsSource = _controller.GetTricks()
        .Where(x => CoreTrackerController.Matches(txtTrickSearch.Text, x.Name, x.Id)).ToArray();

    private async void ChangeRandomizationState(object sender, RoutedEventArgs e)
    {
        if (cmbLocationType.SelectedItem as string == "Hints" && sender != btnSetRandomized && sender != btnSetJunk) return;
        var mode = sender == btnSetUnRandomized ? RandomizedState.Unrandomized : sender == btnSetManual ? RandomizedState.UnrandomizedManual
            : sender == btnSetJunk ? RandomizedState.ForcedJunk : RandomizedState.Randomized;
        var ids = _checkedLocations.Concat(_checkedEntrances).ToArray();
        if (ids.Length == 0) return;
        var result = _controller.SetRandomizedState(ids, mode, false);
        if (result.Success) { _checkedLocations.Clear(); _checkedEntrances.Clear(); }
        await ApplyChange(result);
    }

    private async void btnAddStartingItem_Click(object sender, RoutedEventArgs e)
    {
        var selected = lbAvailableStarting.SelectedItems.OfType<CoreStartingItemEntry>().ToArray();
        if (selected.Length == 0) return;
        var counts = StartingItemCounts();
        foreach (var item in selected) counts[item.Id] = (int)Math.Min(int.MaxValue, (long)item.Count + 1);
        await ApplyChange(_controller.SetStartingItemCounts(counts, false));
    }

    private async void btnRemoveStartingItem_Click(object sender, RoutedEventArgs e)
    {
        var selected = lbCurrentStarting.SelectedItems.OfType<CoreStartingItemEntry>().ToArray();
        if (selected.Length == 0) return;
        var counts = StartingItemCounts();
        foreach (var item in selected) counts[item.Id] = Math.Max(0, item.Count - 1);
        await ApplyChange(_controller.SetStartingItemCounts(counts, false));
    }

    private async Task ApplyChange(CoreOperationResult result)
    {
        if (!result.Success) { await TrackerDialog.Show(this, result.ErrorMessage, "Item Pool Options"); return; }
        ChangesMade = true;
        RefreshLists();
    }

    private async void btnApplySettingStrings_Click(object sender, RoutedEventArgs e) => await ApplyChange(ApplySettingStrings());

    internal CoreOperationResult ApplySettingStrings()
    {
        var previous = _controller.CaptureState();
        try
        {
            var randomized = SettingStringHandler.ParseSettingString(txtLocString.Text, _settingStrings.Locations.Count)
                .Select(index => _settingStrings.Locations[index]).ToHashSet();
            var junk = SettingStringHandler.ParseSettingString(txtjunkString.Text, _settingStrings.Locations.Count)
                .Select(index => _settingStrings.Locations[index]).ToHashSet();
            var starting = SettingStringHandler.ParseSettingString(txtStartString.Text, _settingStrings.StartingItems.Count);
            var locations = _controller.GetLocations().Where(x => _settingStrings.Locations.Contains(x.Id)).DistinctBy(x => x.Id).ToArray();
            var modes = locations.Where(x => randomized.Contains(x.Id) || x.ItemLocation?.OriginalItem is not null)
                .GroupBy(x => randomized.Contains(x.Id) ? junk.Contains(x.Id) ? RandomizedState.ForcedJunk : RandomizedState.Randomized
                    : x.PoolMode is RandomizedState.Unrandomized or RandomizedState.UnrandomizedManual ? x.PoolMode : RandomizedState.Unrandomized);
            foreach (var group in modes)
            {
                var result = _controller.SetRandomizedState(group.Select(x => x.Id), group.Key, false);
                if (!result.Success) { _controller.RestoreCapturedState(previous); return result; }
            }
            var counts = StartingItemCounts();
            foreach (var id in _settingStrings.StartingItems.Distinct())
            {
                counts.Remove(id);
                var item = ResolveItem(id);
                if (item is not null) counts.Remove(item.LogicItem.ID);
            }
            foreach (var index in starting)
            {
                var id = _settingStrings.StartingItems[index];
                counts[id] = counts.GetValueOrDefault(id) + 1;
            }
            var change = _controller.SetStartingItemCounts(counts, false);
            if (!change.Success) _controller.RestoreCapturedState(previous);
            return change;
        }
        catch (Exception error) when (error is FormatException or OverflowException or ArgumentException)
        {
            _controller.RestoreCapturedState(previous);
            return CoreOperationResult.Fail(error.Message);
        }
    }

    private Dictionary<string, int> StartingItemCounts() => _controller.Runtime.Instance.ItemPool.Values
        .Where(x => x.AmountInStartingpool > 0).ToDictionary(x => x.ID, x => x.AmountInStartingpool);

    private ItemObject ResolveItem(string id) => _controller.Runtime.Instance.ResolveItem(TrackerItemReference.Compiled(id), _controller.Runtime.World);

    private void UpdatedSettingStrings()
    {
        var locations = _controller.GetLocations().DistinctBy(x => x.Id).ToDictionary(x => x.Id);
        txtLocString.Text = SettingStringHandler.CreateSettingString(_settingStrings.Locations.Count,
            Enumerable.Range(0, _settingStrings.Locations.Count).Where(i => locations.TryGetValue(_settingStrings.Locations[i], out var row)
                && row.PoolMode is RandomizedState.Randomized or RandomizedState.ForcedJunk));
        txtjunkString.Text = SettingStringHandler.CreateSettingString(_settingStrings.Locations.Count,
            Enumerable.Range(0, _settingStrings.Locations.Count).Where(i => locations.TryGetValue(_settingStrings.Locations[i], out var row)
                && row.PoolMode == RandomizedState.ForcedJunk));
        var counts = StartingItemCounts();
        var selected = new HashSet<int>();
        for (var i = 0; i < _settingStrings.StartingItems.Count; i++)
        {
            var id = _settingStrings.StartingItems[i];
            if (counts.GetValueOrDefault(id) <= 0) continue;
            selected.Add(i);
            counts[id]--;
        }
        for (var i = 0; i < _settingStrings.StartingItems.Count; i++)
        {
            if (selected.Contains(i)) continue;
            var id = ResolveItem(_settingStrings.StartingItems[i])?.LogicItem.ID;
            if (id is null || counts.GetValueOrDefault(id) <= 0) continue;
            selected.Add(i);
            counts[id]--;
        }
        txtStartString.Text = SettingStringHandler.CreateSettingString(_settingStrings.StartingItems.Count, selected);
    }

    private static string PoolModeName(RandomizedState mode) => mode switch
    {
        RandomizedState.Randomized => "Rand", RandomizedState.Unrandomized => "UnRand",
        RandomizedState.UnrandomizedManual => "Manual", RandomizedState.ForcedJunk => "Junk", _ => mode.ToString(),
    };

    private sealed record PoolEntry(string Id, string Name, string Vanilla, string Area, RandomizedState Mode, bool Entrance, string Tags = "");
    private sealed record CoreStartingItemEntry(string Id, string Name, int Count)
    {
        public override string ToString() => Count > 0 ? $"{Name}: X{Count}" : Name;
    }
}
