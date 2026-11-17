using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.NetCode;

public sealed class WebServerConnection : TrackerConnection
{
    private readonly WebServerConnector client;
    private readonly TrackerNetworkMode mode;

    public WebServerConnection(ITrackerConnectionHost host, Action<Action> dispatch, TrackerNetworkMode mode)
        : base(host, dispatch)
    {
        this.mode = mode;
        client = new WebServerConnector(() => host.Runtime, host.Pack,
            action => host.StateChanged += action,
            action => host.StateChanged -= action, dispatch);
        client.Log += WriteLog;
        client.Changed += NotifyChanged;
    }

    public override bool IsConnected => client.IsConnected;
    public TrackerNetworkMode Mode => mode;
    public string PlayerId => client.PlayerId;
    public bool HasStagedData => client.HasStagedData;
    public TrackerWebConnectionResult? LastConnectionResult { get; private set; }

    public override ConnectionControlState GetControlState(TrackerConnectionControl control)
    {
        if (control is TrackerConnectionControl.GameName or TrackerConnectionControl.SlotName)
            return ConnectionControlState.Hidden;
        if (control == TrackerConnectionControl.AllowLocationChecking)
            return mode == TrackerNetworkMode.Coop ? ConnectionControlState.Enabled : ConnectionControlState.Hidden;
        var enabled = control switch
        {
            TrackerConnectionControl.Connect => true,
            TrackerConnectionControl.ProcessData => IsConnected && client.HasStagedData,
            TrackerConnectionControl.Chat => IsConnected,
            _ => !IsConnected,
        };
        return enabled ? ConnectionControlState.Enabled : ConnectionControlState.Disabled;
    }

    public override void OptionsChanged()
    {
        var allowChanged = client.AllowLocationChecking != Options.AllowLocationChecking;
        client.ReceiveData = Options.ReceiveData;
        client.SendData = Options.SendData;
        client.AutoProcessData = Options.AutoProcessData;
        client.AllowLocationChecking = Options.AllowLocationChecking;
        if (allowChanged && Options.AutoProcessData) ProcessData();
    }

    public override async Task ConnectAsync()
    {
        OptionsChanged();
        var result = LastConnectionResult = await client.ConnectAsync(Options.ServerAddress, Options.ServerPort,
            Options.PlayerId, mode, Options.Password);
        if (!result.Success) WriteLog($"Connection failed: {result.ErrorMessage}");
        else
        {
            _ = client.ListenAsync();
            WriteLog($"Connected players: {result.ConnectedPlayers.Count}");
        }
        NotifyChanged();
    }

    public override Task DisconnectAsync() => client.DisconnectAsync();
    public override void ProcessData() => client.ProcessStagedData();
    public override InstanceUpdateResult RestoreState(InstanceContainer runtime) => client.RestoreState(runtime);
    public override async Task SendChatAsync(string message)
    {
        WriteLog($"Player {client.PlayerId} (You): {message}");
        await client.SendChatAsync(message);
    }

    public override void Dispose()
    {
        client.Log -= WriteLog;
        client.Changed -= NotifyChanged;
        client.Dispose();
    }
}
