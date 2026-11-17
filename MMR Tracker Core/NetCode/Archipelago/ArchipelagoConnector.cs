using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Models;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.NetCode;

/// <summary>Connection settings for a native Archipelago session.</summary>
public sealed record TrackerArchipelagoConnectionOptions
{
    public string ServerAddress { get; init; } = "127.0.0.1";
    public int ServerPort { get; init; } = 38281;
    public string GameName { get; init; } = string.Empty;
    public string SlotName { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public Version ProtocolVersion { get; init; } = new(0, 6, 3);
    public IReadOnlyList<string> Tags { get; init; } = ["Tracker"];
}

public static class TrackerArchipelagoProtocol
{
    public const string ProviderId = "archipelago";
}

/// <summary>A stable, package-independent copy of one AP received item.</summary>
public sealed record TrackerArchipelagoItem
{
    public long ItemId { get; init; }
    public long LocationId { get; init; }
    public int Player { get; init; }
    public string ItemName { get; init; } = string.Empty;
    public string ItemDisplayName { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string LocationDisplayName { get; init; } = string.Empty;
    public string ItemGame { get; init; } = string.Empty;
    public string LocationGame { get; init; } = string.Empty;
}

/// <summary>A stable copy of a player/slot advertised by the AP room.</summary>
public sealed record TrackerArchipelagoPlayer
{
    public int Slot { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Alias { get; init; } = string.Empty;
    public string Game { get; init; } = string.Empty;
}

/// <summary>A stable copy of an AP hint returned by server data storage.</summary>
public sealed record TrackerArchipelagoHint
{
    public int ReceivingPlayer { get; init; }
    public int FindingPlayer { get; init; }
    public long LocationId { get; init; }
    public long ItemId { get; init; }
    public bool Found { get; init; }
    public string FindingPlayerName { get; init; } = string.Empty;
    public string ItemName { get; init; } = string.Empty;
    public string ItemGame { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string LocationGame { get; init; } = string.Empty;
}

/// <summary>
/// Immutable state captured from an AP session. A snapshot is intentionally taken
/// once per processing interval so one release burst causes one tracker mutation and
/// one UI refresh.
/// </summary>
public sealed record TrackerArchipelagoSnapshot
{
    public int Team { get; init; }
    public int LocalPlayer { get; init; }
    public string GameName { get; init; } = string.Empty;
    public string Seed { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, object> SlotData { get; init; } =
        new Dictionary<string, object>(StringComparer.Ordinal);
    public IReadOnlyList<TrackerArchipelagoItem> ReceivedItems { get; init; } = [];
    /// <summary>Room placements. Player is the receiving slot.</summary>
    public IReadOnlyList<TrackerArchipelagoItem> ScoutedLocations { get; init; } = [];
    public IReadOnlyList<long> CheckedLocations { get; init; } = [];
    public IReadOnlyList<TrackerArchipelagoPlayer> Players { get; init; } = [];
    public IReadOnlyList<TrackerArchipelagoHint> Hints { get; init; } = [];
}

public sealed record TrackerArchipelagoConnectionResult
{
    public bool Success { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
    public ArchipelagoConnector? Client { get; init; }
}

/// <summary>
/// Thin native AP transport. It never mutates tracker state. Packet callbacks only
/// set a dirty bit; the one-second timer captures a complete snapshot for the UI
/// boundary to apply in bulk.
/// </summary>
public sealed class ArchipelagoConnector : IDisposable
{
    private readonly System.Threading.Timer _refreshTimer;
    private readonly object _snapshotGate = new();
    private TrackerArchipelagoItem[]? _scoutedLocations;
    private int _hasNewData = 1;
    private int _disposed;

    private ArchipelagoConnector(
        IArchipelagoSession session,
        LoginSuccessful login,
        TrackerArchipelagoConnectionOptions options)
    {
        Session = session;
        Login = login;
        Options = options;
        Session.Items.ItemReceived += OnItemReceived;
        Session.Locations.CheckedLocationsUpdated += OnLocationsUpdated;
        Session.MessageLog.OnMessageReceived += OnMessageReceived;
        _refreshTimer = new System.Threading.Timer(
            _ => RefreshTimerTick(),
            null,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(1));
    }

    public IArchipelagoSession Session { get; }
    public LoginSuccessful Login { get; }
    public TrackerArchipelagoConnectionOptions Options { get; }
    public bool AutoProcessData { get; set; } = true;
    public bool ReceiveData { get; set; } = true;
    public bool HasStagedData => Volatile.Read(ref _hasNewData) != 0;
    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && Session.Socket.Connected;

    /// <summary>
    /// Checks the live AP room location list instead of maintaining a second
    /// validity cache. A tracker-only check has no AP network id and therefore is
    /// intentionally not blocked by this method.
    /// </summary>
    public bool IsActiveRoomLocation(LocationObject location)
    {
        if (!location.Active || !IsConnected) return false;
        return location.NetworkIds
            .Any(x => long.TryParse(x, out var id) && Session.Locations.AllLocations.Contains(id));
    }

    /// <summary>Raised by the timer when a batch is ready for application.</summary>
    public event Action<TrackerArchipelagoSnapshot>? SnapshotReady;
    public event Action? StagedDataChanged;
    public event Action<string>? MessageReceived;
    public event Action<Exception>? TransportError;

    public static Task<TrackerArchipelagoConnectionResult> ConnectAsync(
        TrackerArchipelagoConnectionOptions options,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Connect(options), cancellationToken);

    private static TrackerArchipelagoConnectionResult Connect(TrackerArchipelagoConnectionOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.GameName))
            return Failure("An Archipelago game name is required.");
        if (string.IsNullOrWhiteSpace(options.SlotName))
            return Failure("An Archipelago slot name is required.");
        if (options.ServerPort is < 1 or > 65535)
            return Failure("The Archipelago port must be between 1 and 65535.");

        var address = string.IsNullOrWhiteSpace(options.ServerAddress)
            ? "127.0.0.1"
            : options.ServerAddress.Trim();
        var session = ArchipelagoSessionFactory.CreateSession(address, options.ServerPort);
        try
        {
            var loginResult = session.TryConnectAndLogin(
                options.GameName.Trim(),
                options.SlotName.Trim(),
                ItemsHandlingFlags.AllItems,
                options.ProtocolVersion,
                options.Tags?.ToArray() ?? ["Tracker"],
                null,
                string.IsNullOrWhiteSpace(options.Password) ? null : options.Password,
                requestSlotData: true);

            if (loginResult is not LoginSuccessful login)
            {
                var failure = loginResult as LoginFailure;
                var errors = (failure?.Errors ?? [])
                    .Concat((failure?.ErrorCodes ?? []).Select(x => x.ToString()))
                    .ToArray();
                return new TrackerArchipelagoConnectionResult
                {
                    ErrorMessage = errors.Length == 0
                        ? "Archipelago rejected the connection."
                        : string.Join(Environment.NewLine, errors),
                };
            }

            return new TrackerArchipelagoConnectionResult
            {
                Success = true,
                Client = new ArchipelagoConnector(session, login, options),
            };
        }
        catch (Exception ex)
        {
            try { session.Socket.DisconnectAsync(); } catch { }
            return Failure(ex.GetBaseException().Message);
        }
    }

    /// <summary>
    /// Takes ownership of the current dirty interval. If a packet arrives during
    /// capture, the next interval remains dirty and will reconcile the full state.
    /// </summary>
    public TrackerArchipelagoSnapshot? TakeStagedSnapshot(bool force = false)
    {
        if (Interlocked.Exchange(ref _hasNewData, 0) == 0 && !force) return null;
        return CaptureSnapshot();
    }

    public TrackerArchipelagoSnapshot CaptureSnapshot()
    {
        lock (_snapshotGate)
        {
            _scoutedLocations ??= Session.Locations
                .ScoutLocationsAsync(Session.Locations.AllLocations.ToArray())
                .GetAwaiter().GetResult().Values.Select(ToItem).ToArray();
            var connection = Session.ConnectionInfo;
            var items = Session.Items.AllItemsReceived
                .ToArray()
                .Select(ToItem)
                .ToArray();
            var players = Session.Players.AllPlayers
                .Select(player => new TrackerArchipelagoPlayer
                {
                    Slot = player.Slot,
                    Name = player.Name ?? string.Empty,
                    Alias = player.Alias ?? string.Empty,
                    Game = player.Game ?? string.Empty,
                })
                .ToArray();
            var hints = CaptureHints(connection.Slot);
            var checkedLocations = Session.Locations.AllLocationsChecked.ToArray();
            var slotData = Login.SlotData is null
                ? new Dictionary<string, object>(StringComparer.Ordinal)
                : Login.SlotData.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);

            return new TrackerArchipelagoSnapshot
            {
                Team = connection.Team,
                LocalPlayer = connection.Slot,
                GameName = connection.Game ?? Options.GameName,
                Seed = Session.RoomState.Seed ?? string.Empty,
                SlotData = slotData,
                ReceivedItems = items,
                ScoutedLocations = _scoutedLocations,
                CheckedLocations = checkedLocations,
                Players = players,
                Hints = hints,
            };
        }

    }


    private static TrackerArchipelagoItem ToItem(ItemInfo item) => new()
        {
            ItemId = item.ItemId,
            LocationId = item.LocationId,
            Player = item.Player,
            ItemName = item.ItemName ?? string.Empty,
            ItemDisplayName = item.ItemDisplayName ?? string.Empty,
            LocationName = item.LocationName ?? string.Empty,
            LocationDisplayName = item.LocationDisplayName ?? string.Empty,
            ItemGame = item.ItemGame ?? string.Empty,
            LocationGame = item.LocationGame ?? string.Empty,
        };

    public Task SayAsync(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return Task.CompletedTask;
        Session.Say(message.Trim());
        return Task.CompletedTask;
    }

    /// <summary>
    /// Processes the current complete AP snapshot immediately. The manual button is
    /// allowed to do this even when automatic processing is disabled, but it still
    /// produces at most one snapshot for the current batch.
    /// </summary>
    public void ProcessStagedData() => RefreshTimerTick(force: true);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _refreshTimer.Dispose();
        Session.Items.ItemReceived -= OnItemReceived;
        Session.Locations.CheckedLocationsUpdated -= OnLocationsUpdated;
        Session.MessageLog.OnMessageReceived -= OnMessageReceived;
        try { Session.Socket.DisconnectAsync(); } catch { }
    }

    private void RefreshTimerTick(bool force = false)
    {
        var applySnapshot = SnapshotReady;
        if (applySnapshot is null || Volatile.Read(ref _disposed) != 0 || !ReceiveData || !HasStagedData || (!force && !AutoProcessData)) return;
        try
        {
            var snapshot = TakeStagedSnapshot();
            if (snapshot is not null) applySnapshot(snapshot);
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _hasNewData, 1);
            TransportError?.Invoke(ex);
        }
    }

    private TrackerArchipelagoHint[] CaptureHints(int slot)
    {
        try
        {
            return (Session.DataStorage.GetHints(slot) ?? [])
                .Select(hint => new TrackerArchipelagoHint
                {
                    ReceivingPlayer = hint.ReceivingPlayer,
                    FindingPlayer = hint.FindingPlayer,
                    LocationId = hint.LocationId,
                    ItemId = hint.ItemId,
                    Found = hint.Found,
                    FindingPlayerName = ResolvePlayerName(hint.FindingPlayer),
                    ItemName = Session.Items.GetItemName(hint.ItemId) ?? string.Empty,
                    ItemGame = ResolvePlayerGame(hint.ReceivingPlayer),
                    LocationName = ResolveLocationName(hint),
                    LocationGame = ResolvePlayerGame(hint.FindingPlayer),
                })
                .ToArray();
        }
        catch (Exception ex)
        {
            TransportError?.Invoke(ex);
            return [];
        }

        string ResolvePlayerName(int player)
        {
            try
            {
                var info = Session.Players.GetPlayerInfo(player);
                return string.IsNullOrWhiteSpace(info.Alias) ? info.Name ?? string.Empty : info.Alias;
            }
            catch { return $"Player {player}"; }
        }

        string ResolvePlayerGame(int player)
        {
            try { return Session.Players.GetPlayerInfo(player).Game ?? string.Empty; }
            catch { return string.Empty; }
        }

        string ResolveLocationName(Archipelago.MultiClient.Net.Models.Hint hint)
        {
            try
            {
                var game = ResolvePlayerGame(hint.FindingPlayer);
                return Session.Locations.GetLocationNameFromId(hint.LocationId, game) ?? string.Empty;
            }
            catch { return string.Empty; }
        }
    }

    private void OnItemReceived(Archipelago.MultiClient.Net.Helpers.ReceivedItemsHelper helper)
    {
        if (ReceiveData) MarkDirty();
    }

    private void OnLocationsUpdated(System.Collections.ObjectModel.ReadOnlyCollection<long> locations)
    {
        if (ReceiveData) MarkDirty();
    }

    private void OnMessageReceived(Archipelago.MultiClient.Net.MessageLog.Messages.LogMessage message)
    {
        if (!ReceiveData) return;
        if (message is Archipelago.MultiClient.Net.MessageLog.Messages.HintItemSendLogMessage) MarkDirty();
        MessageReceived?.Invoke(message.ToString());
    }

    private void MarkDirty()
    {
        if (Interlocked.Exchange(ref _hasNewData, 1) == 0)
            StagedDataChanged?.Invoke();
    }

    private static TrackerArchipelagoConnectionResult Failure(string message) =>
        new() { ErrorMessage = message };
}
