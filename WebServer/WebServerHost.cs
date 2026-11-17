using System.Net;
using System.Net.Sockets;
using System.Text;
using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.NetCode;
using MMR_Tracker_Core;
using MMR_Tracker_Core.Logic;

namespace WebServer;

/// <summary>
/// Standalone server for the game-independent Coop and Multiworld protocol.
/// Every client publishes a complete current location snapshot. The server replaces
/// that client's prior snapshot atomically and derives recipient receipts from the
/// resulting state, making reconnects and repeated packets idempotent.
/// </summary>
public sealed class WebServerHost : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly ServerConfiguration _configuration;
    private readonly IPAddress _bindAddress;
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private readonly Dictionary<Guid, ServerClient> _clients = [];
    private TcpListener? _listener;
    private string? _packId;
    private string? _packVersion;
    private string? _gameId;
    private int _stopping;

    public WebServerHost(ServerConfiguration configuration, IPAddress bindAddress)
    {
        _configuration = configuration;
        _bindAddress = bindAddress;
    }

    public IReadOnlyList<ServerClientInfo> ConnectedClients
    {
        get
        {
            lock (_gate)
            {
                return _clients.Values
                    .Select(x => new ServerClientInfo(x.PlayerId, x.PlayerName, x.Mode))
                    .OrderBy(x => x.PlayerId, StringComparer.Ordinal)
                    .ToArray();
            }
        }
    }

    public int BoundPort => _listener?.LocalEndpoint is IPEndPoint endpoint ? endpoint.Port : 0;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        if (_configuration.ServerGameMode is TrackerNetworkMode.None)
            throw new InvalidOperationException("The server mode must be Coop or Multiworld before it can start.");

        _listener = new TcpListener(_bindAddress, _configuration.Port);
        _listener.Start();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                client.NoDelay = true;
                _ = HandleClientAsync(client, cancellationToken);
            }
        }
        finally
        {
            await StopAsync();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task HandleClientAsync(TcpClient tcpClient, CancellationToken serverCancellation)
    {
        ServerClient? client = null;
        using (tcpClient)
        using (var stream = tcpClient.GetStream())
        using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 16 * 1024, leaveOpen: true))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 16 * 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\n" })
        {
            try
            {
                using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation);
                handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                var handshakeFrame = await ReadFrameAsync(reader, handshakeTimeout.Token);
                if (handshakeFrame is null) return;

                TrackerNetworkPacket handshakePacket;
                try { handshakePacket = TrackerNetworkProtocol.Deserialize(handshakeFrame); }
                catch (Exception exception)
                {
                    await SendRejectedAsync(writer, $"Invalid handshake: {exception.Message}", serverCancellation);
                    return;
                }

                if (handshakePacket.Type != TrackerNetworkPacketType.Handshake || handshakePacket.Handshake is null)
                {
                    await SendRejectedAsync(writer, "The first packet must be a handshake.", serverCancellation);
                    return;
                }
                if (handshakePacket.ProtocolVersion != TrackerNetworkProtocol.CurrentVersion)
                {
                    await SendRejectedAsync(
                        writer,
                        $"Unsupported network protocol version {handshakePacket.ProtocolVersion}; expected {TrackerNetworkProtocol.CurrentVersion}.",
                        serverCancellation);
                    return;
                }

                var rejection = Register(handshakePacket.Handshake, tcpClient.Client.RemoteEndPoint as IPEndPoint, writer);
                if (rejection is not null)
                {
                    await SendRejectedAsync(writer, rejection, serverCancellation);
                    return;
                }

                client = GetClient(handshakePacket.Handshake.PlayerId);
                if (client is null) return;
                await client.SendAsync(AcceptedPacket(client), serverCancellation);
                await SendInitialStateAsync(client, serverCancellation);
                BroadcastChat(new TrackerNetworkChatMessage
                {
                    PlayerId = client.PlayerId,
                    PlayerName = client.PlayerName,
                    Message = $"Player {client.PlayerId} joined the server.",
                }, client.Id);

                while (!serverCancellation.IsCancellationRequested)
                {
                    var frame = await ReadFrameAsync(reader, serverCancellation);
                    if (frame is null) break;
                    TrackerNetworkPacket packet;
                    try { packet = TrackerNetworkProtocol.Deserialize(frame); }
                    catch { continue; }
                    await HandlePacketAsync(client, packet, serverCancellation);
                }
            }
            catch (OperationCanceledException) when (serverCancellation.IsCancellationRequested)
            {
            }
            catch (IOException)
            {
            }
            catch (InvalidDataException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception exception)
            {
                // Client handlers are intentionally fire-and-forget; do not let a
                // malformed or abruptly closed connection become an unobserved task.
                Console.Error.WriteLine($"Client connection failed: {exception.Message}");
            }
            finally
            {
                if (client is not null) await UnregisterAsync(client, serverCancellation);
            }
        }
    }

    private string? Register(
        TrackerNetworkHandshake handshake,
        IPEndPoint? endpoint,
        StreamWriter writer)
    {
        lock (_gate)
        {
            var playerId = handshake.PlayerId.Trim();
            handshake = handshake with { PlayerId = playerId };
            var rejection = ClientAuthentication.Validate(
                handshake,
                _configuration,
                endpoint?.Address,
                _clients.Values.Select(x => x.PlayerId));
            if (rejection is not null) return rejection;
            if (handshake.Mode != _configuration.ServerGameMode)
                return $"Client mode {handshake.Mode} does not match server mode {_configuration.ServerGameMode}.";
            if (string.IsNullOrWhiteSpace(handshake.PackId) || string.IsNullOrWhiteSpace(handshake.GameId))
                return "Pack and game identities are required.";
            if (handshake.Mode == TrackerNetworkMode.Coop && _packId is not null &&
                (!StringComparer.Ordinal.Equals(_packId, handshake.PackId) ||
                 !StringComparer.Ordinal.Equals(_packVersion, handshake.PackVersion) ||
                 !StringComparer.Ordinal.Equals(_gameId, handshake.GameId)))
            {
                return "The client's logic pack identity does not match the active session.";
            }

            if (handshake.Mode == TrackerNetworkMode.Coop)
            {
                _packId ??= handshake.PackId;
                _packVersion ??= handshake.PackVersion;
                _gameId ??= handshake.GameId;
            }
            var client = new ServerClient(
                Guid.NewGuid(),
                handshake.PlayerId.Trim(),
                handshake.PlayerName,
                handshake.Mode,
                handshake.GameId,
                endpoint?.Address,
                writer);
            _clients.Add(client.Id, client);
            return null;
        }
    }

    private ServerClient? GetClient(string playerId)
    {
        playerId = playerId.Trim();
        lock (_gate)
        {
            return _clients.Values.FirstOrDefault(x => StringComparer.Ordinal.Equals(x.PlayerId, playerId));
        }
    }

    private TrackerNetworkPacket AcceptedPacket(ServerClient client)
    {
        lock (_gate)
        {
            return new TrackerNetworkPacket
            {
                Type = TrackerNetworkPacketType.HandshakeAccepted,
                HandshakeResponse = new TrackerNetworkHandshakeResponse
                {
                    Success = true,
                    ConnectionStatus = $"Connected to web server\nPlayer ID: {client.PlayerId}\nSession: {_sessionId}\nMode: {client.Mode}",
                    SessionId = _sessionId,
                    PlayerId = client.PlayerId,
                    Mode = client.Mode,
                    ConnectedPlayers = _clients.Values
                        .Where(x => x.Id != client.Id)
                        .Select(x => new TrackerNetworkPlayerSummary { PlayerId = x.PlayerId, PlayerName = x.PlayerName })
                        .ToArray(),
                },
            };
        }
    }

    private async Task SendInitialStateAsync(ServerClient client, CancellationToken cancellationToken)
    {
        ServerClient[] sources;
        lock (_gate) sources = _clients.Values.Where(x => x.Id != client.Id).ToArray();
        if (client.Mode == TrackerNetworkMode.Coop)
        {
            foreach (var source in sources)
            {
                await client.SendAsync(new TrackerNetworkPacket
                {
                    Type = TrackerNetworkPacketType.CoopSnapshot,
                    SourcePlayerId = source.PlayerId,
                    Locations = source.Locations.Values.ToArray(),
                }, cancellationToken);
            }
        }
        else
        {
            await client.SendAsync(CreateReceiptPacket(client.PlayerId), cancellationToken);
        }
    }

    private async Task HandlePacketAsync(
        ServerClient client,
        TrackerNetworkPacket packet,
        CancellationToken cancellationToken)
    {
        if (packet.ProtocolVersion != TrackerNetworkProtocol.CurrentVersion) return;
        switch (packet.Type)
        {
            case TrackerNetworkPacketType.CoopSnapshot when client.Mode == TrackerNetworkMode.Coop:
                await ReplaceLocationSnapshotAsync(client, packet.Locations, isMultiworld: false, cancellationToken);
                break;
            case TrackerNetworkPacketType.MultiworldSnapshot when client.Mode == TrackerNetworkMode.Multiworld:
                await ReplaceLocationSnapshotAsync(client, packet.Locations, isMultiworld: true, cancellationToken);
                break;
            case TrackerNetworkPacketType.ChatMessage when packet.Chat is not null:
                BroadcastChat(packet.Chat with
                {
                    PlayerId = client.PlayerId,
                    PlayerName = client.PlayerName,
                    Message = packet.Chat.Message.Trim(),
                }, client.Id);
                break;
        }
    }

    private async Task ReplaceLocationSnapshotAsync(
        ServerClient client,
        IReadOnlyList<TrackerNetworkLocationState> locations,
        bool isMultiworld,
        CancellationToken cancellationToken)
    {
        var normalized = new Dictionary<string, TrackerNetworkLocationState>(StringComparer.Ordinal);
        foreach (var location in locations ?? [])
        {
            if (string.IsNullOrWhiteSpace(location.LocationId) || location.State != CheckState.Checked)
                continue;
            if (!normalized.TryAdd(location.LocationId, location))
                continue;
        }

        HashSet<string> affectedRecipients;
        ServerClient[] recipients;
        lock (_gate)
        {
            affectedRecipients = isMultiworld
                ? client.Locations.Values
                    .Concat(normalized.Values)
                    .Select(x => x.Placement?.Recipient?.PlayerId)
                    .Where(x => !string.IsNullOrWhiteSpace(x) && !StringComparer.Ordinal.Equals(x, client.PlayerId))
                    .Cast<string>()
                    .ToHashSet(StringComparer.Ordinal)
                : [];
            client.ReplaceLocations(normalized);
            recipients = _clients.Values.Where(x => x.Id != client.Id).ToArray();
        }

        if (!isMultiworld)
        {
            var update = new TrackerNetworkPacket
            {
                Type = TrackerNetworkPacketType.CoopSnapshot,
                SourcePlayerId = client.PlayerId,
                Locations = normalized.Values.ToArray(),
            };
            await SendToAsync(recipients, update, cancellationToken);
            return;
        }

        ServerClient[] affectedClients;
        lock (_gate)
        {
            affectedClients = _clients.Values
                .Where(x => affectedRecipients.Contains(x.PlayerId))
                .ToArray();
        }
        foreach (var recipient in affectedClients)
        {
            await recipient.SendAsync(CreateReceiptPacket(recipient.PlayerId), cancellationToken);
        }
    }

    private TrackerNetworkPacket CreateReceiptPacket(string playerId)
    {
        var receipts = new List<TrackerItemReceiptReference>();
        lock (_gate)
        {
            foreach (var source in _clients.Values)
            {
                if (StringComparer.Ordinal.Equals(source.PlayerId, playerId)) continue;
                foreach (var location in source.Locations.Values)
                {
                    var placement = location.Placement;
                    var recipient = placement?.Recipient;
                    if (location.IsEmpty || placement is null || recipient is null ||
                        !StringComparer.Ordinal.Equals(recipient.PlayerId, playerId) ||
                        placement.Item is null)
                    {
                        continue;
                    }

                    var sender = Utility.PlayerReference(
                        TrackerNetworkProtocol.ProviderId,
                        _sessionId,
                        source.PlayerId,
                        source.PlayerName,
                        source.GameId);
                    receipts.Add(new TrackerItemReceiptReference
                    {
                        ProviderId = TrackerNetworkProtocol.ProviderId,
                        ReceiptId = $"{source.PlayerId}:{location.LocationId}",
                        Item = placement.Item,
                        Sender = sender,
                        SourceLocation = Utility.LocationReference(_sessionId, source, location),
                        Amount = 1,
                    });
                }
            }
        }
        return new TrackerNetworkPacket
        {
            Type = TrackerNetworkPacketType.MultiworldReceipts,
            Receipts = receipts
                .OrderBy(x => x.ReceiptId, StringComparer.Ordinal)
                .ToArray(),
        };
    }

    private void BroadcastChat(TrackerNetworkChatMessage chat, Guid excludedClient)
    {
        ServerClient[] recipients;
        lock (_gate) recipients = _clients.Values.Where(x => x.Id != excludedClient).ToArray();
        _ = SendToAsync(recipients, new TrackerNetworkPacket
        {
            Type = TrackerNetworkPacketType.ChatMessage,
            Chat = chat,
        }, CancellationToken.None);
    }

    private static async Task SendToAsync(
        IEnumerable<ServerClient> clients,
        TrackerNetworkPacket packet,
        CancellationToken cancellationToken)
    {
        foreach (var client in clients)
        {
            try { await client.SendAsync(packet, cancellationToken); }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        }
    }

    private async Task UnregisterAsync(ServerClient client, CancellationToken cancellationToken)
    {
        bool wasRegistered;
        HashSet<string> affectedRecipients;
        lock (_gate)
        {
            wasRegistered = _clients.Remove(client.Id);
            affectedRecipients = client.Mode == TrackerNetworkMode.Multiworld
                ? client.Locations.Values
                    .Select(x => x.Placement?.Recipient?.PlayerId)
                    .Where(x => !string.IsNullOrWhiteSpace(x) && !StringComparer.Ordinal.Equals(x, client.PlayerId))
                    .Cast<string>()
                    .ToHashSet(StringComparer.Ordinal)
                : [];
        }
        if (!wasRegistered) return;
        if (cancellationToken.IsCancellationRequested) return;

        if (client.Mode == TrackerNetworkMode.Coop)
        {
            ServerClient[] recipients;
            lock (_gate) recipients = _clients.Values.ToArray();
            await SendToAsync(recipients, new TrackerNetworkPacket
            {
                Type = TrackerNetworkPacketType.CoopSnapshot,
                SourcePlayerId = client.PlayerId,
                Locations = [],
            }, cancellationToken);
        }
        else
        {
            ServerClient[] recipients;
            lock (_gate) recipients = _clients.Values.Where(x => affectedRecipients.Contains(x.PlayerId)).ToArray();
            foreach (var recipient in recipients)
                await SendToAsync([recipient], CreateReceiptPacket(recipient.PlayerId), cancellationToken);
        }
    }

    private async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;
        _listener?.Stop();
        ServerClient[] clients;
        lock (_gate) clients = _clients.Values.ToArray();
        foreach (var client in clients) client.Dispose();
        await Task.CompletedTask;
    }

    private static async Task SendRejectedAsync(StreamWriter writer, string message, CancellationToken cancellationToken)
    {
        var packet = new TrackerNetworkPacket
        {
            Type = TrackerNetworkPacketType.HandshakeAccepted,
            HandshakeResponse = new TrackerNetworkHandshakeResponse
            {
                Success = false,
                ConnectionStatus = message,
                Mode = TrackerNetworkMode.None,
            },
        };
        await writer.WriteLineAsync(TrackerNetworkProtocol.Serialize(packet).AsMemory(), cancellationToken);
    }

    private static async Task<string?> ReadFrameAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var line = await reader.ReadLineAsync(cancellationToken);
        if (line is null) return null;
        return Encoding.UTF8.GetByteCount(line) <= TrackerNetworkProtocol.MaximumFrameBytes
            ? line
            : throw new InvalidDataException("The network frame exceeded the maximum size.");
    }
}

public sealed record ServerClientInfo(
    string PlayerId,
    string PlayerName,
    TrackerNetworkMode Mode);

public sealed class ServerClient : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private Dictionary<string, TrackerNetworkLocationState> _locations = new(StringComparer.Ordinal);
    private int _disposed;

    internal ServerClient(
        Guid id,
        string playerId,
        string playerName,
        TrackerNetworkMode mode,
        string gameId,
        IPAddress? address,
        StreamWriter writer)
    {
        Id = id;
        PlayerId = playerId;
        PlayerName = string.IsNullOrWhiteSpace(playerName) ? $"Player {playerId}" : playerName;
        Mode = mode;
        GameId = gameId;
        Address = address;
        _writer = writer;
    }

    public Guid Id { get; }
    public string PlayerId { get; }
    public string PlayerName { get; }
    public TrackerNetworkMode Mode { get; }
    public string GameId { get; }
    public IPAddress? Address { get; }
    internal IReadOnlyDictionary<string, TrackerNetworkLocationState> Locations => _locations;

    internal void ReplaceLocations(Dictionary<string, TrackerNetworkLocationState> locations) => _locations = locations;

    internal async Task SendAsync(TrackerNetworkPacket packet, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(ServerClient));
        var json = TrackerNetworkProtocol.Serialize(packet);
        if (Encoding.UTF8.GetByteCount(json) > TrackerNetworkProtocol.MaximumFrameBytes)
            throw new InvalidDataException("The network frame exceeded the maximum size.");
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(ServerClient));
            await _writer.WriteLineAsync(json.AsMemory(), cancellationToken);
        }
        finally { _writeGate.Release(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // The host does not await every fire-and-forget broadcast before stopping.
        // Leave the gate alive until those continuations release it; disposing the
        // gate here can turn a normal shutdown into an unobserved exception.
        _writer.Dispose();
    }
}
