using Avalonia.Controls;
using Avalonia.Interactivity;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Frontend;

public partial class VariableInputWindow : Window
{
    private readonly List<CoreLocationListEntry> _CoreLocations = [];
    private readonly List<CoreOptionListEntry> _CoreOptions = [];
    private readonly CoreVariableKind _CoreKind;
    public Dictionary<string, string> CoreHintResults { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, OptionValue> CoreOptionResults { get; } = new(StringComparer.Ordinal);
    public bool CoreCancelled { get; private set; } = true;

    public VariableInputWindow(IEnumerable<CoreLocationListEntry> locations, CoreTrackerController controller)
    {
        _CoreLocations = locations.Where(x => x.IsHint).DistinctBy(x => x.Id, StringComparer.Ordinal).ToList();
        _CoreKind = CoreVariableKind.Hint;
        InitializeComponent();
        Opened += (_, _) => ShowNextCoreItem();
    }

    public VariableInputWindow(IEnumerable<CoreOptionListEntry> options, CoreTrackerController controller)
    {
        _CoreOptions = options.ToList();
        _CoreKind = CoreVariableKind.Number;
        InitializeComponent();
        Opened += (_, _) => ShowNextCoreItem();
    }

    private void ShowNextCoreItem()
    {
        var number = _CoreKind == CoreVariableKind.Number;
        textBox1.IsVisible = !number;
        numericUpDown1.IsVisible = number;
        if (number)
        {
            if (_CoreOptions.Count == 0) { CoreCancelled = false; Close(); return; }
            var option = _CoreOptions[0];
            var definition = (NumberOptionDefinition)option.Definition;
            Title = "Integer: " + option.Name;
            label1.Text = "Set value for " + option.Name;
            button1.Content = "Set Value";
            numericUpDown1.Minimum = decimal.MinValue;
            numericUpDown1.Maximum = decimal.MaxValue;
            numericUpDown1.Minimum = definition.Minimum;
            numericUpDown1.Maximum = definition.Maximum;
            numericUpDown1.Value = Math.Clamp((option.Value as NumberOptionValue)?.Value ?? definition.Default, definition.Minimum, definition.Maximum);
            numericUpDown1.Focus();
        }
        else
        {
            if (_CoreLocations.Count == 0) { CoreCancelled = false; Close(); return; }
            var hint = _CoreLocations[0];
            Title = hint.Name;
            label1.Text = "Enter Hint at " + hint.Name;
            button1.Content = "Set Hint";
            textBox1.Text = hint.Hint.GetKnownHintText() ?? string.Empty;
            textBox1.Focus();
            textBox1.SelectAll();
        }
    }

    private void button1_Click(object sender, RoutedEventArgs e)
    {
        if (_CoreKind == CoreVariableKind.Number)
        {
            var definition = (NumberOptionDefinition)_CoreOptions[0].Definition;
            if (!long.TryParse(numericUpDown1.Text, out var value) || value < definition.Minimum || value > definition.Maximum) return;
            CoreOptionResults[_CoreOptions[0].Id] = new NumberOptionValue(value);
            _CoreOptions.RemoveAt(0);
        }
        else
        {
            CoreHintResults[_CoreLocations[0].Id] = textBox1.Text ?? string.Empty;
            _CoreLocations.RemoveAt(0);
        }
        ShowNextCoreItem();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}

public enum CoreVariableKind { Hint, Number }
