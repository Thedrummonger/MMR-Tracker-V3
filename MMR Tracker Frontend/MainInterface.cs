using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MMR_Tracker_Core;
using MMR_Tracker_Core.NetCode;
using MMR_Tracker_Core.TrackerObjects;
using CheckState = MMR_Tracker_Core.TrackerObjects.CheckState;

namespace MMR_Tracker_Frontend;

public partial class MainInterface : Window
{
    public CoreTrackerController CoreTracker { get; }
    private TrackerUiOptions CurrentUiOptions => CoreTracker.UiOptions;
    private HashSet<string> CoreCollapsedHeaders => CurrentUiOptions.MinimizedHeaders;
    private readonly TrackerLaunchOptions _launchOptions;
    private NetClient _networkForm;
    private readonly List<PopoutPathfinder> _pathfinderForms = [];
    private WorldPathfinderResult CorePathfinderResult = new();
    private TrackerView ViewFocus = TrackerView.Locations;
    private bool _closing;
    private bool _closePending;
    private bool _updating;
    private bool HasRandomizedEntrances => CoreTracker.IsLoaded && CoreTracker.GetEntrances().Count > 0;
    private bool HasNetworkSupport => CoreTracker.IsLoaded && CoreTracker.Extensions.ConnectionModulesForPack(CoreTracker.Pack).Count > 0;
    private bool ShowSeparateEntranceList => HasRandomizedEntrances && CurrentUiOptions.EntranceRandoFeatures;
    private enum TrackerView { Locations, Entrances, Checked }

    public MainInterface() : this([]) { }

    public MainInterface(string[] launchArguments, CoreTrackerController controller = null)
    {
        CoreTracker = controller ?? new CoreTrackerController();
        _launchOptions = TrackerLaunchOptions.Parse(launchArguments);
        InitializeComponent();
        foreach (var list in new[] { LBValidLocations, LBValidEntrances, LBCheckedLocations })
        {
            list.SelectionMode = SelectionMode.Multiple;
            list.ItemTemplate = new FuncDataTemplate<object>((entry, _) => CreateListRow(list, entry));
            list.DoubleTapped += async (_, _) => await HandleItemSelect(list.SelectedItems.Cast<object>().ToArray(),
                list == LBCheckedLocations ? CheckState.Unchecked : CheckState.Checked, listBox: list);
            list.AddHandler(PointerPressedEvent, LBValidLocations_MouseUp, RoutingStrategies.Tunnel);
            list.KeyDown += LB_KeyDown;
        }
        foreach (var search in new[] { TXTLocSearch, TXTEntSearch, TXTCheckedSearch })
        {
            search.TextChanged += (_, _) => PrintToListBox();
            search.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(search).Properties.IsMiddleButtonPressed) search.Text = string.Empty;
            };
        }
        CHKShowAll.IsCheckedChanged += (_, _) => PrintToListBox();
        foreach (var button in new[] { BTNSetItem, BTNSetEntrance })
        {
            var list = button == BTNSetItem ? LBValidLocations : LBValidEntrances;
            var menu = new ContextMenu();
            menu.Items.Add(FrontendUtils.Menu("Mark Only", () => HandleItemSelect(list.SelectedItems.Cast<object>().ToArray(), CheckState.Marked, true, list)));
            menu.Items.Add(FrontendUtils.Menu("UnMark Only", () => HandleItemSelect(list.SelectedItems.Cast<object>().ToArray(), CheckState.Unchecked, listBox: list)));
            button.ContextMenu = menu;
        }
        LBPathFinder.DoubleTapped += (_, _) =>
        {
            if (LBPathFinder.SelectedItem is CorePathfinderListEntry path)
                PopoutPathfinder.PrintPaths(CoreTracker, CorePathfinderResult, LBPathFinder, path.Focused ? -1 : path.Index);
        };
        CMBStart.DropDownOpened += (_, _) => UpdatePathfinderAreas();
        CMBEnd.DropDownOpened += (_, _) => UpdatePathfinderAreas();
        KeyDown += MainInterface_KeyDown;
        Closing += MainInterface_FormClosing;
        Opened += MainInterface_Load;
        FrontendInstanceCreation.ApplyUserPretLogic(this);
        UpdateUI();
    }

    private TextBlock CreateListRow(ListBox list, object entry)
    {
        var text = new TextBlock { Text = entry?.ToString() ?? string.Empty };
        var (state, starred, available, header) = entry switch
        {
            CoreLocationListEntry row => (row.State, row.IsStarred, row.Available, false),
            CoreEntranceListEntry row => (row.State, row.IsStarred, row.Available, false),
            CoreAreaHeader row => (CheckState.Marked, CoreCollapsedHeaders.Contains(CoreHeaderKey(list, row.AreaName)),
                !CoreCollapsedHeaders.Contains(CoreHeaderKey(list, row.AreaName)), true),
            _ => (CheckState.Checked, false, true, false),
        };
        if (starred) text.FontWeight = FontWeight.Bold;
        if ((header && starred) || (!available && state == CheckState.Marked && !starred))
            text.TextDecorations = TextDecorations.Strikethrough;
        if (CurrentUiOptions.WinformData.ShowEntryNameTooltip && entry is not (CoreAreaHeader or TrackerDivider))
            ToolTip.SetTip(text, text.Text);
        return text;
    }

    private async void MainInterface_Load(object sender, EventArgs e)
    {
        if (_launchOptions.SkipUpdateCheck) CurrentUiOptions.CheckForUpdate = false;
        if (!await DoUpdateCheck()) { _closing = true; Close(); return; }
        if (!string.IsNullOrWhiteSpace(_launchOptions.FilePath))
        {
            var path = Path.GetFullPath(_launchOptions.FilePath);
            if (Path.GetExtension(path).Equals(".mmrtsav", StringComparison.OrdinalIgnoreCase)) await LoadSAVFile(path);
            else await LoadCorePack(path);
        }
        ApplyLaunchOptions();
        if (_launchOptions.OpenNetwork) ShowNetworkForm();
    }

    private void ApplyLaunchOptions()
    {
        if (!CoreTracker.IsLoaded) return;
        var web = CurrentUiOptions.Web;
        var id = string.IsNullOrWhiteSpace(_launchOptions.NetworkModuleId) ? web.ModuleId : _launchOptions.NetworkModuleId;
        var module = CoreTracker.Extensions.ConnectionModulesForPack(CoreTracker.Pack)
            .FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (module is null) return;
        web.ModuleId = module.Id;
        if (!web.Connections.TryGetValue(module.Id, out var settings))
        {
            using var connection = CoreTracker.Extensions.CreateConnection(module, CoreTracker, action => action());
            web.Connections[module.Id] = settings = connection.Options;
        }
        if (!string.IsNullOrWhiteSpace(_launchOptions.ServerAddress)) settings.ServerAddress = _launchOptions.ServerAddress;
        if (_launchOptions.ServerPort is > 0 and <= 65535) settings.ServerPort = _launchOptions.ServerPort.Value;
        if (_launchOptions.PlayerId is > 0) settings.PlayerId = _launchOptions.PlayerId.Value;
        if (!string.IsNullOrWhiteSpace(_launchOptions.ArchipelagoGameName)) settings.GameName = _launchOptions.ArchipelagoGameName;
        if (!string.IsNullOrWhiteSpace(_launchOptions.ArchipelagoSlotName)) settings.SlotName = _launchOptions.ArchipelagoSlotName;
    }

    private async Task<bool> DoUpdateCheck()
    {
        var status = await Task.Run(() => TrackerUpdateManager.GetTrackerVersionStatus(CurrentUiOptions));
        if (_closing) return false;
        if (status.Status != TrackerUpdateStatus.Outdated) return true;
        var result = await TrackerDialog.Show(this,
            $"Your tracker version {TrackerUpdateManager.CurrentVersion} is out of Date. Would you like to download the latest version {status.LatestVersion.TagName}?\n\nCancel disables update checks.",
            "Tracker Out of Date", TrackerDialogResult.Yes, TrackerDialogResult.No, TrackerDialogResult.Cancel);
        if (result == TrackerDialogResult.Yes)
        {
            await Launcher.LaunchUriAsync(new Uri(status.LatestVersion.HtmlUrl));
            return false;
        }
        if (result == TrackerDialogResult.Cancel) TrackerUpdateManager.DisableUpdateChecks(CurrentUiOptions);
        return true;
    }

    private async void MainInterface_FormClosing(object sender, WindowClosingEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        if (_closePending) return;
        _closePending = true;
        try
        {
            if (!await PromptSave() || !await CloseNetworkForm(true)) return;
            foreach (var form in _pathfinderForms.ToArray()) form.Close();
            _closing = true;
            Close();
        }
        finally { _closePending = false; }
    }

    private async Task<bool> CloseNetworkForm(bool skipConfirmation = false)
    {
        if (_networkForm is null) return true;
        return await _networkForm.RequestCloseAsync(skipConfirmation);
    }

    public async Task<bool> PromptSave()
    {
        if (!CoreTracker.UnsavedChanges) return true;
        var result = await TrackerDialog.Show(this, "You have unsaved Changes. Would you Like to Save?", "Unsaved Changes",
            TrackerDialogResult.Yes, TrackerDialogResult.No, TrackerDialogResult.Cancel);
        if (result == TrackerDialogResult.No) return true;
        return result == TrackerDialogResult.Yes && await SaveTracker(false);
    }

    public async void NewToolStripMenuItem1_Click(object sender, RoutedEventArgs e)
    {
        if (!await PromptSave()) return;
        var path = await FrontendUtils.OpenFile(this, "Load Tracker Logic Pack", "Tracker Logic Pack|*.logicpack.json;*.json|All Files|*.*");
        if (path is not null) await LoadCorePack(path);
    }

    public async Task<bool> LoadCorePack(string path)
    {
        if (!await CloseNetworkForm()) return false;
        var result = CoreTracker.LoadPack(path);
        await ShowCoreError(result);
        if (!result.Success) return false;
        ClosePathfinders();
        InvalidateDynamicUserOptions();
        await ShowCoreWarnings(result);
        UpdateUI();
        return true;
    }

    private async void LoadToolStripMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (!await PromptSave()) return;
        var path = await FrontendUtils.OpenFile(this, "Load Tracker Save", "MMRT Save File|*.mmrtsav");
        if (path is not null) await LoadSAVFile(path);
    }

    public async Task LoadSAVFile(string path)
    {
        if (!await CloseNetworkForm()) return;
        var result = CoreTracker.LoadSave(path);
        await ShowCoreError(result);
        if (!result.Success) return;
        ClosePathfinders();
        InvalidateDynamicUserOptions();
        await ShowCoreWarnings(result);
        UpdateUI();
    }

    private async void SavetoolStripMenuItem1_Click(object sender, RoutedEventArgs e) => await SaveTracker(sender == SaveAsToolStripMenuItem);

    public async Task<bool> SaveTracker(bool saveAs)
    {
        if (!CoreTracker.IsLoaded) return false;
        var path = CoreTracker.CurrentSavePath;
        if (saveAs || !File.Exists(path)) path = await FrontendUtils.SaveFile(this, path);
        if (path is null) return false;
        var result = CoreTracker.Save(path);
        await ShowCoreError(result);
        UpdateUI();
        return result.Success;
    }

    private async void UndoRedo_Click(object sender, RoutedEventArgs e)
    {
        if (!CoreTracker.IsLoaded) return;
        await ShowCoreError(sender == undoToolStripMenuItem ? CoreTracker.Undo()
            : sender == redoToolStripMenuItem ? CoreTracker.Redo() : CoreTracker.Refresh());
        InvalidateDynamicUserOptions();
        UpdateUI();
    }

    private async void logicOptionsToolStripMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var previous = CoreTracker.CaptureState();
        var editor = new RandomizedStateEditor(CoreTracker);
        await editor.ShowDialog(this);
        if (editor.ChangesMade) CoreTracker.CommitExternalChanges(previous);
        InvalidateDynamicUserOptions();
        UpdateUI();
    }

    private async void miscOptionsToolStripMenuItem_Click(object sender, RoutedEventArgs e)
    {
        await new StaticOptionSelect(CoreTracker).ShowDialog(this);
        InvalidateDynamicUserOptions();
        UpdateUI();
    }

    private async void importSpoilerLogToolStripMenuItem_Click(object sender, RoutedEventArgs e)
    {
        CoreOperationResult result;
        if (CoreTracker.HasImportedSpoiler) result = CoreTracker.RemoveSpoilerImport();
        else
        {
            var path = await FrontendUtils.OpenFile(this, $"Import {CoreTracker.Pack.Name} Spoiler Log", CoreTracker.SpoilerFileFilter);
            if (path is null) return;
            result = CoreTracker.ImportSpoiler(path);
        }
        await ShowCoreError(result);
        await ShowCoreWarnings(result);
        InvalidateDynamicUserOptions();
        UpdateUI();
    }

    public void UpdateUI()
    {
        if (_updating) return;
        _updating = true;
        try
        {
            FormatMenuItems();
            SetTrackerTitle();
            AlignUIElements();
            if (!CoreTracker.IsLoaded) return;
            UpdatePathfinderAreas();
            UpdateDynamicUserOptions();
            PrintToListBox();
        }
        finally { _updating = false; }
    }

    public void SetTrackerTitle() => Title = !CoreTracker.IsLoaded ? "MMR Tracker"
        : $"{CoreTracker.Pack.Name} Tracker{(CoreTracker.UnsavedChanges ? "*" : "")}{(CoreTracker.Runtime.Instance.IsComplete ? " - Complete" : "")}";

    public void FormatMenuItems()
    {
        var loaded = CoreTracker.IsLoaded;
        OptionstoolStripMenuItem.IsVisible = toolsToolStripMenuItem.IsVisible = SavetoolStripMenuItem.IsVisible = loaded;
        SaveAsToolStripMenuItem.IsVisible = loaded && File.Exists(CoreTracker.CurrentSavePath);
        undoToolStripMenuItem.IsVisible = redoToolStripMenuItem.IsVisible = loaded && CurrentUiOptions.MaxUndo > 0;
        undoToolStripMenuItem.IsEnabled = CoreTracker.UndoCount > 0;
        redoToolStripMenuItem.IsEnabled = CoreTracker.RedoCount > 0;
        refreshToolStripMenuItem.IsVisible = loaded;
        importSpoilerLogToolStripMenuItem.IsVisible = loaded && CoreTracker.SupportsSpoilerImport;
        importSpoilerLogToolStripMenuItem.Header = CoreTracker.HasImportedSpoiler ? "Remove Spoiler Log" : "Import Spoiler Log";
        PathFinderToolStripMenuItem.IsVisible = loaded && CoreTracker.HasPathfinderGraph;
        netClientToolStripMenuItem.IsVisible = HasNetworkSupport;
        viewToolStripMenuItem.IsVisible = loaded && CurrentUiOptions.WinformData.UILayout == TrackerUiLayout.Compact;
        entrancesToolStripMenuItem.IsVisible = ShowSeparateEntranceList;
        locationsToolStripMenuItem.Icon = new TextBlock { Text = ViewFocus == TrackerView.Locations ? "✓" : "" };
        entrancesToolStripMenuItem.Icon = new TextBlock { Text = ViewFocus == TrackerView.Entrances ? "✓" : "" };
        checkedToolStripMenuItem.Icon = new TextBlock { Text = ViewFocus == TrackerView.Checked ? "✓" : "" };
    }

    public void AlignUIElements()
    {
        tlpMaster.IsVisible = CoreTracker.IsLoaded;
        if (!CoreTracker.IsLoaded) return;
        var layout = CurrentUiOptions.WinformData.UILayout;
        if (!ShowSeparateEntranceList && ViewFocus == TrackerView.Entrances) ViewFocus = TrackerView.Locations;
        var left = CurrentUiOptions.WinformData.ColumnSize;
        var top = CurrentUiOptions.WinformData.RowSize;
        tlpMaster.ColumnDefinitions[0].Width = new GridLength(left, GridUnitType.Star);
        tlpMaster.ColumnDefinitions[1].Width = new GridLength(100 - left, GridUnitType.Star);
        tlpMaster.RowDefinitions[0].Height = new GridLength(top, GridUnitType.Star);
        tlpMaster.RowDefinitions[1].Height = new GridLength(100 - top, GridUnitType.Star);
        Position(tlpLocations, 0, 0);
        Position(tlpEntrances, layout == TrackerUiLayout.Horizontal ? 1 : 0, layout == TrackerUiLayout.Horizontal ? 0 : 1);
        Position(tlpChecked, layout == TrackerUiLayout.Horizontal ? 0 : 1, layout == TrackerUiLayout.Horizontal ? 1 : 0);
        Position(tlpPathFinder, 1, 1);
        tlpLocations.IsVisible = tlpChecked.IsVisible = true;
        tlpEntrances.IsVisible = tlpPathFinder.IsVisible = ShowSeparateEntranceList;
        if (layout == TrackerUiLayout.Compact)
        {
            tlpMaster.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            tlpMaster.ColumnDefinitions[1].Width = new GridLength(0);
            tlpMaster.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
            tlpMaster.RowDefinitions[1].Height = new GridLength(0);
            foreach (var panel in new[] { tlpLocations, tlpEntrances, tlpChecked, tlpPathFinder }) Position(panel, 0, 0);
            tlpLocations.IsVisible = ViewFocus == TrackerView.Locations;
            tlpEntrances.IsVisible = ViewFocus == TrackerView.Entrances;
            tlpChecked.IsVisible = ViewFocus == TrackerView.Checked;
            tlpPathFinder.IsVisible = false;
        }
        else if (!ShowSeparateEntranceList)
        {
            if (layout == TrackerUiLayout.Horizontal)
            {
                tlpMaster.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
                tlpMaster.RowDefinitions[1].Height = new GridLength(0);
            }
            else
            {
                tlpMaster.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                tlpMaster.ColumnDefinitions[1].Width = new GridLength(0);
            }
        }
        static void Position(Control panel, int row, int column) { Grid.SetRow(panel, row); Grid.SetColumn(panel, column); }
    }

    public void PrintToListBox(List<ListBox> toUpdate = null)
    {
        if (!CoreTracker.IsLoaded) return;
        var lists = toUpdate ?? [LBValidLocations, LBValidEntrances, LBCheckedLocations];
        var states = lists.Select(list => (List: list,
            Selection: list.SelectedItems.Cast<object>().Select(EntryKey).ToHashSet(),
            Scroll: list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(),
            Offset: list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset ?? default)).ToArray();
        PrintCoreToListBox(lists);
        foreach (var state in states)
        {
            foreach (var item in state.List.Items.Cast<object>().Where(x => state.Selection.Contains(EntryKey(x)))) state.List.SelectedItems.Add(item);
            if (state.Scroll is not null) state.Scroll.Offset = state.Offset;
        }
    }

    private static string EntryKey(object entry) => entry switch
    {
        CoreLocationListEntry location => "Location:" + location.Key,
        CoreEntranceListEntry entrance => "Entrance:" + entrance.Id,
        CoreAreaHeader header => "Header:" + header.AreaName,
        _ => entry?.GetType().Name + ":" + entry,
    };

    public Task HandleItemSelect(IEnumerable<object> items, CheckState state, bool enforceMarkAction = false, object listBox = null)
        => HandleCoreItemSelect(items, state, enforceMarkAction, listBox as ListBox);

    private async void BTNSetItem_Click(object sender, RoutedEventArgs e)
    {
        var list = sender == BTNSetItem ? LBValidLocations : LBValidEntrances;
        await HandleItemSelect(list.SelectedItems.Cast<object>().ToArray(), CheckState.Marked, listBox: list);
    }

    private async void LBValidLocations_MouseUp(object sender, PointerPressedEventArgs e)
    {
        var list = (ListBox)sender;
        var container = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (container?.DataContext is not object item) return;
        var pointer = e.GetCurrentPoint(list).Properties;
        if (!pointer.IsRightButtonPressed && !pointer.IsMiddleButtonPressed) return;
        if (!list.SelectedItems.Contains(item))
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) list.SelectedItems.Clear();
            list.SelectedItems.Add(item);
        }
        e.Handled = true;
        if (pointer.IsRightButtonPressed) { BuildCoreContextMenu(list); return; }
        if (item is CoreAreaHeader header)
        {
            var key = CoreHeaderKey(list, header.AreaName);
            if (!CoreCollapsedHeaders.Add(key)) CoreCollapsedHeaders.Remove(key);
            CoreTracker.MarkUiOptionsChanged();
            PrintToListBox([list]);
            SetTrackerTitle();
        }
        else await HandleItemSelect(list.SelectedItems.Cast<object>().ToArray(), CheckState.Marked, listBox: list);
    }

    private async void MainInterface_KeyDown(object sender, KeyEventArgs e)
    {
        var command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (command && e.Key == Key.S) { e.Handled = true; await SaveTracker(e.KeyModifiers.HasFlag(KeyModifiers.Shift)); }
        else if (command && e.Key == Key.O) { e.Handled = true; LoadToolStripMenuItem_Click(this, new RoutedEventArgs()); }
        else if (command && e.Key == Key.Z) { e.Handled = true; UndoRedo_Click(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? redoToolStripMenuItem : undoToolStripMenuItem, new RoutedEventArgs()); }
        else if (command && e.Key == Key.Y) { e.Handled = true; UndoRedo_Click(redoToolStripMenuItem, new RoutedEventArgs()); }
        else if (e.Key == Key.F5) { e.Handled = true; UndoRedo_Click(refreshToolStripMenuItem, new RoutedEventArgs()); }
    }

    private void LB_KeyDown(object sender, KeyEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        var size = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 5 : 1;
        if (e.Key == Key.A) ((ListBox)sender).SelectAll();
        else if (e.Key == Key.Left) CurrentUiOptions.SetColumnSize(CurrentUiOptions.WinformData.ColumnSize - size);
        else if (e.Key == Key.Right) CurrentUiOptions.SetColumnSize(CurrentUiOptions.WinformData.ColumnSize + size);
        else if (e.Key == Key.Up) CurrentUiOptions.SetRowSize(CurrentUiOptions.WinformData.RowSize - size);
        else if (e.Key == Key.Down) CurrentUiOptions.SetRowSize(CurrentUiOptions.WinformData.RowSize + size);
        else return;
        e.Handled = true;
        CoreTracker.MarkUiOptionsChanged();
        AlignUIElements();
        SetTrackerTitle();
    }

    private void ViewToolStripMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ViewFocus = sender == entrancesToolStripMenuItem ? TrackerView.Entrances : sender == checkedToolStripMenuItem ? TrackerView.Checked : TrackerView.Locations;
        UpdateUI();
    }

    private void HeaderLabel_Click(object sender, PointerPressedEventArgs e)
    {
        if (CurrentUiOptions.WinformData.UILayout != TrackerUiLayout.Compact) return;
        ViewFocus = ViewFocus == TrackerView.Locations ? ShowSeparateEntranceList ? TrackerView.Entrances : TrackerView.Checked
            : ViewFocus == TrackerView.Entrances ? TrackerView.Checked : TrackerView.Locations;
        UpdateUI();
    }

    private void UpdatePathfinderAreas()
    {
        PopoutPathfinder.RefreshAreas(CoreTracker, CMBStart, CMBEnd);
    }

    private void BTNFindPath_Click(object sender, RoutedEventArgs e)
    {
        if (CMBStart.SelectedItem is not EntranceRandoArea start || CMBEnd.SelectedItem is not EntranceRandoArea end || start.ID == end.ID) return;
        CorePathfinderResult = CoreTracker.FindPaths(start, end, CurrentUiOptions.ShowRedundantPathfinder);
        PopoutPathfinder.PrintPaths(CoreTracker, CorePathfinderResult, LBPathFinder);
    }

    private void lblSwapPathfinder_Click(object sender, RoutedEventArgs e)
    {
        var start = CMBStart.SelectedItem as EntranceRandoArea;
        PopoutPathfinder.SelectArea(CMBStart, CMBEnd.SelectedItem as EntranceRandoArea);
        PopoutPathfinder.SelectArea(CMBEnd, start);
    }

    private void NavigatePathfinderToArea(EntranceRandoArea area)
    {
        UpdatePathfinderAreas();
        if (!CMBEnd.Items.Cast<EntranceRandoArea>().Any(x => x.ID == area.ID))
            CMBEnd.ItemsSource = CMBEnd.Items.Cast<EntranceRandoArea>().Append(area).OrderBy(x => x.GetName()).ToArray();
        PopoutPathfinder.SelectArea(CMBEnd, area);
        if (CurrentUiOptions.WinformData.UILayout == TrackerUiLayout.Compact || !ShowSeparateEntranceList)
            OpenPathfinder(area);
    }

    private void PathFinderToolStripMenuItem_Click(object sender, RoutedEventArgs e) => OpenPathfinder();
    private void OpenPathfinder(EntranceRandoArea destination = null)
    {
        var form = new PopoutPathfinder(CoreTracker);
        _pathfinderForms.Add(form);
        form.Closed += (_, _) => _pathfinderForms.Remove(form);
        form.Show(this);
        if (destination is not null) form.NavigateTo(destination);
    }

    private void ClosePathfinders()
    {
        foreach (var form in _pathfinderForms.ToArray()) form.Close();
        CorePathfinderResult = new();
        LBPathFinder.ItemsSource = null;
    }

    private void netClientToolStripMenuItem_Click(object sender, RoutedEventArgs e) => ShowNetworkForm();
    private void ShowNetworkForm()
    {
        if (!HasNetworkSupport) return;
        if (_networkForm is null)
        {
            _networkForm = new NetClient(this, CoreTracker);
            _networkForm.Show(this);
        }
        else _networkForm.Activate();
    }

    public void NetworkFormClosed(NetClient form) { if (ReferenceEquals(_networkForm, form)) _networkForm = null; }

    internal Task ShowCoreError(CoreOperationResult result) => result.Success ? Task.CompletedTask
        : TrackerDialog.Show(this, result.ErrorMessage, "Tracker");

    private Task ShowCoreWarnings(CoreOperationResult result) => !result.Success || result.Warnings.Count == 0 ? Task.CompletedTask
        : TrackerDialog.Show(this, string.Join(Environment.NewLine, result.Warnings.Take(20)) +
            (result.Warnings.Count > 20 ? $"\n\n...and {result.Warnings.Count-20} more." : ""), "Tracker Warnings");

    private string CoreHeaderKey(ListBox list, string areaName) =>
        $"{areaName}:::{(list == LBCheckedLocations ? TrackerDisplayList.Checked : list == LBValidEntrances ? TrackerDisplayList.Entrances : TrackerDisplayList.Locations)}";
}
