using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using MMR_Tracker_Core;
using MMR_Tracker_Core.NetCode;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Game_OOTMM.NetCode;

public sealed class OotmmConnectionModule : ITrackerConnectionModule
{
    public string Id => "ootmm.client";
    public string Name => "OoTMM Go Client (Auto Tracker)";
    public bool Supports(LogicPackDefinition pack) => pack.Id == "ootmm" || pack.GameId == "ootmm";
    public TrackerConnection Create(ITrackerConnectionHost host, Action<Action> dispatch) => new OotmmConnection(host, dispatch);
}

public sealed class OotmmConnection : TrackerConnection
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentQueue<ClientEvent> pending = new();
    private CancellationTokenSource? cancellation;
    private ClientWebSocket? socket;
    private Task? listener;
    private int updatePending;
    private int dispatchPending;
    private (string? Session, int World)? game;

    public OotmmConnection(ITrackerConnectionHost host, Action<Action> dispatch) : base(host, dispatch)
    {
        Options.ServerAddress = "127.0.0.1";
        Options.ServerPort = 39278;
    }

    public override bool IsConnected => socket?.State == WebSocketState.Open;

    public override string? GetControlLabel(TrackerConnectionControl control) =>
        control == TrackerConnectionControl.SlotName ? "Client ID" : base.GetControlLabel(control);

    public override ConnectionControlState GetControlState(TrackerConnectionControl control) => control switch
    {
        TrackerConnectionControl.ServerAddress or TrackerConnectionControl.ServerPort or TrackerConnectionControl.SlotName =>
            IsConnected ? ConnectionControlState.Disabled : ConnectionControlState.Enabled,
        TrackerConnectionControl.Connect or TrackerConnectionControl.AutoProcessData => ConnectionControlState.Enabled,
        TrackerConnectionControl.ProcessData => pending.IsEmpty ? ConnectionControlState.Disabled : ConnectionControlState.Enabled,
        _ => ConnectionControlState.Hidden,
    };

    public override async Task ConnectAsync()
    {
        await DisconnectAsync();
        cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = cancellation.Token;
        try
        {
            using var http = new HttpClient();
            var address = new UriBuilder("http", Options.ServerAddress.Trim(), Options.ServerPort, "/clients");
            var clients = await http.GetFromJsonAsync<ClientList>(address.Uri, JsonOptions, token);
            var id = Options.SlotName.Trim();
            if (clients?.Clients.Length is null or 0)
                throw new InvalidOperationException("No OoTMM game is connected to the Go client. Open your patch in the stock client and load your game first.");
            if (id.Length == 0 && clients.Clients.Length == 1) id = clients.Clients[0].Id;
            if (!clients.Clients.Any(client => client.Id == id))
                throw new InvalidOperationException($"Enter the desired ID in Client ID: {string.Join(", ", clients.Clients.Select(client => client.Id))}");

            socket = new ClientWebSocket();
            address.Scheme = "ws";
            address.Path = $"/clients/{Uri.EscapeDataString(id)}/events";
            await socket.ConnectAsync(address.Uri, token);
            cancellation.CancelAfter(Timeout.InfiniteTimeSpan);
            game = null;
            WriteLog($"Connected to OoTMM client {id}. Live events only; the stock API does not replay missed checks.");
            WriteLog("Without a spoiler, set your seed's options and item pool in the tracker; the client API does not supply settings.");
            listener = ListenAsync(socket, token);
            _ = UpdateLoopAsync(token);
        }
        catch (Exception error) when (error is HttpRequestException or WebSocketException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            cancellation.Cancel();
            socket?.Dispose();
            socket = null;
            WriteLog($"OoTMM connection failed: {error.Message}");
        }
        NotifyChanged();
    }

    private async Task ListenAsync(ClientWebSocket connection, CancellationToken token)
    {
        var buffer = new byte[4096];
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult frame;
                do
                {
                    frame = await connection.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                    if (frame.MessageType == WebSocketMessageType.Close) return;
                    message.Write(buffer, 0, frame.Count);
                } while (!frame.EndOfMessage);
                if (frame.MessageType != WebSocketMessageType.Text) continue;
                var data = JsonSerializer.Deserialize<ClientEvent>(message.ToArray(), JsonOptions);
                if (data is null) continue;
                if (data.Type == "GAME_START")
                {
                    var startedGame = (data.SessionId, data.WorldId);
                    if (game is not null && game != startedGame)
                    {
                        WriteLog("The Go client loaded a different seed or world. Load its tracker before reconnecting.");
                        return;
                    }
                    game = startedGame;
                    WriteLog($"Game started: {data.PlayerName}, world {data.WorldId}.");
                }
                else if (data.Type == "GAME_END") WriteLog("Game closed or returned to the title screen. Waiting for live events.");
                else if (data.Type is "INFO_ITEM" or "INFO_ENTRANCE")
                {
                    pending.Enqueue(data);
                    Interlocked.Exchange(ref updatePending, 1);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is WebSocketException or JsonException)
        {
            if (!token.IsCancellationRequested) WriteLog($"OoTMM connection interrupted: {error.Message}");
        }
        finally
        {
            connection.Dispose();
            if (!token.IsCancellationRequested)
            {
                Dispatch(() =>
                {
                    if (token.IsCancellationRequested) return;
                    if (Options.AutoProcessData) ProcessData();
                    WriteLog("OoTMM client disconnected. Reconnect to resume live tracking.");
                    NotifyChanged();
                });
            }
        }
    }

    private async Task UpdateLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (!IsConnected) return;
                if (Interlocked.Exchange(ref updatePending, 0) == 0 || Interlocked.Exchange(ref dispatchPending, 1) != 0) continue;
                Dispatch(() =>
                {
                    Interlocked.Exchange(ref dispatchPending, 0);
                    if (token.IsCancellationRequested) return;
                    if (Options.AutoProcessData) ProcessData();
                    else NotifyChanged();
                });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public override void ProcessData()
    {
        var runtime = Host.Runtime;
        if (runtime.World is null) return;
        var items = new Dictionary<string, ClientEvent>(StringComparer.Ordinal);
        var entrances = new Dictionary<string, ClientEvent>(StringComparer.Ordinal);
        while (pending.TryDequeue(out var data))
        {
            if (data.Type == "INFO_ITEM" && !string.IsNullOrEmpty(data.Location)) items.TryAdd(data.Location, data);
            if (data.Type == "INFO_ENTRANCE" && !string.IsNullOrEmpty(data.Original)) entrances[data.Original] = data;
        }

        var changes = new List<LocationTrackingChange>();
        foreach (var data in items.Values)
        {
            var location = runtime.Instance.LocationPool.GetValueOrDefault(data.Location!);
            if (location is null || !location.Active) { WriteLog($"Unknown/inactive OoTMM location: {data.Location}"); continue; }
            if (location.RandomizedState == RandomizedState.Unrandomized || location.CheckState == CheckState.Checked) continue;
            var assign = !location.IsUnrandomized() &&
                location.Randomizeditem.SpoilerLogGivenItem is null && location.GetItemSource() != LocationPlacementSource.SpoilerLog;
            ItemObject? item = null;
            TrackerPlayer? recipient = null;
            if (assign)
            {
                if (data.Self == true) item = OotmmClientItems.Resolve(runtime, data.Item, location);
                if (item is null && data.Item != "NOTHING")
                {
                    item = runtime.Instance.ResolveItem(TrackerItemReference.External("ootmm.client", "ootmm", data.Item,
                        runtime.Instance.ItemPool.GetValueOrDefault(data.Item)?.GetName() ??
                        (string.IsNullOrEmpty(data.Item) ? "Unknown OoTMM item" : data.Item)), runtime.World!);
                    if (data.Self == true) WriteLog($"Item at {location.GetName()} needs a manual assignment: {data.Item}");
                }
                if (data.Self != true)
                    recipient = runtime.Instance.ResolvePlayer(new TrackerPlayerReference
                    {
                        ProviderId = "ootmm.client", PlayerId = "other", Name = "Another player", GameId = "ootmm",
                    });
            }
            changes.Add(new(location, CheckState.Checked)
            {
                HasPlacementAssignment = assign, Item = item, Recipient = recipient, Provenance = FactProvenance.NetworkSlotData,
            });
        }
        var changed = false;
        if (changes.Count > 0)
        {
            var result = runtime.RecordLocations(changes);
            if (!result.Success) WriteLog(result.ErrorMessage ?? "Could not apply OoTMM items.");
            else changed = true;
        }

        var shuffled = entrances.Values.Where(data => data.Original != data.Entrance &&
            runtime.Instance.ExitPool.GetValueOrDefault(data.Original!) is { Active: true, RandomizedState: RandomizedState.Unrandomized or RandomizedState.UnrandomizedManual, Entrance.CanShuffle: true } &&
            runtime.World!.EntranceDestinations.ContainsKey(data.Entrance)).Select(data => data.Original!).ToArray();
        if (shuffled.Length > 0)
        {
            var result = runtime.SetRandomizedState(shuffled, RandomizedState.Randomized);
            if (!result.Success) WriteLog(result.ErrorMessage ?? "Could not randomize discovered OoTMM entrances.");
            else changed = true;
        }
        var exits = new List<EntranceTrackingChange>();
        foreach (var data in entrances.Values)
        {
            var exit = runtime.Instance!.ExitPool.GetValueOrDefault(data.Original!);
            var destination = runtime.World!.EntranceDestinations.GetValueOrDefault(data.Entrance);
            if (exit is null || !exit.Active || destination is null)
            {
                WriteLog($"Unknown/inactive OoTMM entrance: {data.Original} -> {data.Entrance}");
                continue;
            }
            if (!exit.IsTrackable || exit.RandomizedState == RandomizedState.ForcedJunk ||
                exit.CheckState == CheckState.Checked && exit.DestinationEntrance?.ID == destination.Id) continue;
            exits.Add(new(exit, CheckState.Checked) { Destination = destination });
        }
        if (exits.Count > 0)
        {
            var result = runtime.RecordEntrances(exits);
            if (!result.Success) WriteLog(result.ErrorMessage ?? "Could not apply OoTMM entrances.");
            else changed = true;
        }
        if (changed) Host.ApplyConnectionState(runtime);
        NotifyChanged();
    }

    public override void OptionsChanged()
    {
        if (Options.AutoProcessData && !pending.IsEmpty) ProcessData();
    }

    public override async Task DisconnectAsync()
    {
        cancellation?.Cancel();
        socket?.Abort();
        if (listener is not null) await listener;
        socket?.Dispose();
        socket = null;
        listener = null;
        cancellation?.Dispose();
        cancellation = null;
        Interlocked.Exchange(ref dispatchPending, 0);
        if (Options.AutoProcessData && !pending.IsEmpty) ProcessData();
        NotifyChanged();
    }

    public override Task SendChatAsync(string message) => Task.CompletedTask;

    public override void Dispose()
    {
        cancellation?.Cancel();
        socket?.Dispose();
        cancellation?.Dispose();
    }

    private sealed record ClientList(ClientId[] Clients);
    private sealed record ClientId(string Id);
    private sealed record ClientEvent
    {
        public string Type { get; init; } = "";
        public string Item { get; init; } = "";
        public string? Location { get; init; }
        public bool? Self { get; init; }
        public string? Original { get; init; }
        public string Entrance { get; init; } = "";
        public string? SessionId { get; init; }
        public string? PlayerName { get; init; }
        public int WorldId { get; init; }
    }
}
