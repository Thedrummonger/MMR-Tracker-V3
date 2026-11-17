using System.Text.Json;
using MMR_Tracker_Core;
using MMR_Tracker_Core.NetCode;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Game_OOTRR.NetCode;

public sealed class OotrrConnectionModule : ITrackerConnectionModule
{
    public string Id => OotrrStateApplier.Provider;
    public string Name => "OoTRR API (Auto Tracker)";
    public bool Supports(LogicPackDefinition pack) => pack.Id == "ootrr" && pack.GameId == "ootrr";
    public TrackerConnection Create(ITrackerConnectionHost host, Action<Action> dispatch) => new OotrrConnection(host, dispatch);
}

public sealed class OotrrConnection : TrackerConnection
{
    private readonly object gate = new();
    private CancellationTokenSource? cancellation;
    private OotrrApiClient? api;
    private Task? listener;
    private OotrrSnapshot? pending;
    private OotrrSnapshot? applied;
    private IReadOnlyDictionary<string, CheckState> managedStates = new Dictionary<string, CheckState>();
    private volatile bool connected;
    private int applying;
    private bool disposed;

    public OotrrConnection(ITrackerConnectionHost host, Action<Action> dispatch) : base(host, dispatch)
    {
        Options.ServerPort = 7878;
        Host.StateChanged += HostChanged;
    }

    public override bool IsConnected => connected;
    public override string? GetControlLabel(TrackerConnectionControl control) => control switch
    {
        TrackerConnectionControl.Password => "API token",
        TrackerConnectionControl.SlotName => "Save slot (optional)",
        _ => null,
    };
    public override ConnectionControlState GetControlState(TrackerConnectionControl control) => control switch
    {
        TrackerConnectionControl.ServerAddress or TrackerConnectionControl.ServerPort or TrackerConnectionControl.Password or TrackerConnectionControl.SlotName =>
            cancellation is not null ? ConnectionControlState.Disabled : ConnectionControlState.Enabled,
        TrackerConnectionControl.Connect or TrackerConnectionControl.AutoProcessData => ConnectionControlState.Enabled,
        TrackerConnectionControl.ProcessData => HasPending ? ConnectionControlState.Enabled : ConnectionControlState.Disabled,
        _ => ConnectionControlState.Hidden,
    };
    private bool HasPending { get { lock (gate) return pending is not null; } }

    public override async Task ConnectAsync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await DisconnectAsync();
        var current = cancellation = new CancellationTokenSource();
        try
        {
            var checksum = OotrrStateApplier.SeedFact(Host.Runtime, "ootrr:checksum");
            if (string.IsNullOrWhiteSpace(checksum))
            {
                if (!await Host.RequestSpoilerImportAsync("OoTRR needs your .ootrr seed to identify randomized rewards and their logic settings. Select the seed to continue connecting.", current.Token))
                {
                    await DisconnectAsync();
                    WriteLog("OoTRR connection canceled; no seed was selected.");
                    return;
                }
                checksum = OotrrStateApplier.SeedFact(Host.Runtime, "ootrr:checksum");
                if (string.IsNullOrWhiteSpace(checksum)) throw new InvalidOperationException("The imported file did not provide an OoTRR seed.");
            }
            var seedText = OotrrStateApplier.SeedFact(Host.Runtime, "ootrr:seed-file");
            Uri address;
            string token = Options.Password.Trim();
            if (Options.ServerAddress.Contains("://", StringComparison.Ordinal))
            {
                var pasted = new Uri(Options.ServerAddress.Trim(), UriKind.Absolute);
                if (pasted.Scheme is not ("http" or "https")) throw new InvalidOperationException("Use an HTTP or HTTPS OoTRR server address.");
                if (token.Length == 0 && pasted.Fragment.StartsWith("#token=", StringComparison.Ordinal))
                    token = Uri.UnescapeDataString(pasted.Fragment[7..]);
                address = new Uri(pasted.GetLeftPart(UriPartial.Authority) + "/");
            }
            else address = new UriBuilder("http", Options.ServerAddress.Trim(), Options.ServerPort).Uri;
            if (token.Length == 0) throw new InvalidOperationException("Enter the API token from OoTRR's browser link (#token=...), or paste the full link in Server Address.");
            var client = api = new OotrrApiClient(address, token);
            var upstream = await client.GetAsync("api/tracker/state", current.Token);
            var upstreamSeed = upstream.GetProperty("seed");
            bool differentSeed = upstreamSeed.GetProperty("loaded").GetBoolean() &&
                !StringComparer.OrdinalIgnoreCase.Equals(upstreamSeed.GetProperty("checksum").GetString(), checksum);
            if (differentSeed || seedText is null && !upstreamSeed.GetProperty("loaded").GetBoolean())
            {
                string reason = differentSeed
                    ? "OoTRR is tracking a different seed. Select its matching .ootrr file to continue connecting."
                    : "This tracker save predates API support. Select its .ootrr seed again so OoTRR can detect shuffled rewards correctly.";
                if (!await Host.RequestSpoilerImportAsync(reason, current.Token))
                {
                    await DisconnectAsync();
                    WriteLog("OoTRR connection canceled; no seed was selected.");
                    return;
                }
                checksum = OotrrStateApplier.SeedFact(Host.Runtime, "ootrr:checksum")!;
                seedText = OotrrStateApplier.SeedFact(Host.Runtime, "ootrr:seed-file");
            }
            await InitializeAsync(client, checksum, seedText, current.Token);
            string? slot = string.IsNullOrWhiteSpace(Options.SlotName) ? null : Options.SlotName.Trim();
            var snapshot = await client.SnapshotAsync(checksum, slot, current.Token);
            connected = true;
            Stage(snapshot, current.Token);
            WriteLog($"Connected to OoTRR, {snapshot.Slot}. Tracking saved checks and inventory; entrances remain manual.");
            listener = ListenAsync(client, checksum, seedText, snapshot, current.Token);
        }
        catch (Exception error) when (IsApiError(error))
        {
            if (ReferenceEquals(cancellation, current))
            {
                current.Cancel();
                api?.Dispose();
                api = null;
                cancellation = null;
                current.Dispose();
            }
            WriteLog($"OoTRR connection failed: {error.Message}");
        }
        NotifyChanged();
    }

    private static async Task InitializeAsync(OotrrApiClient client, string checksum, string? seedText, CancellationToken token)
    {
        var info = await client.GetAsync("api/info", token).ConfigureAwait(false);
        if (info.GetProperty("version").GetString() != "0.6.2")
            throw new InvalidOperationException("This connection supports the OoTRR 0.6.2 API.");
        var state = await client.GetAsync("api/tracker/state", token).ConfigureAwait(false);
        var seed = state.GetProperty("seed");
        if (seed.GetProperty("loaded").GetBoolean())
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(seed.GetProperty("checksum").GetString(), checksum))
                throw new InvalidOperationException("The API has a different seed loaded. Load the matching .ootrr seed in OoTRR's Tracker before connecting.");
        }
        else
        {
            if (seedText is null) throw new InvalidOperationException("Reimport your .ootrr seed so the connection can configure OoTRR's reward detection.");
            await client.PostAsync("api/tracker/seed", new { seed_text = seedText }, token).ConfigureAwait(false);
        }
        await client.ConfigureViewAsync(token).ConfigureAwait(false);
    }

    private async Task ListenAsync(OotrrApiClient client, string checksum, string? seedText, OotrrSnapshot initial, CancellationToken token)
    {
        long sequence = initial.Sequence;
        string slot = initial.Slot;
        bool retry = false;
        string? lastError = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (retry) await InitializeAsync(client, checksum, seedText, token).ConfigureAwait(false);
                    // Upstream long polling wakes immediately on a changed save.
                    // A bounded wait also detects restarted servers and changes to
                    // seed/filter metadata even when no progress event is sent.
                    await client.GetAsync($"api/tracker/events?after={sequence}&wait=1000", token).ConfigureAwait(false);
                    var snapshot = await client.SnapshotAsync(checksum, slot, token).ConfigureAwait(false);
                    sequence = snapshot.Sequence;
                    connected = true;
                    if (retry)
                    {
                        WriteLog("OoTRR connection recovered; synchronized the complete saved state.");
                        NotifyChanged();
                    }
                    retry = false;
                    lastError = null;
                    Stage(snapshot, token);
                }
                catch (Exception error) when (!token.IsCancellationRequested && IsApiError(error))
                {
                    connected = false;
                    retry = true;
                    if (lastError != error.Message) WriteLog($"OoTRR sync paused: {error.Message} Retrying automatically.");
                    lastError = error.Message;
                    NotifyChanged();
                    await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
    }

    private static bool IsApiError(Exception error) => error is HttpRequestException or JsonException or
        InvalidOperationException or OperationCanceledException or ArgumentException or KeyNotFoundException or FormatException;

    private void Stage(OotrrSnapshot snapshot, CancellationToken token, bool onlyIfEmpty = false, bool reconcile = false)
    {
        bool schedule;
        lock (gate)
        {
            if (onlyIfEmpty && pending is not null) return;
            if (!reconcile && (pending ?? applied) is { } previous && snapshot.HasSameProgress(previous)) return;
            schedule = pending is null;
            pending = snapshot;
        }
        if (!schedule) return;
        Dispatch(() =>
        {
            if (token.IsCancellationRequested) return;
            if (Options.AutoProcessData) ProcessData();
            else NotifyChanged();
        });
    }

    public override void ProcessData()
    {
        if (!IsConnected || Host.Runtime.World is null) return;
        OotrrSnapshot? snapshot;
        lock (gate) { snapshot = pending; pending = null; }
        if (snapshot is null) return;
        var candidate = new InstanceContainer();
        var result = candidate.RestoreSave(Host.Pack, Host.Runtime.CaptureSave());
        bool changed = false;
        if (result.Success) result = OotrrStateApplier.Apply(candidate, snapshot, out changed);
        if (!result.Success) { WriteLog(result.ErrorMessage ?? "Could not apply OoTRR snapshot."); return; }
        var nextStates = OotrrStateApplier.LocationStates(snapshot);
        bool authorityChanged = applied is null || managedStates.Count != nextStates.Count ||
            nextStates.Any(p => !managedStates.TryGetValue(p.Key, out var state) || state != p.Value);
        lock (gate) { applied = snapshot; managedStates = nextStates; }
        if (changed)
        {
            Interlocked.Exchange(ref applying, 1);
            try { Host.ApplyConnectionState(candidate); }
            finally { Interlocked.Exchange(ref applying, 0); }
        }
        if (changed || authorityChanged || !Options.AutoProcessData) NotifyChanged();
    }

    public override bool ManagesLocation(LocationObject location) => IsConnected && applied is not null &&
        location.IsRandomized() && managedStates.ContainsKey(location.ID);

    public override InstanceUpdateResult RestoreState(InstanceContainer runtime) => IsConnected && applied is not null
        ? OotrrStateApplier.Apply(runtime, applied, out _) : new() { Success = true };

    private void HostChanged()
    {
        if (applying != 0 || !IsConnected || applied is null || !Options.AutoProcessData) return;
        if (!StringComparer.OrdinalIgnoreCase.Equals(OotrrStateApplier.SeedFact(Host.Runtime, "ootrr:checksum"), applied.Checksum))
        {
            cancellation?.Cancel();
            connected = false;
            WriteLog("The tracker seed changed. Reconnect to synchronize that seed.");
            NotifyChanged();
            return;
        }
        var token = cancellation?.Token ?? new CancellationToken(true);
        Stage(applied, token, onlyIfEmpty: true, reconcile: true);
    }

    public override void OptionsChanged() { if (Options.AutoProcessData && HasPending) ProcessData(); }
    public override Task SendChatAsync(string message) => Task.CompletedTask;
    public override async Task DisconnectAsync()
    {
        cancellation?.Cancel();
        if (listener is not null) await listener.ConfigureAwait(false);
        connected = false;
        api?.Dispose();
        api = null;
        listener = null;
        cancellation?.Dispose();
        cancellation = null;
        lock (gate) { pending = null; applied = null; }
        NotifyChanged();
    }

    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Host.StateChanged -= HostChanged;
        var source = cancellation;
        cancellation = null;
        source?.Cancel();
        connected = false;
        api?.Dispose();
        api = null;
        if (listener is { } running) _ = running.ContinueWith(_ => source?.Dispose(), TaskScheduler.Default);
        else source?.Dispose();
        // The listener observes cancellation before its next dispatch.
        lock (gate) { pending = null; applied = null; }
    }
}
