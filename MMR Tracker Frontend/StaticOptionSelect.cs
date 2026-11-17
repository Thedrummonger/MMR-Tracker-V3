using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace MMR_Tracker_Frontend;

public partial class StaticOptionSelect : Window
{
    private readonly TrackerUiOptions TempOptionFile;
    private readonly CoreTrackerController _CoreController;

    public StaticOptionSelect(CoreTrackerController controller)
    {
        _CoreController = controller;
        TempOptionFile = controller.UiOptions.Copy();
        InitializeComponent();
        PopulateOptions();
    }

    private void PopulateOptions()
    {
        panel1.Children.Clear();
        Toggle("Check for Updates", TempOptionFile.CheckForUpdate, x => TempOptionFile.CheckForUpdate = x,
            "Check for new releases when the tracker starts.");
        var layout = new ComboBox { ItemsSource = Enum.GetValues<TrackerUiLayout>(), SelectedItem = TempOptionFile.WinformData.UILayout };
        layout.SelectionChanged += (_, _) => TempOptionFile.SetUILayout((TrackerUiLayout)layout.SelectedItem);
        Row("UI Layout", layout, "Vertical: Locations / Entrances above Checked / Pathfinder. Horizontal: Locations / Checked above Entrances / Pathfinder. Compact: one list selected through View.");
        Number("Column Size", (decimal)TempOptionFile.WinformData.ColumnSize, 20, 80, x => TempOptionFile.SetColumnSize((float)x), "Percentage occupied by the left column.");
        Number("Row Size", (decimal)TempOptionFile.WinformData.RowSize, 20, 80, x => TempOptionFile.SetRowSize((float)x), "Percentage occupied by the top row.");
        Number("Max Undo Actions", TempOptionFile.MaxUndo, 0, int.MaxValue, x => TempOptionFile.SetMaxUndos((int)x), "Maximum retained undo states. Zero disables undo.");
        Toggle("Show Unavailable Marked", TempOptionFile.ShowUnavailableMarkedLocations, x => TempOptionFile.ShowUnavailableMarkedLocations = x,
            "Display marked locations even when they are not logically reachable.");
        Toggle("Separate Unavailable Marked", TempOptionFile.SeperateUnavailableMarkedLocations, x => TempOptionFile.SeperateUnavailableMarkedLocations = x,
            "Group unavailable marked entries below reachable entries.");
        Toggle("Show Entrance List", TempOptionFile.EntranceRandoFeatures, x => TempOptionFile.EntranceRandoFeatures = x,
            "Show a separate entrance list. Otherwise entrances appear with locations.");
        Toggle("Couple Entrances", TempOptionFile.AutoCheckCoupleEntrances, x => TempOptionFile.AutoCheckCoupleEntrances = x,
            "Automatically check paired entrances. Disable for decoupled entrances.");
        Toggle("Pathfinder Unrandomized Exits", TempOptionFile.ShowMacroExitsPathfinder, x => TempOptionFile.ShowMacroExitsPathfinder = x,
            "Show unrandomized exits as well as randomized entrances in paths.");
        Toggle("Pathfinder Redundant Paths", TempOptionFile.ShowRedundantPathfinder, x => TempOptionFile.ShowRedundantPathfinder = x,
            "Include longer alternative paths. The core still applies its search limits.");
        Toggle("ToolTips", TempOptionFile.WinformData.ShowEntryNameTooltip, x => TempOptionFile.WinformData.ShowEntryNameTooltip = x,
            "Show the complete entry text when hovering over a tracker row.");
        Toggle("Compressed Save File", TempOptionFile.CompressSave, x => TempOptionFile.CompressSave = x,
            "Compress saves to reduce file size.");
        Toggle("Hints Mark Items", TempOptionFile.CheckHintMarkItem, x => TempOptionFile.CheckHintMarkItem = x,
            "Use recorded hints to mark the corresponding items.");
        var font = FrontendUtils.GetFont(TempOptionFile);
        Number("Font Size", (decimal)(font.Size * 72 / 96), 6, 200, x => UpdateFont(null, (double)x), "Tracker list font size in points.");
        var fonts = FontManager.Current.SystemFonts.Select(x => x.Name).Append(font.Family.Name).Distinct().OrderBy(x => x).ToArray();
        var family = new ComboBox { ItemsSource = fonts, SelectedItem = font.Family.Name, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        family.SelectionChanged += (_, _) => UpdateFont(family.SelectedItem as string, null);
        Row("Font Family", family, "Font used by tracker lists.");
        UpdateFontPreview();
    }

    private void Row(string description, Control editor, string tooltip)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("24,210,*") };
        var help = new TextBlock { Text = "?", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        ToolTip.SetTip(help, tooltip);
        var label = new TextBlock { Text = description, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        Grid.SetColumn(editor, 2);
        row.Children.Add(help); row.Children.Add(label); row.Children.Add(editor);
        panel1.Children.Add(row);
    }

    private void Toggle(string name, bool value, Action<bool> changed, string tooltip)
    {
        var check = new CheckBox { IsChecked = value };
        check.IsCheckedChanged += (_, _) => changed(check.IsChecked == true);
        Row(name, check, tooltip);
    }

    private void Number(string name, decimal value, decimal minimum, decimal maximum, Action<decimal> changed, string tooltip)
    {
        var numeric = new NumericUpDown { Minimum = minimum, Maximum = maximum, Value = Math.Clamp(value, minimum, maximum), FormatString = "0", Increment = 1 };
        numeric.ValueChanged += (_, _) => { if (numeric.Value is decimal number) changed(number); };
        Row(name, numeric, tooltip);
    }

    private void UpdateFont(string family, double? size)
    {
        var font = FrontendUtils.GetFont(TempOptionFile);
        TempOptionFile.SetFont($"{family ?? font.Family.Name}, {(size ?? font.Size * 72 / 96).ToString(CultureInfo.InvariantCulture)}pt");
        UpdateFontPreview();
    }

    private void UpdateFontPreview()
    {
        var font = FrontendUtils.GetFont(TempOptionFile);
        richTextBox1.FontFamily = font.Family;
        richTextBox1.FontSize = font.Size;
    }

    private void Button_Apply_To_Current(object sender, RoutedEventArgs e)
    {
        _CoreController.UiOptions = TempOptionFile;
        _CoreController.MarkUiOptionsChanged();
        Close();
    }

    private async void Button_Set_Default(object sender, RoutedEventArgs e)
    {
        try { TrackerUiOptionsStore.Write(TempOptionFile); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { await TrackerDialog.Show(this, error.Message, "Tracker Options"); }
    }

    private void Button_ResetFont(object sender, RoutedEventArgs e)
    {
        TempOptionFile.SetFont(FrontendUtils.DefaultFont);
        PopulateOptions();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
