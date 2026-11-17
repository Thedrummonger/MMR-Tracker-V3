using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.NetCode;

/// <summary>Discovered from Core and game DLLs by the existing extension catalog.</summary>
public interface ITrackerConnectionModule : ILogicPackExtension
{
    string Name { get; }
    TrackerConnection Create(ITrackerConnectionHost host, Action<Action> dispatch);
}

/// <summary>Lets a game choose built-in modules and customize their connections, such as importing AP slot data.</summary>
public interface ITrackerConnectionSetup : ILogicPackExtension
{
    IReadOnlyList<string> BuiltInConnections { get; }
    void ConfigureConnection(TrackerConnection connection) { }
}

/// <summary>The frontend-facing runtime and commit callback shared by connection modules.</summary>
public interface ITrackerConnectionHost
{
    LogicPackDefinition Pack { get; }
    InstanceContainer Runtime { get; }
    TrackerExtensionCatalog Extensions { get; }
    event Action StateChanged;

    /// <summary>Ask the frontend to import a seed through its normal importer, then resume the connection.</summary>
    Task<bool> RequestSpoilerImportAsync(string reason, CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>Commit one network batch. Supply a source when importing a seed.</summary>
    void ApplyConnectionState(InstanceContainer runtime, string? importedSource = null);
}

public sealed class TrackerConnectionOptions
{
    public string ServerAddress { get; set; } = "127.0.0.1";
    public int ServerPort { get; set; } = TrackerNetworkProtocol.DefaultPort;
    public int PlayerId { get; set; } = 1;
    public string Password { get; set; } = string.Empty;
    public string GameName { get; set; } = string.Empty;
    public string SlotName { get; set; } = string.Empty;
    public bool ReceiveData { get; set; } = true;
    public bool SendData { get; set; } = true;
    public bool AutoProcessData { get; set; } = true;
    public bool AllowLocationChecking { get; set; } = true;
}

public enum TrackerConnectionControl
{
    ServerAddress, ServerPort, PlayerId, Password, GameName, SlotName,
    ReceiveData, SendData, AutoProcessData, AllowLocationChecking,
    Connect, ProcessData, Chat,
}

public enum ConnectionControlState { Hidden, Disabled, Enabled }

/// <summary>One connection owned by an open Net form. Callbacks use its UI dispatcher.</summary>
public abstract class TrackerConnection : IDisposable
{
    protected TrackerConnection(ITrackerConnectionHost host, Action<Action> dispatch)
    {
        Host = host;
        Dispatch = dispatch;
    }

    protected ITrackerConnectionHost Host { get; }
    protected Action<Action> Dispatch { get; }
    public TrackerConnectionOptions Options { get; set; } = new();
    public abstract bool IsConnected { get; }
    public event Action? Changed;
    public event Action<string>? Log;

    protected void NotifyChanged() => Dispatch(() => Changed?.Invoke());
    protected void WriteLog(string message) => Dispatch(() => Log?.Invoke(message));

    public abstract ConnectionControlState GetControlState(TrackerConnectionControl control);
    /// <summary>Return null to use the frontend's default label.</summary>
    public virtual string? GetControlLabel(TrackerConnectionControl control) => null;
    public abstract Task ConnectAsync();
    public abstract Task DisconnectAsync();
    public abstract void ProcessData();
    public abstract Task SendChatAsync(string message);
    public virtual void OptionsChanged() { }
    public virtual bool ManagesLocation(LocationObject location) => false;
    /// <summary>Reapply current network authority to a restore candidate before the host adopts it.</summary>
    public virtual InstanceUpdateResult RestoreState(InstanceContainer runtime)
    {
        if (!IsConnected || Host.Runtime.World is null || runtime.World is null)
            return new() { Success = true };

        foreach (var current in Host.Runtime.Instance.LocationPool.Values.Where(x => x.Active))
        {
            if (!ManagesLocation(current)) continue;

            var restored = runtime.Instance.LocationPool.GetValueOrDefault(current.ID);
            if (restored is null || !restored.Active ||
                current.CheckState != restored.CheckState ||
                !EquivalentPlacement(current, restored))
            {
                return new()
                {
                    Success = false,
                    ErrorMessage = $"Location '{current.GetName()}' is controlled by the active connection and cannot be restored from tracker history.",
                };
            }
        }

        return new() { Success = true };
    }

    private static bool EquivalentPlacement(LocationObject left, LocationObject right)
    {
        if (!left.HasItem() || !right.HasItem()) return left.HasItem() == right.HasItem();
        return left.IsEmpty() == right.IsEmpty() &&
            left.GetItemSource() == right.GetItemSource() &&
            StringComparer.Ordinal.Equals(left.GetItemAtCheck()?.Reference.CatalogKey, right.GetItemAtCheck()?.Reference.CatalogKey) &&
            StringComparer.Ordinal.Equals(left.GetOwningPlayer()?.Reference.CatalogKey, right.GetOwningPlayer()?.Reference.CatalogKey);
    }

    public abstract void Dispose();
}
