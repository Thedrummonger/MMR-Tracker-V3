using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.NetCode;

public sealed class CoopConnectionModule : ITrackerConnectionModule
{
    public string Id => "coop";
    public string Name => "Coop";
    public bool Supports(LogicPackDefinition pack) => true;
    public TrackerConnection Create(ITrackerConnectionHost host, Action<Action> dispatch) =>
        new WebServerConnection(host, dispatch, TrackerNetworkMode.Coop);
}

internal sealed class CoopSynchronization
{
    private readonly object _stateGate = new();
    private readonly Dictionary<string, TrackerNetworkLocationState> _coopLocations = new(StringComparer.Ordinal);
    private bool _coopDataPending;

    public bool HasStagedData { get { lock (_stateGate) return _coopDataPending; } }

    public void Stage(IReadOnlyList<TrackerNetworkLocationState> locations)
    {
        lock (_stateGate)
        {
            foreach (var location in locations.Where(x => x.State == CheckState.Checked))
                _coopLocations[location.LocationId] = location;
            _coopDataPending = true;
        }
    }

    public void Reset()
    {
        lock (_stateGate)
        {
            _coopLocations.Clear();
            _coopDataPending = false;
        }
    }

    public InstanceUpdateResult Process(InstanceContainer runtime, bool allowLocationChecking)
    {
        TrackerNetworkLocationState[] desired;
        lock (_stateGate)
        {
            desired = _coopLocations.Values.ToArray();
            _coopDataPending = false;
        }

        var requestedState = allowLocationChecking
            ? CheckState.Checked
            : CheckState.Marked;
        var result = ApplyNetworkLocations(runtime, desired, requestedState);
        lock (_stateGate)
        {
            if (!result.Success) _coopDataPending = true;
        }
        return result;
    }

    private static InstanceUpdateResult ApplyNetworkLocations(
        InstanceContainer runtime,
        IEnumerable<TrackerNetworkLocationState> states,
        CheckState requestedState)
    {
        if (runtime.World is null)
            return new InstanceUpdateResult { ErrorMessage = "No tracker world is loaded." };
        var changes = new Dictionary<string, LocationTrackingChange>(StringComparer.Ordinal);
        foreach (var state in states)
        {
            var location = runtime.ResolveNetworkLocation(state.LocationId, state.NetworkIds);
            if (location is null || !location.Active || location.RandomizedState == RandomizedState.Unrandomized ||
                location.CheckState == CheckState.Checked || location.CheckState == requestedState) continue;
            ItemObject? item = null;
            TrackerPlayer? recipient = null;
            var assign = !location.IsUnrandomized() && !location.HasItem();
            if (!state.IsEmpty && assign)
            {
                if (state.Placement is null) continue;
                item = runtime.Instance.ResolveItem(state.Placement.Item, runtime.World);
                if (item is null) continue;
                recipient = runtime.Instance.ResolvePlayer(state.Placement.Recipient);
            }
            changes[location.ID] = new LocationTrackingChange(location, requestedState)
            {
                HasPlacementAssignment = assign,
                Item = item,
                Recipient = recipient,
                Provenance = FactProvenance.NetworkSlotData,
            };
        }
        return changes.Count == 0
            ? new InstanceUpdateResult { Success = true }
            : runtime.RecordLocations(changes.Values);
    }
}
