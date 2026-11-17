using Avalonia.Controls;
using Avalonia.Input;
using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Frontend;

public partial class MainInterface
{
    internal void InvalidateDynamicUserOptions() => RandomizerOptionsToolStripMenuItem1.Items.Clear();

    private void UpdateDynamicUserOptions()
    {
        if (!CoreTracker.IsLoaded || RandomizerOptionsToolStripMenuItem1.Items.Count > 0) return;
        var root = RandomizerOptionsToolStripMenuItem1;
        if (CoreTracker.Pack.Presets.Count > 0)
        {
            var presets = new MenuItem { Header = "Choose a preset..." };
            foreach (var preset in CoreTracker.Pack.Presets)
                presets.Items.Add(FrontendUtils.Menu(preset.Name, async () =>
                {
                    if (await TrackerDialog.Show(this, $"Apply {preset.Name}? This replaces logic options, tricks, item and entrance pools, starting items, and any facts included in the preset. Your checks and assignments are kept. You can undo this change.\n\n{preset.Description}",
                        "Apply preset", TrackerDialogResult.Yes, TrackerDialogResult.No) != TrackerDialogResult.Yes) return;
                    await ShowCoreError(CoreTracker.ApplyPreset(preset));
                    InvalidateDynamicUserOptions();
                    UpdateUI();
                }));
            root.Items.Add(presets);
            root.Items.Add(new Separator());
        }
        var display = new MenuItem { Header = "Display In List Box" };
        foreach (var list in new TrackerDisplayList?[] { null, TrackerDisplayList.Locations, TrackerDisplayList.Checked, TrackerDisplayList.Entrances })
            display.Items.Add(FrontendUtils.CheckedMenu(list?.ToString() ?? "None", CurrentUiOptions.ShowOptionsInListBox == list, () =>
            {
                CurrentUiOptions.ShowOptionsInListBox = list;
                CoreTracker.MarkUiOptionsChanged();
                InvalidateDynamicUserOptions();
                UpdateUI();
                return Task.CompletedTask;
            }));
        root.Items.Add(display);
        root.Items.Add(new Separator());
        var categories = new Dictionary<string, MenuItem>();
        foreach (var option in CoreTracker.Pack.Options.Where(CoreTracker.IsOptionActive).OrderBy(x => x.Order).ThenBy(x => x.Name))
        {
            var parent = CategoryMenu(root, categories, option.Category);
            var current = CoreTracker.Runtime.World.Configuration.Values.GetValueOrDefault(option.Id) ?? option.DefaultValue;
            var menu = new MenuItem { Header = option.Name, Name = option.Id.Replace('.', '_').Replace('-', '_') + "Menu" };
            ToolTip.SetTip(menu, option.Description);
            parent.Items.Add(menu);
            switch (option)
            {
                case BooleanOptionDefinition:
                    var value = current is BooleanOptionValue boolean && boolean.Value;
                    menu.Icon = new TextBlock { Text = value ? "✓" : "" };
                    menu.Click += async (_, e) => { e.Handled = true; await ApplyCoreOption(option.Id, new BooleanOptionValue(!value)); };
                    break;
                case ChoiceOptionDefinition choice:
                    foreach (var item in choice.Choices.Where(CoreTracker.IsChoiceActive))
                    {
                        var child = FrontendUtils.CheckedMenu(item.Name, current is ChoiceOptionValue selected && selected.Value == item.Value,
                            () => ApplyCoreOption(option.Id, new ChoiceOptionValue(item.Value)));
                        ToolTip.SetTip(child, item.Description);
                        menu.Items.Add(child);
                    }
                    break;
                case NumberOptionDefinition number:
                    var numeric = new NumericUpDown { Minimum = number.Minimum, Maximum = number.Maximum,
                        Value = Math.Clamp((current as NumberOptionValue)?.Value ?? number.Default, number.Minimum, number.Maximum),
                        FormatString = "0", Increment = 1, Width = 160 };
                    numeric.ValueChanged += async (_, _) =>
                    {
                        if (numeric.Value is decimal numberValue)
                            await ApplyCoreOption(option.Id, new NumberOptionValue((long)numberValue));
                    };
                    menu.Items.Add(new MenuItem { Header = numeric, StaysOpenOnClick = true });
                    break;
                case SetOptionDefinition set:
                    AddCoreSetOptionItems(menu, set, current as SetOptionValue ?? set.Default);
                    break;
            }
        }
        if (CoreTracker.Pack.ResolvedFactDefinitions.Count > 0)
        {
            root.Items.Add(new Separator());
            var seed = new MenuItem { Header = "Resolved Seed Data" };
            root.Items.Add(seed);
            AddCoreResolvedFactMenus(seed, CoreTracker.Pack.ResolvedFactDefinitions, true);
        }
    }

    private static MenuItem CategoryMenu(MenuItem root, Dictionary<string, MenuItem> categories, string category)
    {
        var parent = root;
        var path = string.Empty;
        foreach (var segment in (category ?? string.Empty).Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            path = path.Length == 0 ? segment : path + "." + segment;
            if (!categories.TryGetValue(path, out var menu))
            {
                menu = new MenuItem { Header = ToDisplayName(segment) };
                categories[path] = menu;
                parent.Items.Add(menu);
            }
            parent = menu;
        }
        return parent;
    }

    private static string ToDisplayName(string value) => string.Join(' ', value.Replace('_', ' ')
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => char.ToUpperInvariant(x[0]) + x[1..]));

    private void AddCoreResolvedFactMenus(MenuItem root, IEnumerable<ResolvedFactDefinition> definitions, bool groupByCategory = false)
    {
        var categories = new Dictionary<string, MenuItem>();
        foreach (var fact in definitions.DistinctBy(x => x.Id).OrderBy(x => groupByCategory ? x.Category : string.Empty)
            .ThenBy(x => x.Order).ThenBy(x => x.Name))
        {
            var category = groupByCategory ? string.Join('.', (fact.Category ?? string.Empty).Split('.')
                .SkipWhile(x => x.Equals("seed", StringComparison.OrdinalIgnoreCase))) : string.Empty;
            var parent = CategoryMenu(root, categories, category);
            var current = CoreTracker.Runtime.World.ResolvedFacts.Values.GetValueOrDefault(fact.Id)?.Value;
            var menu = new MenuItem { Header = $"{fact.Name}: {fact.FormatValue(current)}" };
            ToolTip.SetTip(menu, fact.Description);
            parent.Items.Add(menu);
            AddCoreResolvedFactEditor(menu, fact, current);
        }
    }

    private void AddCoreResolvedFactEditor(MenuItem menu, ResolvedFactDefinition definition, OptionValue current)
    {
        if (definition.ValueKind == ResolvedFactValueKind.Number)
        {
            var input = new TextBox { Text = (current as NumberOptionValue)?.Value.ToString() ?? "0", Width = 160 };
            ToolTip.SetTip(input, $"Enter {definition.Minimum}–{definition.Maximum}. A blank value becomes 0.");
            var initial = input.Text;
            var committing = false;
            async Task Commit()
            {
                if (committing || input.Text?.Trim() == initial?.Trim()) return;
                committing = true;
                try
                {
                    OptionValue value = definition.EmptyValue;
                    if (!string.IsNullOrWhiteSpace(input.Text))
                    {
                        if (!long.TryParse(input.Text, out var parsed))
                        { await TrackerDialog.Show(this, "Enter a whole number, or leave the value blank.", "Seed Data"); return; }
                        value = new NumberOptionValue(parsed);
                    }
                    if (await ApplyCoreResolvedFact(definition.Id, value)) initial = input.Text;
                }
                finally { committing = false; }
            }
            input.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Commit(); } };
            input.LostFocus += async (_, _) => await Commit();
            menu.Items.Add(new MenuItem { Header = input, StaysOpenOnClick = true });
        }
        else if (definition.ValueKind == ResolvedFactValueKind.Boolean)
        {
            foreach (var value in new[] { false, true })
                menu.Items.Add(FrontendUtils.CheckedMenu(value.ToString(), current is BooleanOptionValue boolean && boolean.Value == value,
                    () => ApplyCoreResolvedFact(definition.Id, new BooleanOptionValue(value))));
        }
        else
        {
            menu.Items.Add(FrontendUtils.CheckedMenu("(Empty)", current == definition.EmptyValue,
                () => ApplyCoreResolvedFact(definition.Id, definition.EmptyValue)));
            foreach (var choice in definition.Choices)
            {
                var item = FrontendUtils.CheckedMenu(choice.Name, current is ChoiceOptionValue selected && selected.Value == choice.Value,
                    () => ApplyCoreResolvedFact(definition.Id, new ChoiceOptionValue(choice.Value)));
                ToolTip.SetTip(item, choice.Description);
                menu.Items.Add(item);
            }
        }
    }

    private async Task<bool> ApplyCoreResolvedFact(string factId, OptionValue value)
    {
        var result = CoreTracker.UpdateResolvedFact(factId, value);
        await ShowCoreError(result);
        if (!result.Success) return false;
        InvalidateDynamicUserOptions();
        UpdateUI();
        return true;
    }

    private void AddCoreSetOptionItems(MenuItem menu, SetOptionDefinition definition, SetOptionValue current)
    {
        var modes = new MenuItem { Header = "Selection Mode" };
        foreach (var mode in Enum.GetValues<SetSelectionMode>())
            modes.Items.Add(FrontendUtils.CheckedMenu(mode == SetSelectionMode.RandomMixed ? "Random Mixed" : mode.ToString(), current.Mode == mode,
                () => ApplyCoreOption(definition.Id, current with { Mode = mode })));
        menu.Items.Add(modes);
        menu.Items.Add(new Separator());
        foreach (var choice in definition.Choices.Where(CoreTracker.IsChoiceActive))
        {
            var item = FrontendUtils.CheckedMenu(choice.Name, current.Mode == SetSelectionMode.All || current.Values.Contains(choice.Value),
                () => ApplyCoreOption(definition.Id, current.WithChoice(choice.Value, null,
                    definition.Choices.Where(CoreTracker.IsChoiceActive).Select(x => x.Value))));
            ToolTip.SetTip(item, choice.Description);
            menu.Items.Add(item);
        }
    }

    private async Task ApplyCoreOption(string optionId, OptionValue value)
    {
        var result = CoreTracker.UpdateOption(optionId, value);
        await ShowCoreError(result);
        if (!result.Success) return;
        InvalidateDynamicUserOptions();
        UpdateUI();
    }
}
