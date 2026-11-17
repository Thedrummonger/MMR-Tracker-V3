using Avalonia.Controls;
using Avalonia.Interactivity;
using MMR_Tracker_Core;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Frontend;

public partial class PopoutPathfinder : Window
{
    private readonly CoreTrackerController _controller;
    private WorldPathfinderResult _pathfinderResult = new();

    public PopoutPathfinder(CoreTrackerController controller)
    {
        _controller = controller;
        InitializeComponent();
        RefreshAreas(controller, comboBox1, comboBox2);
        comboBox1.DropDownOpened += (_, _) => RefreshAreas(controller, comboBox1, comboBox2);
        comboBox2.DropDownOpened += (_, _) => RefreshAreas(controller, comboBox1, comboBox2);
        controller.StateChanged += ControllerChanged;
        Closed += (_, _) => controller.StateChanged -= ControllerChanged;
    }

    private void ControllerChanged() => RefreshAreas(_controller, comboBox1, comboBox2);

    public void NavigateTo(EntranceRandoArea area)
    {
        if (!comboBox2.Items.Cast<EntranceRandoArea>().Any(x => x.ID == area.ID))
            comboBox2.ItemsSource = comboBox2.Items.Cast<EntranceRandoArea>().Append(area).OrderBy(x => x.GetName()).ToArray();
        SelectArea(comboBox2, area);
    }

    private void btnFindpath_Click(object sender, RoutedEventArgs e)
    {
        if (comboBox1.SelectedItem is not EntranceRandoArea start || comboBox2.SelectedItem is not EntranceRandoArea destination || start.ID == destination.ID) return;
        _pathfinderResult = _controller.FindPaths(start, destination, _controller.UiOptions.ShowRedundantPathfinder);
        PrintPaths(_controller, _pathfinderResult, listBox1);
    }

    internal static void RefreshAreas(CoreTrackerController controller, ComboBox start, ComboBox end)
    {
        var selectedStart = start.SelectedItem as EntranceRandoArea;
        var selectedEnd = end.SelectedItem as EntranceRandoArea;
        start.ItemsSource = controller.GetPathfinderStartingAreas(controller.UiOptions.ShowMacroExitsPathfinder);
        end.ItemsSource = controller.GetPathfinderDestinationAreas(controller.UiOptions.ShowMacroExitsPathfinder);
        SelectArea(start, selectedStart);
        SelectArea(end, selectedEnd);
    }

    internal static void SelectArea(ComboBox comboBox, EntranceRandoArea area)
    {
        comboBox.SelectedItem = comboBox.Items.Cast<EntranceRandoArea>().FirstOrDefault(x => x.ID == area?.ID)
            ?? comboBox.Items.Cast<EntranceRandoArea>().FirstOrDefault();
    }

    private void Swap_Click(object sender, RoutedEventArgs e)
    {
        var start = comboBox1.SelectedItem as EntranceRandoArea;
        SelectArea(comboBox1, comboBox2.SelectedItem as EntranceRandoArea);
        SelectArea(comboBox2, start);
    }

    public static void PrintPaths(CoreTrackerController controller, WorldPathfinderResult result, ListBox pathFinderListBox, int focusIndex = -1)
    {
        FrontendUtils.ApplyFont(pathFinderListBox, controller.UiOptions);
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage)) { pathFinderListBox.ItemsSource = new[] { result.ErrorMessage }; return; }
        if (result.Paths.Count == 0)
        {
            pathFinderListBox.ItemsSource = result.SearchLimitReached ? new[] { "No Paths Found", "Path search time or work limit was reached.",
                "Not all paths were checked.", "Try disabling redundant paths in Tracker Options." } : new[] { "No Paths Found" };
            return;
        }
        var rows = new List<object>();
        var printedPaths = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < result.Paths.Count; index++)
        {
            var route = result.Paths[index];
            var stops = route.Steps.Where(x => controller.UiOptions.ShowMacroExitsPathfinder || controller.Runtime.Instance.ExitPool[x.Entrance.ID].IsTrackable)
                .Select(x => new CorePathfinderListEntry(index, $"{x.SourceArea.GetName()} => {x.Entrance.GetName()}", focusIndex > -1)).ToList();
            stops.Add(new CorePathfinderListEntry(index, route.DestinationArea.GetName(), focusIndex > -1));
            if (!printedPaths.Add(string.Join('|', stops.Select(x => x.Display))) || (focusIndex > -1 && index != focusIndex)) continue;
            rows.Add(new TrackerDivider("================================"));
            rows.Add(new CorePathfinderListEntry(index, $"Path {index + 1}: {stops.Count - 1} Stops"));
            rows.AddRange(stops);
        }
        pathFinderListBox.ItemsSource = rows;
    }

    private void LBPathFinder_DoubleClick(object sender, RoutedEventArgs e)
    {
        if (listBox1.SelectedItem is CorePathfinderListEntry path)
            PrintPaths(_controller, _pathfinderResult, listBox1, path.Focused ? -1 : path.Index);
    }
}

public sealed record CorePathfinderListEntry(int Index, string Display, bool Focused = false)
{
    public override string ToString() => Display;
}
