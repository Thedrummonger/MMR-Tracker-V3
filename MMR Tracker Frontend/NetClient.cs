using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MMR_Tracker_Core.NetCode;

namespace MMR_Tracker_Frontend;

public partial class NetClient : Window
{
    private readonly MainInterface _parent;
    private readonly CoreTrackerController _controller;
    private ITrackerConnectionModule _module;
    private TrackerConnection _connection;
    private bool _loading;
    private bool _busy;
    private bool _closed;
    private bool _closing;
    private bool _closePending;
    private string _seedEditorState;

    public IReadOnlyList<TrackerArchipelagoHint> ArchipelagoRemoteHints => (_connection as ArchipelagoConnection)?.RemoteHints ?? [];

    public NetClient(MainInterface parent, CoreTrackerController controller)
    {
        _parent = parent;
        _controller = controller;
        InitializeComponent();
        _controller.SpoilerImportRequested = RequestSpoilerImportAsync;
        cmbGameType.ItemTemplate = FrontendUtils.TextTemplate<ITrackerConnectionModule>(x => x.Name);
        cmbGameType.SelectionChanged += (_, _) => { if (!_loading) SelectModule(); };
        foreach (var text in new[] { txtServerAddress, txtPassword, txtGameName, txtSlotID })
            text.TextChanged += (_, _) => SaveOptions();
        foreach (var numeric in new[] { nudPort, nudPlayer }) numeric.ValueChanged += (_, _) => SaveOptions();
        foreach (var check in new[] { chkRecieveData, chkSendData, chkProcessData, chkAllowCheck })
            check.IsCheckedChanged += (_, _) => { SaveOptions(); UpdateUI(); };
        chkShowPass.IsCheckedChanged += (_, _) => UpdateUI();
        KeyDown += NetClient_KeyDown;
        Closing += NetClient_FormClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            _controller.SpoilerImportRequested = null;
            _parent.NetworkFormClosed(this);
            _parent.UpdateUI();
        };
        NetClient_Load();
    }

    private async Task<bool> RequestSpoilerImportAsync(string reason)
    {
        if (await TrackerDialog.Show(this, reason, "Import seed to connect", TrackerDialogResult.OK, TrackerDialogResult.Cancel) != TrackerDialogResult.OK) return false;
        var path = await FrontendUtils.OpenFile(this, "Import seed to connect", _controller.SpoilerFileFilter);
        if (path is null) return false;
        var result = _controller.ImportSpoiler(path);
        if (!result.Success) await TrackerDialog.Show(this, result.ErrorMessage, "Could not import seed");
        else if (result.Warnings.Count > 0) await TrackerDialog.Show(this, string.Join(Environment.NewLine, result.Warnings), "Seed import");
        return result.Success;
    }

    private void NetClient_Load()
    {
        _loading = true;
        var modules = _controller.Extensions.ConnectionModulesForPack(_controller.Pack).ToArray();
        cmbGameType.ItemsSource = modules;
        cmbGameType.SelectedItem = modules.FirstOrDefault(x => x.Id == _controller.UiOptions.Web.ModuleId) ?? modules.FirstOrDefault();
        _loading = false;
        SelectModule();
    }

    private void SelectModule()
    {
        SaveOptions();
        ReleaseConnection();
        _module = cmbGameType.SelectedItem as ITrackerConnectionModule;
        if (_module is null) { UpdateUI(); return; }
        _connection = _controller.Extensions.CreateConnection(_module, _controller, Dispatch);
        if (_controller.UiOptions.Web.Connections.TryGetValue(_module.Id, out var saved)) _connection.Options = saved;
        var settings = _connection.Options;
        _controller.Connection = _connection;
        _connection.Log += PrintToConsole;
        _connection.Changed += ClientChanged;
        _loading = true;
        txtServerAddress.Text = settings.ServerAddress;
        nudPort.Value = Math.Clamp(settings.ServerPort, 1, 65535);
        nudPlayer.Value = Math.Max(1, settings.PlayerId);
        txtPassword.Text = settings.Password;
        txtGameName.Text = settings.GameName;
        txtSlotID.Text = settings.SlotName;
        chkRecieveData.IsChecked = settings.ReceiveData;
        chkSendData.IsChecked = settings.SendData;
        chkProcessData.IsChecked = settings.AutoProcessData;
        chkAllowCheck.IsChecked = settings.AllowLocationChecking;
        _loading = false;
        SaveOptions();
        UpdateUI();
    }

    private void ReleaseConnection()
    {
        if (_connection is null) return;
        _connection.Log -= PrintToConsole;
        _connection.Changed -= ClientChanged;
        _controller.Connection = null;
        _connection.Dispose();
        _connection = null;
    }

    public async Task<bool> RequestCloseAsync(bool skipConfirmation = false)
    {
        if (_closed) return true;
        if (_busy || _closePending) return false;
        _closePending = true;
        try
        {
            if (_connection?.IsConnected == true && !skipConfirmation && await TrackerDialog.Show(this,
                "Closing this window will disable the active connection. Are you sure?", "Close Web Connection",
                TrackerDialogResult.Yes, TrackerDialogResult.No) != TrackerDialogResult.Yes) return false;
            SaveOptions();
            ReleaseConnection();
            _closing = true;
            Close();
            return true;
        }
        finally { _closePending = false; }
    }

    private async void NetClient_FormClosing(object sender, WindowClosingEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        await RequestCloseAsync();
    }

    private void Dispatch(Action action)
    {
        if (_closed) return;
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(() => { if (!_closed) action(); });
    }

    private void UpdateUI()
    {
        if (_loading || _closed) return;
        cmbGameType.IsEnabled = !_busy && _connection?.IsConnected != true;
        SetControl(TrackerConnectionControl.Connect, btnConnect, _connection?.IsConnected == true ? "Disconnect" : "Connect");
        SetControl(TrackerConnectionControl.ServerAddress, txtServerAddress, "Server Address:", label2);
        SetControl(TrackerConnectionControl.ServerPort, nudPort, "Port:", label3);
        SetControl(TrackerConnectionControl.PlayerId, nudPlayer, "Player ID", label5);
        SetControl(TrackerConnectionControl.Password, txtPassword, "Password", label6);
        SetControl(TrackerConnectionControl.GameName, txtGameName, "Game Name", label10);
        SetControl(TrackerConnectionControl.SlotName, txtSlotID, "Slot Name", label11);
        SetControl(TrackerConnectionControl.ReceiveData, chkRecieveData, "Process data from server");
        SetControl(TrackerConnectionControl.SendData, chkSendData, "Send data to server");
        SetControl(TrackerConnectionControl.AutoProcessData, chkProcessData, "Process data Automatically");
        SetControl(TrackerConnectionControl.AllowLocationChecking, chkAllowCheck, "Allow Checking Locations");
        SetControl(TrackerConnectionControl.ProcessData, btnProcessData, "Process Data");
        SetControl(TrackerConnectionControl.Chat, txtChatMessage);
        SetControl(TrackerConnectionControl.Chat, btnSendChat, "Send");
        chkShowPass.IsVisible = _connection?.GetControlState(TrackerConnectionControl.Password) != ConnectionControlState.Hidden;
        txtPassword.RevealPassword = chkShowPass.IsChecked == true;
    }

    private void SetControl(TrackerConnectionControl kind, Control control, string defaultText = null, TextBlock label = null)
    {
        var state = _connection?.GetControlState(kind) ?? ConnectionControlState.Disabled;
        control.IsVisible = state != ConnectionControlState.Hidden;
        control.IsEnabled = !_busy && state == ConnectionControlState.Enabled;
        if (label is not null) label.IsVisible = control.IsVisible;
        var caption = _connection?.GetControlLabel(kind) ?? defaultText;
        if (caption is null) return;
        if (control is ContentControl content) content.Content = caption;
        else if (label is not null) label.Text = caption;
    }

    private void ClientChanged()
    {
        if (_closed) return;
        UpdateUI();
        var world = _controller.Runtime.World;
        var state = world is null ? null : JsonSerializer.Serialize(new { world.Configuration, Facts = world.ResolvedFacts.Values });
        if (_seedEditorState != state)
        {
            _seedEditorState = state;
            _parent.InvalidateDynamicUserOptions();
        }
        _parent.UpdateUI();
    }

    private void PrintToConsole(string message)
    {
        if (_closed) return;
        lbConsole.Items.Add(message);
        lbConsole.ScrollIntoView(message);
    }

    private void SaveOptions()
    {
        if (_loading || _closed || _connection is null || _module is null) return;
        var settings = _connection.Options;
        settings.ServerAddress = txtServerAddress.Text?.Trim() ?? string.Empty;
        settings.ServerPort = (int)(nudPort.Value ?? 1);
        settings.PlayerId = (int)(nudPlayer.Value ?? 1);
        settings.Password = txtPassword.Text ?? string.Empty;
        settings.GameName = txtGameName.Text?.Trim() ?? string.Empty;
        settings.SlotName = txtSlotID.Text?.Trim() ?? string.Empty;
        settings.ReceiveData = chkRecieveData.IsChecked == true;
        settings.SendData = chkSendData.IsChecked == true;
        settings.AutoProcessData = chkProcessData.IsChecked == true;
        settings.AllowLocationChecking = chkAllowCheck.IsChecked == true;
        _controller.UiOptions.Web.ModuleId = _module.Id;
        _controller.UiOptions.Web.Connections[_module.Id] = settings;
        _connection.OptionsChanged();
        try { TrackerUiOptionsStore.Write(_controller.UiOptions); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { PrintToConsole(error.Message); }
    }

    private async Task RunCommandAsync(Func<Task> command)
    {
        if (_busy) return;
        _busy = true;
        UpdateUI();
        try { await command(); }
        catch (Exception error) { PrintToConsole(error.GetBaseException().Message); }
        finally { _busy = false; ClientChanged(); }
    }

    private async void btnConnect_Click(object sender, RoutedEventArgs e)
    {
        if (_connection is null || !btnConnect.IsEnabled) return;
        SaveOptions();
        await RunCommandAsync(_connection.IsConnected ? _connection.DisconnectAsync : _connection.ConnectAsync);
    }

    private async void btnProcessData_Click(object sender, RoutedEventArgs e)
    {
        if (_connection is null || !btnProcessData.IsEnabled) return;
        await RunCommandAsync(() => { _connection.ProcessData(); return Task.CompletedTask; });
    }

    private async void btnSendChat_Click(object sender, RoutedEventArgs e)
    {
        var message = txtChatMessage.Text?.Trim() ?? string.Empty;
        if (_connection is null || !btnSendChat.IsEnabled || message.Length == 0) return;
        await RunCommandAsync(() => _connection.SendChatAsync(message));
        txtChatMessage.Text = string.Empty;
    }

    private void NetClient_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (txtChatMessage.IsKeyboardFocusWithin || btnSendChat.IsKeyboardFocusWithin) btnSendChat_Click(sender, new RoutedEventArgs());
        else if (_connection?.IsConnected != true) btnConnect_Click(sender, new RoutedEventArgs());
        e.Handled = true;
    }
}
