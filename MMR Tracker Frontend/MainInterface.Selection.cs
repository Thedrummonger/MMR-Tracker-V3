using Avalonia.Controls;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;
using CheckState = MMR_Tracker_Core.TrackerObjects.CheckState;

namespace MMR_Tracker_Frontend;

public partial class MainInterface
{
    private async Task HandleCoreItemSelect(IEnumerable<object> items, CheckState state, bool enforceMark, ListBox sourceList = null)
    {
        var selected = items.ToArray();
        if (selected.Length == 1 && selected[0] is CoreAreaHeader header)
        {
            var search = sourceList == LBValidEntrances ? TXTEntSearch
                : sourceList == LBCheckedLocations ? TXTCheckedSearch
                : TXTLocSearch;
            search.Text = "#" + header.AreaName;
            return;
        }

        var selectedOptions = selected.Where(x =>
            x is CoreOptionListEntry or CoreSetOptionChoiceListEntry).ToArray();
        if (selectedOptions.Length > 0)
            await EditCoreOptions(selectedOptions);

        var locationEntries = selected.OfType<CoreLocationListEntry>()
            .DistinctBy(x => x.Id, StringComparer.Ordinal)
            .ToArray();
        var hints = locationEntries.Where(x => x.IsHint).ToArray();
        if (hints.Length > 0)
        {
            var effective = hints.ToDictionary(
                x => x.Id,
                x => state == CheckState.Marked &&
                     x.State == CheckState.Marked && !enforceMark
                    ? CheckState.Unchecked
                    : state,
                StringComparer.Ordinal);
            var requiringText = hints.Where(x =>
                effective[x.Id] != CheckState.Unchecked &&
                string.IsNullOrWhiteSpace(x.HintText) &&
                string.IsNullOrWhiteSpace(x.SpoilerHintText)).ToArray();
            var entered = new Dictionary<string, string>(StringComparer.Ordinal);
            if (requiringText.Length > 0)
            {
                var input = new VariableInputWindow(requiringText, CoreTracker);
                await input.ShowDialog(this);
                if (input.CoreCancelled) return;
                foreach (var pair in input.CoreHintResults) entered[pair.Key] = pair.Value;
            }
            var result = CoreTracker.SetHintStates(hints.Select(hint => new CoreHintChange(
                hint.Hint,
                effective[hint.Id],
                entered.GetValueOrDefault(hint.Id) ?? hint.HintText ?? hint.SpoilerHintText)));
            await ShowCoreError(result);
        }

        var locations = locationEntries.Where(x => x.ItemLocation is not null).ToArray();
        if (locations.Length > 0)
        {
            var assignments = new Dictionary<LocationObject, ItemObject>();
            var requiringAssignment = locations.Where(x =>
                state != CheckState.Unchecked &&
                !x.ItemLocation.HasItem()).ToArray();
            if (requiringAssignment.Length > 0)
            {
                var picker = new CheckItemForm(requiringAssignment, CoreTracker);
                await picker.ShowDialog(this);
                if (picker.CoreCancelled) return;
                foreach (var assignment in picker.CoreResults) assignments[assignment.Location] = assignment.Item;
            }
            var result = CoreTracker.SetLocationState(
                locations.Select(x => x.ItemLocation),
                state,
                assignments,
                enforceMark);
            await ShowCoreError(result);
        }

        var entranceChanges = new List<EntranceTrackingChange>();
        foreach (var entrance in selected.OfType<CoreEntranceListEntry>())
        {
            var entranceState = state == CheckState.Marked &&
                entrance.State == CheckState.Marked && !enforceMark
                    ? CheckState.Unchecked
                    : state;
            EntranceRandoDestination destination = entrance.Destination;
            if (entranceState != CheckState.Unchecked &&
                entrance.DestinationAreaId is null)
            {
                var picker = new CheckItemForm([entrance], CoreTracker);
                await picker.ShowDialog(this);
                if (picker.CoreCancelled) return;
                var chosen = picker.CoreEntranceResults.SingleOrDefault();
                if (chosen is null) return;
                destination = chosen.Destination;
            }
            entranceChanges.Add(new EntranceTrackingChange(entrance.EntranceRandoExit, entranceState)
            {
                Destination = destination,
            });
        }
        if (entranceChanges.Count > 0)
        {
            await ShowCoreError(CoreTracker.SetEntranceStates(entranceChanges));
        }
        UpdateUI();
    }

    private async Task EditCoreOptions(IEnumerable<object> selected)
    {
        var values = selected.ToArray();
        var previous = CoreTracker.CaptureState();
        var direct = new Dictionary<string, OptionValue>(StringComparer.Ordinal);

        foreach (var option in values.OfType<CoreOptionListEntry>()
                     .Where(x => x.Definition is BooleanOptionDefinition))
        {
            var current = option.Value is BooleanOptionValue boolean && boolean.Value;
            direct[option.Id] = new BooleanOptionValue(!current);
        }

        var choices = values.OfType<CoreOptionListEntry>()
            .Where(x => x.Definition is ChoiceOptionDefinition).ToArray();
        if (choices.Length > 0)
        {
            var picker = new CheckItemForm(choices.Cast<object>(), CoreTracker);
            await picker.ShowDialog(this);
            if (picker.CoreCancelled) return;
            foreach (var pair in picker.CoreOptionResults) direct[pair.Key] = pair.Value;
        }

        var numbers = values.OfType<CoreOptionListEntry>()
            .Where(x => x.Definition is NumberOptionDefinition).ToArray();
        if (numbers.Length > 0)
        {
            var input = new VariableInputWindow(numbers, CoreTracker);
            await input.ShowDialog(this);
            if (input.CoreCancelled) return;
            foreach (var pair in input.CoreOptionResults) direct[pair.Key] = pair.Value;
        }

        foreach (var choice in values.OfType<CoreSetOptionChoiceListEntry>())
        {
            var current = direct.GetValueOrDefault(choice.Parent.Id) as SetOptionValue ??
                CoreTracker.Runtime.World.Configuration.Values.GetValueOrDefault(choice.Parent.Id)
                as SetOptionValue ?? new SetOptionValue();
            direct[choice.Parent.Id] = current.WithChoice(choice.Choice.Value, null,
                ((SetOptionDefinition)choice.Parent.Definition).Choices
                    .Where(CoreTracker.IsChoiceActive).Select(x => x.Value));
        }

        var result = CoreTracker.UpdateConfiguration(direct, trackUndo: false);
        if (!result.Success)
        {
            CoreTracker.RestoreCapturedState(previous);
            await ShowCoreError(result);
            return;
        }
        CoreTracker.CommitExternalChanges(previous);
        InvalidateDynamicUserOptions();
        UpdateUI();
        AlignUIElements();
    }

}

