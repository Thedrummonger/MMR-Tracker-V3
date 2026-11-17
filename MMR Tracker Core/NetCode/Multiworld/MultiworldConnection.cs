using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.NetCode;

public sealed class MultiworldConnectionModule : ITrackerConnectionModule
{
    public string Id => "multiworld";
    public string Name => "Multiworld";
    public bool Supports(LogicPackDefinition pack) => true;
    public TrackerConnection Create(ITrackerConnectionHost host, Action<Action> dispatch) =>
        new WebServerConnection(host, dispatch, TrackerNetworkMode.Multiworld);
}

internal sealed class MultiworldSynchronization
{
    private readonly object _stateGate = new();
    private IReadOnlyList<TrackerItemReceiptReference> _stagedReceipts = [];
    private bool _multiworldDataPending;

    public bool HasStagedData { get { lock (_stateGate) return _multiworldDataPending; } }

    public void Stage(IReadOnlyList<TrackerItemReceiptReference> receipts)
    {
        lock (_stateGate)
        {
            _stagedReceipts = receipts;
            _multiworldDataPending = true;
        }
    }

    public void Reset()
    {
        lock (_stateGate)
        {
            _stagedReceipts = [];
            _multiworldDataPending = false;
        }
    }

    public InstanceUpdateResult Process(InstanceContainer runtime)
    {
        IReadOnlyList<TrackerItemReceiptReference> receipts;
        lock (_stateGate)
        {
            if (!_multiworldDataPending) return new InstanceUpdateResult { Success = true };
            receipts = _stagedReceipts;
            _multiworldDataPending = false;
        }
        var result = runtime.ReplaceReceivedItems(TrackerNetworkProtocol.ProviderId, receipts);
        if (!result.Success)
        {
            lock (_stateGate) _multiworldDataPending = true;
        }
        return result;
    }
}
