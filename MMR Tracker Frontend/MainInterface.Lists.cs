using Avalonia.Controls;
using MMR_Tracker_Core.NetCode;
using MMR_Tracker_Core.TrackerObjects;
using CheckState = MMR_Tracker_Core.TrackerObjects.CheckState;

namespace MMR_Tracker_Frontend;

public partial class MainInterface
{
    private void PrintCoreToListBox(List<ListBox> toUpdate = null)
    {
        toUpdate ??= [LBCheckedLocations, LBValidEntrances, LBValidLocations];

        foreach (var list in toUpdate)
        {
            list.Items.Clear();
            FrontendUtils.ApplyFont(list, CurrentUiOptions);
        }

        var locations = CoreTracker.GetLocations();
        // Fetch inactive shuffle candidates as well. The legacy ^/^^/^^^ search
        // prefixes decide whether they are displayed below; dropping them here
        // made the old "show invalid" mode impossible to reproduce.
        var entrances = CoreTracker.GetEntrances(includeInactiveCandidates: true);
        var showSeparateEntrances = ShowSeparateEntranceList;
        var mergeEntrances = entrances.Count > 0 && !showSeparateEntrances;
        if (toUpdate.Contains(LBValidLocations))
        {
            var showUnavailable = ShowUnavailable(TXTLocSearch.Text, CHKShowAll.IsChecked == true);
            var showInvalid = ShowInvalid(TXTLocSearch.Text);
            var candidates = locations
                .Where(x => x.State != CheckState.Checked)
                .Where(x => showInvalid || x.Location.IsTrackable)
                .Where(x => showUnavailable || x.Available ||
                    (x.State == CheckState.Marked && CurrentUiOptions.ShowUnavailableMarkedLocations))
                .Cast<object>()
                .ToList();
            if (mergeEntrances)
            {
                candidates.AddRange(entrances
                    .Where(x => x.State != CheckState.Checked)
                    .Where(x => showInvalid || x.IsTrackable)
                    .Where(x => showUnavailable || x.Available || x.State == CheckState.Marked));
            }
            if (CurrentUiOptions.ShowOptionsInListBox == TrackerDisplayList.Locations)
                candidates.AddRange(CoreTracker.GetOptionDisplayEntries());
            var found = candidates.Count;
            var matches = candidates.Where(x => SearchMatches(x, TXTLocSearch.Text)).ToArray();
            var written = WriteCoreGroups(LBValidLocations, matches, availableList: true, mergedEntrances: mergeEntrances);
            lblAvailableLocation.Text = mergeEntrances
                ? $"Available Locations / Entrances: {written}" + FilterSuffix(written, found)
                : $"Available Locations: {written}" + FilterSuffix(written, found);
        }

        if (toUpdate.Contains(LBValidEntrances))
        {
            var showUnavailable = ShowUnavailable(TXTEntSearch.Text, CHKShowAll.IsChecked == true);
            var showInvalid = ShowInvalid(TXTEntSearch.Text);
            var separateEntrances = showSeparateEntrances
                ? entrances.Where(x =>
                    x.State != CheckState.Checked &&
                    (showInvalid || x.IsTrackable) &&
                    (showUnavailable || x.Available || x.State == CheckState.Marked))
                : Enumerable.Empty<CoreEntranceListEntry>();
            var candidates = separateEntrances.Cast<object>().ToList();
            if (CurrentUiOptions.ShowOptionsInListBox == TrackerDisplayList.Entrances)
                candidates.AddRange(CoreTracker.GetOptionDisplayEntries());
            var found = candidates.Count;
            var matches = candidates.Where(x => SearchMatches(x, TXTEntSearch.Text)).ToArray();
            var written = WriteCoreGroups(LBValidEntrances, matches, availableList: true);
            lblAvailableEntrances.Text = $"Available Entrances: {written}" + FilterSuffix(written, found);
        }

        if (toUpdate.Contains(LBCheckedLocations))
        {
            var showInvalid = ShowInvalid(TXTCheckedSearch.Text);
            var candidates = locations
                .Where(x => x.State == CheckState.Checked)
                .Where(x => showInvalid || x.Location.IsTrackable)
                .Cast<object>()
                .Concat(entrances.Where(x => x.State == CheckState.Checked))
                .Concat(CoreTracker.Runtime.Instance.ItemPool.Values
                    .Where(item => item.AmountInStartingpool > 0)
                    .Select(item => (object)new CoreStartingItemListEntry(item, item.AmountInStartingpool)))
                .Concat(CoreTracker.GetReceivedItemDisplayEntries()
                    .Select(x => (object)x))
                .Concat((_networkForm?.ArchipelagoRemoteHints ?? Array.Empty<TrackerArchipelagoHint>())
                    .Select(x => (object)new CoreArchipelagoRemoteHintListEntry(x)))
                .ToArray();
            if (CurrentUiOptions.ShowOptionsInListBox == TrackerDisplayList.Checked)
                candidates = candidates.Concat(CoreTracker.GetOptionDisplayEntries()).ToArray();
            var found = candidates.Length;
            var matches = candidates.Where(x => SearchMatches(x, TXTCheckedSearch.Text)).ToArray();
            var written = WriteCoreGroups(LBCheckedLocations, matches);
            lblCheckedLocation.Text = $"Checked Locations: {written}" + FilterSuffix(written, found);
        }

        int WriteCoreGroups(
            ListBox list,
            IEnumerable<object> entries,
            bool availableList = false,
            bool mergedEntrances = false)
        {
            var categories = CoreTracker.GetAreaSortOrder();
            var grouped = entries.Select(entry =>
            {
                var info = GroupInfo(entry, mergedEntrances);
                var unavailableSection = availableList && CurrentUiOptions.SeperateUnavailableMarkedLocations &&
                    entry switch
                    {
                        CoreLocationListEntry location => !location.Available,
                        CoreEntranceListEntry entrance => !entrance.Available,
                        _ => false,
                    };
                var hiddenSection = entry switch
                {
                    CoreLocationListEntry location => location.IsHidden,
                    CoreEntranceListEntry entrance => entrance.IsHidden,
                    _ => false,
                };
                var areaName = hiddenSection
                    ? entry is CoreEntranceListEntry ? "Hidden Entrances" : "Hidden Locations"
                    : info.AreaName;
                var section = hiddenSection ? 2 : unavailableSection ? 1 : 0;
                var order = categories.GetValueOrDefault(areaName.ToLowerInvariant(), int.MaxValue);
                return new
                {
                    Entry = entry,
                    AreaName = areaName,
                    info.NavigationArea,
                    Section = section,
                    Order = order,
                };
            }).GroupBy(x => $"{x.Section}\0{x.AreaName}", StringComparer.Ordinal)
              .OrderBy(x => x.First().Section)
              .ThenBy(x => x.First().Order)
              .ThenBy(x => x.First().AreaName, StringComparer.OrdinalIgnoreCase)
              .ToArray();
            var count = grouped.Sum(x => x.Count());
            foreach (var group in grouped)
            {
                if (list.Items.Count > 0)
                {
                    list.Items.Add(new TrackerDivider("================================"));
                }
                var header = new CoreAreaHeader(group.First().AreaName, group.First().NavigationArea);
                list.Items.Add(header);
                if (CoreCollapsedHeaders.Contains(CoreHeaderKey(list, header.AreaName))) continue;
                foreach (var entry in group.Select(x => x.Entry)
                             .OrderBy(EntrySortKey, StringComparer.OrdinalIgnoreCase))
                {
                    list.Items.Add(entry);
                }
            }
            return count;
        }

        static string EntrySortKey(object entry) => entry switch
        {
            CoreOptionListEntry option => $"{option.Definition.Order:D10}:0",
            CoreSetOptionChoiceListEntry choice =>
                $"{choice.Parent.Definition.Order:D10}:1:{choice.Choice.Name}",
            _ => entry.ToString(),
        };

        static (string AreaName, EntranceRandoArea NavigationArea) GroupInfo(object entry, bool mergeEntrance) => entry switch
        {
            CoreLocationListEntry location when location.IsHint => ("HINTS", location.NavigationArea),
            CoreLocationListEntry location => (location.AreaName, location.NavigationArea),
            CoreEntranceListEntry entrance when mergeEntrance => ($"{entrance.SourceAreaName} Entrances", entrance.Area),
            CoreEntranceListEntry entrance => (entrance.SourceAreaName, entrance.Area),
            CoreStartingItemListEntry => ("Starting Items", null),
            CoreReceivedItemListEntry => ("MultiWorld Items", null),
            CoreArchipelagoRemoteHintListEntry => ("Archipelago Item Hints", null),
            CoreOptionListEntry option => (option.Category, null),
            CoreSetOptionChoiceListEntry option => (option.Category, null),
            _ => ("Other", null),
        };

        static bool ShowUnavailable(string filter, bool showAll)
        {
            filter ??= string.Empty;
            return showAll || filter.StartsWith("^", StringComparison.Ordinal) &&
                !filter.StartsWith("^^", StringComparison.Ordinal) ||
                filter.StartsWith("^^^", StringComparison.Ordinal);
        }

        static bool ShowInvalid(string filter) => filter?.StartsWith("^^", StringComparison.Ordinal) == true;

        static string FilterSuffix(int displayed, int found) => displayed == found ? string.Empty : $"/{found}";

        static bool SearchMatches(object entry, string filter) => entry switch
        {
            CoreLocationListEntry location => CoreTrackerController.FilterSearch(filter, location.SearchData),
            CoreEntranceListEntry entrance => CoreTrackerController.FilterSearch(filter, entrance.SearchData),
            CoreStartingItemListEntry starting => CoreTrackerController.FilterSearch(filter, starting.SearchData),
            CoreReceivedItemListEntry received => CoreTrackerController.FilterSearch(filter, received.SearchData),
            CoreArchipelagoRemoteHintListEntry hint => CoreTrackerController.FilterSearch(filter, hint.SearchData),
            CoreOptionListEntry option => CoreTrackerController.FilterSearch(filter, option.SearchData),
            CoreSetOptionChoiceListEntry option => CoreTrackerController.FilterSearch(filter, option.SearchData),
            _ => false,
        };
    }

}

