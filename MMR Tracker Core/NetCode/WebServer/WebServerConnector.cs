using MMR_Tracker_Core;
using MMR_Tracker_Core.TrackerObjects;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MMR_Tracker_Core.NetCode;

/// <summary>Transport and staging boundary for the standalone tracker server.</summary>
public sealed class WebServerConnector : IDisposable
{
    private readonly Func<InstanceContainer> _getRuntime;
    private InstanceContainer _runtime => _getRuntime();
    private readonly LogicPackDefinition _pack;
    private readonly Action<Action>? _unsubscribeStateChanged;
    private readonly Action<Action> _dispatch;
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _publishGate = new(1, 1);
    private readonly CoopSynchronization _coop = new();
    private readonly MultiworldSynchronization _multiworld = new();
    private readonly Action _stateChanged;
    private TcpClient? _tcpClient;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private CancellationTokenSource? _listenCancellation;
    private string _lastPublishedSnapshot = string.Empty;
    private bool _suppressPublish;
    private int _disposed;

    public WebServerConnector(
        Func<InstanceContainer> runtime,
        LogicPackDefinition pack,
        Action<Action>? subscribeStateChanged = null,
        Action<Action>? unsubscribeStateChanged = null,
        Action<Action>? dispatch = null)
    {
        _getRuntime = runtime;
        _pack = pack;
        _unsubscribeStateChanged = unsubscribeStateChanged;
        _dispatch = dispatch ?? (action => action());
        _stateChanged = ControllerStateChanged;
        subscribeStateChanged?.Invoke(_stateChanged);
    }

    public TrackerNetworkMode Mode { get; private set; } = TrackerNetworkMode.None;
    public string PlayerId { get; private set; } = string.Empty;
    public string SessionId { get; private set; } = string.Empty;
    public bool ReceiveData { get; set; } = true;
    public bool SendData { get; set; } = true;
    public bool AutoProcessData { get; set; } = true;
    public bool AllowLocationChecking { get; set; } = true;
    public bool IsConnected => _tcpClient?.Connected == true;
    public bool HasStagedData => _coop.HasStagedData || _multiworld.HasStagedData;

    public event Action<string>? Log;
    public event Action? Changed;

    public InstanceUpdateResult RestoreState(InstanceContainer runtime)
    {
        if (!IsConnected || Mode != TrackerNetworkMode.Multiworld)
            return new InstanceUpdateResult { Success = true };
        var receipts = _getRuntime().Instance!.ReceivedItems.Values
            .Select(receipt => receipt.Reference)
            .Where(receipt => receipt.ProviderId == TrackerNetworkProtocol.ProviderId)
            .ToArray();
        return runtime.ReplaceReceivedItems(TrackerNetworkProtocol.ProviderId, receipts);
    }

    public async Task<TrackerWebConnectionResult> ConnectAsync(
        string address,
        int port,
        int playerId,
        TrackerNetworkMode mode,
        string password,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return TrackerWebConnectionResult.Fail("The web client has been disposed.");
        if (_runtime.World is null) return TrackerWebConnectionResult.Fail("No tracker world is loaded.");
        if (mode is TrackerNetworkMode.None or TrackerNetworkMode.Archipelago)
            return TrackerWebConnectionResult.Fail("Select Coop or Multiworld for the web server connection.");
        if (port is < 1 or > 65535) return TrackerWebConnectionResult.Fail("The server port is invalid.");
        await DisconnectAsync();

        var tcpClient = new TcpClient { NoDelay = true };
        try
        {
            await tcpClient.ConnectAsync(address, port, cancellationToken);
            var stream = tcpClient.GetStream();
            var reader = new StreamReader(stream, new UTF8Encoding(false), false, 16 * 1024, leaveOpen: true);
            var writer = new StreamWriter(stream, new UTF8Encoding(false), 16 * 1024, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n",
            };
            _tcpClient = tcpClient;
            _reader = reader;
            _writer = writer;
            Mode = mode;
            PlayerId = playerId.ToString(CultureInfo.InvariantCulture);
            _listenCancellation = new CancellationTokenSource();
            await SendAsync(new TrackerNetworkPacket
            {
                Type = TrackerNetworkPacketType.Handshake,
                Handshake = new TrackerNetworkHandshake
                {
                    Mode = mode,
                    PlayerId = PlayerId,
                    PlayerName = $"Player {PlayerId}",
                    Password = password ?? string.Empty,
                    PackId = _pack.Id,
                    PackVersion = _pack.Version,
                    GameId = _pack.GameId,
                },
            }, cancellationToken);

            var responseFrame = await ReadFrameAsync(reader, cancellationToken);
            if (responseFrame is null) throw new IOException("The server closed the connection during handshake.");
            var response = TrackerNetworkProtocol.Deserialize(responseFrame);
            if (response.ProtocolVersion != TrackerNetworkProtocol.CurrentVersion)
            {
                await DisconnectAsync();
                return TrackerWebConnectionResult.Fail("The server returned an unsupported network protocol version.");
            }
            if (response.HandshakeResponse is null || !response.HandshakeResponse.Success)
            {
                var message = response.HandshakeResponse?.ConnectionStatus ?? "The server rejected the connection.";
                await DisconnectAsync();
                return TrackerWebConnectionResult.Fail(message);
            }

            SessionId = response.HandshakeResponse.SessionId;
            Log?.Invoke(response.HandshakeResponse.ConnectionStatus);
            _coop.Reset();
            _multiworld.Reset();
            lock (_stateGate) _lastPublishedSnapshot = string.Empty;
            await SendCurrentStateAsync(force: true, cancellationToken: cancellationToken);
            Changed?.Invoke();
            return TrackerWebConnectionResult.Ok(response.HandshakeResponse.ConnectedPlayers);
        }
        catch (Exception exception) when (exception is SocketException or IOException or InvalidOperationException or InvalidDataException or JsonException or ArgumentException or OperationCanceledException)
        {
            await DisconnectAsync();
            return TrackerWebConnectionResult.Fail(exception.Message);
        }
    }

    public Task ListenAsync() => ListenAsync(_listenCancellation?.Token ?? new CancellationToken(true));

    public async Task DisconnectAsync()
    {
        var cancellation = _listenCancellation;
        _listenCancellation = null;
        cancellation?.Cancel();
        _tcpClient?.Close();
        _reader?.Dispose();
        _writer?.Dispose();
        _tcpClient?.Dispose();
        _reader = null;
        _writer = null;
        _tcpClient = null;
        Mode = TrackerNetworkMode.None;
        PlayerId = string.Empty;
        SessionId = string.Empty;

        _coop.Reset();
        _multiworld.Reset();
        lock (_stateGate) _lastPublishedSnapshot = string.Empty;
        cancellation?.Dispose();
        Changed?.Invoke();
        await Task.CompletedTask;
    }

    public void ProcessStagedData()
    {
        if (!IsConnected || !ReceiveData) return;
        _suppressPublish = true;
        try
        {
            var result = Mode == TrackerNetworkMode.Coop
                ? _coop.Process(_runtime, AllowLocationChecking)
                : _multiworld.Process(_runtime);
            if (!result.Success) Log?.Invoke(result.ErrorMessage!);
        }
        finally { _suppressPublish = false; }
        Changed?.Invoke();
    }

    public async Task SendChatAsync(string message, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || !IsConnected || string.IsNullOrWhiteSpace(message)) return;
        message = message.Trim();
        if (message.Length > 2000) message = message[..2000];
        await SendAsync(new TrackerNetworkPacket
        {
            Type = TrackerNetworkPacketType.ChatMessage,
            Chat = new TrackerNetworkChatMessage
            {
                PlayerId = PlayerId,
                PlayerName = $"Player {PlayerId}",
                Message = message,
            },
        }, cancellationToken);
    }

    public async Task SendCurrentStateAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        await _publishGate.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || !IsConnected || !SendData) return;
            var locations = TrackerNetworkState.CaptureCheckedLocations(_runtime.Instance!);
            var packet = new TrackerNetworkPacket
            {
                Type = Mode == TrackerNetworkMode.Coop
                    ? TrackerNetworkPacketType.CoopSnapshot
                    : TrackerNetworkPacketType.MultiworldSnapshot,
                Locations = locations,
            };
            var fingerprint = TrackerNetworkProtocol.Serialize(packet);
            lock (_stateGate)
            {
                if (!force && StringComparer.Ordinal.Equals(fingerprint, _lastPublishedSnapshot)) return;
            }
            await SendAsync(packet, cancellationToken);
            lock (_stateGate) _lastPublishedSnapshot = fingerprint;
        }
        finally { _publishGate.Release(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _unsubscribeStateChanged?.Invoke(_stateChanged);
        try { DisconnectAsync().GetAwaiter().GetResult(); }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
        {
            Log?.Invoke(exception.Message);
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        var reader = _reader;
        try
        {
            while (!cancellationToken.IsCancellationRequested && reader is not null)
            {
                var frame = await ReadFrameAsync(reader, cancellationToken);
                if (frame is null) break;
                TrackerNetworkPacket packet;
                try { packet = TrackerNetworkProtocol.Deserialize(frame); }
                catch { continue; }
                HandlePacket(packet);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (IOException) { }
        catch (InvalidDataException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            if (IsConnected)
            {
                Log?.Invoke("The web server connection closed.");
                await DisconnectAsync();
            }
        }
    }

    private void HandlePacket(TrackerNetworkPacket packet)
    {
        if (packet.Type == TrackerNetworkPacketType.ChatMessage && packet.Chat is not null)
        {
            var name = string.IsNullOrWhiteSpace(packet.Chat.PlayerName)
                ? $"Player {packet.Chat.PlayerId}"
                : packet.Chat.PlayerName;
            Log?.Invoke($"{name}: {packet.Chat.Message}");
            return;
        }
        if (!ReceiveData) return;

        switch (packet.Type)
        {
            case TrackerNetworkPacketType.CoopSnapshot when Mode == TrackerNetworkMode.Coop:
                _coop.Stage(packet.Locations ?? []);
                break;
            case TrackerNetworkPacketType.MultiworldReceipts when Mode == TrackerNetworkMode.Multiworld:
                _multiworld.Stage(packet.Receipts ?? []);
                break;
            default:
                return;
        }
        Changed?.Invoke();
        if (AutoProcessData) _dispatch(ProcessStagedData);
    }

    private void ControllerStateChanged()
    {
        if (_suppressPublish || !IsConnected || !SendData || Mode is TrackerNetworkMode.None) return;
        _ = PublishStateSafelyAsync();
    }

    private async Task PublishStateSafelyAsync()
    {
        try { await SendCurrentStateAsync(); }
        catch (InvalidDataException) { }
        catch (IOException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task SendAsync(TrackerNetworkPacket packet, CancellationToken cancellationToken)
    {
        var writer = _writer ?? throw new IOException("The web server is not connected.");
        var json = TrackerNetworkProtocol.Serialize(packet);
        if (Encoding.UTF8.GetByteCount(json) > TrackerNetworkProtocol.MaximumFrameBytes)
            throw new InvalidDataException("The network frame exceeded the maximum size.");
        await _writeGate.WaitAsync(cancellationToken);
        try { await writer.WriteLineAsync(json.AsMemory(), cancellationToken); }
        finally { _writeGate.Release(); }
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

public sealed record TrackerWebConnectionResult(
    bool Success,
    string ErrorMessage,
    IReadOnlyList<TrackerNetworkPlayerSummary> ConnectedPlayers)
{
    public static TrackerWebConnectionResult Ok(IReadOnlyList<TrackerNetworkPlayerSummary> players) =>
        new(true, string.Empty, players ?? []);

    public static TrackerWebConnectionResult Fail(string message) =>
        new(false, message ?? "The web server connection failed.", []);
}
