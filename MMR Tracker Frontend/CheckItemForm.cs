using Avalonia.Controls;
using Avalonia.Interactivity;
using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Frontend;

public partial class CheckItemForm : Window
{
    private readonly CoreTrackerController _controller;
    private readonly List<object> _checks;
    public List<CoreLocationAssignment> CoreResults { get; } = [];
    public List<CoreEntranceAssignment> CoreEntranceResults { get; } = [];
    public Dictionary<string, OptionValue> CoreOptionResults { get; } = new(StringComparer.Ordinal);
    public ItemObject SelectedCoreItem { get; private set; }
    public bool CoreCancelled { get; private set; } = true;

    public CheckItemForm(IEnumerable<object> manualChecks, CoreTrackerController controller)
    {
        _controller = controller;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        _checks = manualChecks.Where(x => x is not CoreLocationListEntry row || ids.Add(row.Id)).ToList();
        InitializeComponent();
        FrontendUtils.ApplyFont(listBox1, controller.UiOptions);
        Opened += (_, _) => WriteNextItem();
        textBox1.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(textBox1).Properties.IsMiddleButtonPressed) textBox1.Text = string.Empty;
        };
    }

    public CheckItemForm(CoreTrackerController controller) : this([new CoreItemSelectionRequest()], controller) { }

    private void WriteNextItem()
    {
        if (_checks.Count == 0) { CoreCancelled = false; Close(); return; }
        textBox1.Text = string.Empty;
        PrintItems();
        textBox1.Focus();
    }

    private void PrintItems()
    {
        if (_checks.Count == 0 || listBox1 is null) return;
        button1.IsVisible = _checks[0] is CoreLocationListEntry { ItemLocation: not null };
        switch (_checks[0])
        {
            case CoreLocationListEntry { ItemLocation: not null } location:
                Title = "Select Item at " + location.Name;
                listBox1.ItemsSource = _controller.GetItemsForLocation(location, textBox1.Text, CoreResults);
                break;
            case CoreEntranceListEntry entrance:
                Title = "Select Destination of Entrance " + entrance.Name;
                listBox1.ItemsSource = _controller.GetEntranceDestinations(textBox1.Text);
                break;
            case CoreItemSelectionRequest:
                Title = "Select Item";
                listBox1.ItemsSource = _controller.GetItems(textBox1.Text);
                break;
            case CoreOptionListEntry option:
                Title = "Select Value for Option " + option.Name;
                listBox1.ItemsSource = option.Definition switch
                {
                    BooleanOptionDefinition => new[] { new CoreOptionValueChoice("False", new BooleanOptionValue(false)),
                        new CoreOptionValueChoice("True", new BooleanOptionValue(true)) }
                        .Where(x => CoreTrackerController.Matches(textBox1.Text, x.Name)).ToArray(),
                    ChoiceOptionDefinition choice => choice.Choices.Where(_controller.IsChoiceActive)
                        .Select(x => new CoreOptionValueChoice(x.Name, new ChoiceOptionValue(x.Value)))
                        .Where(x => CoreTrackerController.Matches(textBox1.Text, x.Name)).ToArray(),
                    _ => Array.Empty<CoreOptionValueChoice>(),
                };
                break;
            default:
                _checks.RemoveAt(0);
                WriteNextItem();
                break;
        }
    }

    internal void ApplySelection(bool empty = false)
    {
        if (_checks.Count == 0) return;
        switch (_checks[0])
        {
            case CoreLocationListEntry { ItemLocation: not null } location:
                if (!empty && listBox1.SelectedItem is not ItemObject) return;
                if (!empty && !_controller.GetItemsForLocation(location, pendingAssignments: CoreResults).Contains((ItemObject)listBox1.SelectedItem))
                { PrintItems(); return; }
                CoreResults.Add(new CoreLocationAssignment(location.ItemLocation, empty ? null : (ItemObject)listBox1.SelectedItem));
                break;
            case CoreEntranceListEntry entrance:
                if (listBox1.SelectedItem is not EntranceRandoDestination destination) return;
                CoreEntranceResults.Add(new CoreEntranceAssignment(entrance.EntranceRandoExit, destination));
                break;
            case CoreItemSelectionRequest:
                if (listBox1.SelectedItem is not ItemObject item) return;
                SelectedCoreItem = item;
                break;
            case CoreOptionListEntry option:
                if (listBox1.SelectedItem is not CoreOptionValueChoice choice) return;
                CoreOptionResults[option.Id] = choice.Value;
                break;
        }
        _checks.RemoveAt(0);
        WriteNextItem();
    }

    private void textBox1_TextChanged(object sender, TextChangedEventArgs e) => PrintItems();
    private void listBox1_DoubleClick(object sender, RoutedEventArgs e) => ApplySelection();
    private void button1_Click(object sender, RoutedEventArgs e) => ApplySelection(true);
    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}

public sealed record CoreLocationAssignment(LocationObject Location, ItemObject Item);
public sealed record CoreEntranceAssignment(EntranceRandoExit Entrance, EntranceRandoDestination Destination);
internal sealed record CoreItemSelectionRequest;
internal sealed record CoreOptionValueChoice(string Name, OptionValue Value)
{
    public override string ToString() => Name;
}
