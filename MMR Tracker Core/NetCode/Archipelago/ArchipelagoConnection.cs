using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.NetCode;

public sealed class ArchipelagoConnectionModule : ITrackerConnectionModule
{
    public string Id => "archipelago";
    public string Name => "Archipelago";
    public bool Supports(LogicPackDefinition pack) => true;
    public TrackerConnection Create(ITrackerConnectionHost host, Action<Action> dispatch) =>
        new ArchipelagoConnection(host, dispatch);
}

public sealed class ArchipelagoConnection : TrackerConnection
{
    private ArchipelagoConnector? client;
    private string? sessionId;
    public IReadOnlyList<TrackerArchipelagoHint> RemoteHints { get; private set; } = [];
    public TrackerArchipelagoSnapshot? LastSnapshot { get; private set; }
    public string? LastError { get; private set; }
    public bool HasStagedData => client?.HasStagedData == true;
    public event Action<TrackerArchipelagoConnected>? Connected;

    public ArchipelagoConnection(ITrackerConnectionHost host, Action<Action> dispatch) : base(host, dispatch)
    {
        Options.ServerPort = 38281;
    }

    public override bool IsConnected => client?.IsConnected == true;
    public override bool ManagesLocation(LocationObject location) => client?.IsActiveRoomLocation(location) == true;

    public override ConnectionControlState GetControlState(TrackerConnectionControl control)
    {
        if (control is TrackerConnectionControl.PlayerId or TrackerConnectionControl.SendData
            or TrackerConnectionControl.AllowLocationChecking)
            return ConnectionControlState.Hidden;
        var enabled = control switch
        {
            TrackerConnectionControl.Connect => true,
            TrackerConnectionControl.ProcessData => IsConnected && client!.HasStagedData,
            TrackerConnectionControl.Chat => IsConnected,
            _ => !IsConnected,
        };
        return enabled ? ConnectionControlState.Enabled : ConnectionControlState.Disabled;
    }

    public override async Task ConnectAsync()
    {
        Dispose();
        var result = await ArchipelagoConnector.ConnectAsync(new TrackerArchipelagoConnectionOptions
        {
            ServerAddress = Options.ServerAddress, ServerPort = Options.ServerPort,
            GameName = Options.GameName, SlotName = Options.SlotName, Password = Options.Password,
        });
        if (!result.Success || result.Client is null)
        {
            LastError = result.ErrorMessage;
            WriteLog($"Archipelago connection failed: {LastError}");
            NotifyChanged();
            return;
        }
        var source = result.Client;
        client = source;
        OptionsChanged();
        source.StagedDataChanged += NotifyChanged;
        source.MessageReceived += WriteLog;
        source.TransportError += error => { WriteLog($"Archipelago transport: {error.Message}"); NotifyChanged(); };
        WriteLog($"Connected to Archipelago as {Options.SlotName}.");
        try
        {
            var initial = await Task.Run(() => Options.ReceiveData
                ? source.TakeStagedSnapshot(force: true)! : source.CaptureSnapshot());
            ApplySnapshot(initial, Options.ReceiveData);
        }
        catch (Exception error)
        {
            LastError = error.GetBaseException().Message;
            WriteLog($"Archipelago data failed: {LastError}");
        }
        if (LastError is not null)
        {
            source.Dispose();
            client = null;
            NotifyChanged();
            return;
        }
        source.SnapshotReady += snapshot => Dispatch(() =>
        {
            if (ReferenceEquals(client, source) && source.IsConnected) ApplySnapshot(snapshot);
        });
        NotifyChanged();
    }

    public override Task DisconnectAsync()
    {
        Dispose();
        NotifyChanged();
        return Task.CompletedTask;
    }

    public override void OptionsChanged()
    {
        if (client is null) return;
        client.ReceiveData = Options.ReceiveData;
        client.AutoProcessData = Options.AutoProcessData;
    }

    public override void ProcessData() => client?.ProcessStagedData();

    public override InstanceUpdateResult RestoreState(InstanceContainer runtime)
    {
        if (!IsConnected || LastSnapshot is not { } snapshot) return base.RestoreState(runtime);
        var result = TrackerArchipelagoStateApplier.Apply(runtime, snapshot, sessionId);
        return result.Success
            ? base.RestoreState(runtime)
            : result;
    }

    public override async Task SendChatAsync(string message)
    {
        if (client is null) return;
        WriteLog($"You: {message}");
        await client.SayAsync(message);
    }

    private void ApplySnapshot(TrackerArchipelagoSnapshot snapshot, bool applyNetworkData = true)
    {
        try
        {
            var id = !string.IsNullOrWhiteSpace(snapshot.Seed)
                ? snapshot.Seed : $"{snapshot.GameName}:{snapshot.Team}:{snapshot.LocalPlayer}";
            var update = new TrackerArchipelagoConnected(Host.Pack, Host.Runtime, snapshot);
            if (sessionId != id) Connected?.Invoke(update);
            if (applyNetworkData)
            {
                var applied = TrackerArchipelagoStateApplier.Apply(update.Runtime, snapshot, id);
                if (!applied.Success) throw new InvalidOperationException(applied.ErrorMessage);
            }

            Host.ApplyConnectionState(update.Runtime, update.ImportedSource);
            LastSnapshot = applyNetworkData ? snapshot : null;
            LastError = null;
            sessionId = id;
            RemoteHints = !applyNetworkData ? [] : snapshot.Hints.Where(x =>
                    x.FindingPlayer != snapshot.LocalPlayer && x.ReceivingPlayer == snapshot.LocalPlayer && !x.Found)
                .ToArray();
            foreach (var warning in update.Warnings) WriteLog($"Archipelago: {warning}");
            NotifyChanged();
        }
        catch (Exception error)
        {
            LastError = error.GetBaseException().Message;
            WriteLog($"Archipelago data failed: {LastError}");
            NotifyChanged();
        }
    }

    public override void Dispose()
    {
        client?.Dispose();
        client = null;
        sessionId = null;
        LastSnapshot = null;
        LastError = null;
        RemoteHints = [];
    }
}

/// <summary>The game's callback may replace Runtime or leave it unchanged.</summary>
public sealed class TrackerArchipelagoConnected(
    LogicPackDefinition pack, InstanceContainer runtime, TrackerArchipelagoSnapshot snapshot)
{
    public LogicPackDefinition Pack { get; } = pack;
    public TrackerArchipelagoSnapshot Snapshot { get; } = snapshot;
    public InstanceContainer Runtime { get; set; } = runtime;
    public string? ImportedSource { get; set; }
    public IReadOnlyList<string> Warnings { get; set; } = [];
}
