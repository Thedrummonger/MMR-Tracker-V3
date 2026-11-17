using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core.SpoilerLogHandling;

namespace MMR_Tracker_Core.TrackerObjects;

public sealed record InstanceUpdateResult
{
    public bool Success { get; init; }
    public IReadOnlyList<CompilationDiagnostic> Diagnostics { get; init; } = [];
    public string? ErrorMessage { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Owns the current compiled world and tracker instance; applies configuration changes and recalculates logic.</summary>
public sealed class InstanceContainer
{
    internal readonly object SyncRoot = new();
    private readonly LogicCompiler logicCompiler = new();
    private readonly LogicCalculation logicCalculation = new();
    private TrackerSessionState? InitialSave;
    private TrackerSaveDefinition? PreImportSave;
    internal LogicPackDefinition? Pack;
    internal LogicConfiguration? Configuration => World?.Configuration;
    internal ResolvedSeedFacts ResolvedFacts => CaptureResolvedFacts();

    public InstanceContainer(TrackerSessionState? Save = null)
    {
        InitialSave = Save;
        Instance = new TrackerInstance(this);
    }
    public CompiledWorld? World { get; private set; }
    public ReachabilityResult? Reachability { get; private set; }
    public TrackerInstance Instance { get; private set; }
    public UndoRedo History { get; } = new();
    public string? ImportedSpoilerSource { get; private set; }
    public bool HasImportedSpoiler => PreImportSave is not null;

    public TrackerState CaptureState()
    {
        lock (SyncRoot) return new TrackerState
        {
            CoreSave = CaptureSave(),
            PreImportSave = PreImportSave,
            ImportedSpoilerSource = ImportedSpoilerSource,
        };
    }

    public string CaptureStateJson() => TrackerSaveSerializer.SerializeState(CaptureState());

    /// <summary>Restore a snapshot, allowing a connection to reconcile its checks before it becomes live.</summary>
    public InstanceUpdateResult RestoreState(LogicPackDefinition Pack, TrackerState State,
        Func<InstanceContainer, InstanceUpdateResult>? Reconcile = null)
    {
        lock (SyncRoot)
        {
            var Candidate = new InstanceContainer();
            var Update = Candidate.RestoreSave(Pack, State.CoreSave);
            if (!Update.Success) return Update;
            if (Reconcile is not null)
            {
                var NetworkUpdate = Reconcile(Candidate);
                if (!NetworkUpdate.Success) return NetworkUpdate;
            }
            Adopt(Candidate);
            PreImportSave = State.PreImportSave;
            ImportedSpoilerSource = State.ImportedSpoilerSource;
            return Update;
        }
    }

    public InstanceUpdateResult ImportSpoiler(TrackerExtensionCatalog Extensions, string Text,
        string SourceName, TrackerState? PreviousState = null)
    {
        lock (SyncRoot)
        {
            EnsureLoaded();
            var Import = SpoilerLogHandler.ReadSpoiler(Extensions, Pack!, Text, SourceName);
            var Previous = PreviousState ?? CaptureState();
            var Save = new TrackerSaveDefinition
            {
                PackId = Pack!.Id,
                PackVersion = Pack.Version,
                Configuration = Import.Configuration,
                ResolvedFacts = Import.ResolvedFacts,
                Session = SpoilerLogHandler.CreateImportedSession(Previous.CoreSave.Session, Import),
            };
            var Update = RestoreState(Pack, new TrackerState
            {
                CoreSave = Save,
                PreImportSave = Previous.PreImportSave ?? Previous.CoreSave,
                ImportedSpoilerSource = Import.SourceName,
            });
            return Update with { Warnings = Import.Warnings };
        }
    }

    public InstanceUpdateResult RemoveSpoilerImport(TrackerState? CurrentState = null)
    {
        lock (SyncRoot)
        {
            if (PreImportSave is null) return CurrentUpdate();
            var Current = CurrentState?.CoreSave ?? CaptureSave();
            var Save = PreImportSave with { Session = SpoilerLogHandler.MergeProgress(PreImportSave.Session, Current) };
            return RestoreState(Pack!, new TrackerState { CoreSave = Save });
        }
    }

    public void ApplyConnectionState(InstanceContainer Candidate, string? ImportedSource = null)
    {
        lock (SyncRoot)
        {
            if (ImportedSource is not null)
            {
                PreImportSave ??= CaptureSave();
                ImportedSpoilerSource = ImportedSource;
            }
            Adopt(Candidate);
        }
    }

    private void Adopt(InstanceContainer Candidate)
    {
        World = Candidate.World;
        Reachability = Candidate.Reachability;
        Instance = Candidate.Instance;
        Instance.SetParentContainer(this);
        Pack = Candidate.Pack;
        InitialSave = null;
    }

    public InstanceUpdateResult GenerateInstance(LogicPackDefinition Pack,
        LogicConfiguration Configuration, ResolvedSeedFacts ResolvedFacts)
    {
        lock (SyncRoot) return RecompileCore(Pack, Configuration, ResolvedFacts);
    }

    public InstanceUpdateResult UpdateConfiguration(LogicConfiguration Configuration)
    {
        lock (SyncRoot)
        {
            EnsureLoaded();
            return RecompileCore(Pack!, Configuration, ResolvedFacts);
        }
    }

    public InstanceUpdateResult UpdateConfiguration(IReadOnlyDictionary<string, OptionValue> Changes)
    {
        lock (SyncRoot)
        {
            EnsureLoaded();
            var Values = Configuration!.Values.ToDictionary();
            foreach (var Change in Changes) Values[Change.Key] = Change.Value;
            return UpdateConfiguration(new LogicConfiguration { Values = Values });
        }
    }

    public InstanceUpdateResult UpdateResolvedFacts(ResolvedSeedFacts ResolvedFacts)
    {
        lock (SyncRoot)
        {
            EnsureLoaded();
            return RecompileCore(Pack!, Configuration!, ResolvedFacts);
        }
    }

    public InstanceUpdateResult UpdateResolvedFact(string FactID, OptionValue? Value)
        => SetResolvedFactValues(new Dictionary<string, OptionValue?> { [FactID] = Value });

    public InstanceUpdateResult SetResolvedFactValues(IReadOnlyDictionary<string, OptionValue?> Changes)
    {
        lock (SyncRoot)
        {
            EnsureLoaded();
            var Facts = ResolvedFacts;
            var Values = Facts.Values.ToDictionary();
            foreach (var (ID, Value) in Changes)
            {
                var Definition = Pack!.ResolvedFactDefinitions.FirstOrDefault(x => x.Id == ID);
                if (Definition is null) return new() { ErrorMessage = $"The active pack has no seed fact '{ID}'." };
                if (Value is not null && Definition.GetValueError(Value) is { } Error)
                    return new() { ErrorMessage = Error };
                Values[ID] = new ResolvedFact { Value = Value ?? Definition.EmptyValue, Provenance = FactProvenance.Manual };
            }
            return UpdateResolvedFacts(Facts with { Values = Values });
        }
    }

    public InstanceUpdateResult ApplyPreset(TrackerPresetDefinition Preset)
    {
        lock (SyncRoot)
        {
            EnsureLoaded();
            var Save = CaptureSession();
            var State = Preset.TrackerState;
            var Areas = new[] { Pack!.BaseWorld }
                .Concat(Pack.VariantGroups.SelectMany(x => x.Variants).Select(x => x.World))
                .Concat(Pack.Overlays.Select(x => x.World)).SelectMany(x => x.Areas).ToArray();
            Save.LocationPoolModes.Clear();
            foreach (var Location in Areas.SelectMany(x => x.Locations))
                Save.LocationPoolModes[Location.Id] = State.LocationPoolModes.GetValueOrDefault(Location.Id, State.DefaultLocationPoolMode);
            Save.EntrancePoolModes.Clear();
            foreach (var Entrance in Areas.SelectMany(x => x.Entrances).Where(x => x.CanShuffle))
                Save.EntrancePoolModes[Entrance.Id] = State.EntrancePoolModes.GetValueOrDefault(Entrance.Id, State.DefaultEntrancePoolMode);
            Save.ItemAdjustments.Clear();
            foreach (var Item in State.StartingItems) Save.ItemAdjustments[Item.Key] = Item.Value;
            Save.StartingItemsConfigured = true;
            var Options = Configuration!.Values.ToDictionary();
            foreach (var Option in Preset.Configuration.Values) Options[Option.Key] = Option.Value;
            var Facts = ResolvedFacts;
            var Values = Facts.Values.ToDictionary();
            foreach (var Fact in Preset.Facts)
                Values[Fact.Key] = new ResolvedFact { Value = Fact.Value, Provenance = FactProvenance.Deterministic };
            return RecompileCore(Pack, new LogicConfiguration { Values = Options }, Facts with { Values = Values }, Save);
        }
    }

    public ReachabilityResult CalculateLogic()
    {
        lock (SyncRoot)
        {
            EnsureLoaded();
            RefreshCore();
            return Reachability!;
        }
    }

    public TrackerSessionState CaptureSession()
    {
        lock (SyncRoot)
            return World is null ? InitialSave?.Copy() ?? new() : TrackerSaveSerializer.CaptureSession(Instance, World);
    }

    internal void RestoreSession(TrackerSessionState Save) =>
        TrackerInstanceCreation.ApplySession(World!, Instance, Save);

    public TrackerSaveDefinition CaptureSave()
    {
        lock (SyncRoot)
        {
            EnsureLoaded();
            return new TrackerSaveDefinition
            {
                PackId = World!.PackId,
                PackVersion = World.PackVersion,
                Configuration = Configuration!,
                ResolvedFacts = CaptureResolvedFacts(),
                Session = CaptureSession(),
            };
        }
    }

    public InstanceUpdateResult RestoreSave(LogicPackDefinition Pack, TrackerSaveDefinition Save)
    {
        lock (SyncRoot)
        {
            if (Pack.Id != Save.PackId)
                return new InstanceUpdateResult { Diagnostics = [new CompilationDiagnostic(
                    "SAVE_PACK_MISMATCH", DiagnosticSeverity.Error,
                    $"Save pack '{Save.PackId}' cannot be loaded with pack '{Pack.Id}'.")] };
            return RecompileCore(Pack, Save.Configuration, Save.ResolvedFacts, Save.Session);
        }
    }

    public ExternalItem RegisterExternalItem(TrackerItemReference Reference)
    {
        lock (SyncRoot) return (ExternalItem)Instance.ResolveItem(Reference)!;
    }

    public AdHocItem RegisterAdHocItem(TrackerItemReference Reference)
    {
        lock (SyncRoot) return (AdHocItem)Instance.ResolveItem(Reference)!;
    }

    public TrackerPlayer RegisterPlayer(TrackerPlayerReference Reference)
    {
        lock (SyncRoot) return Instance.ResolvePlayer(Reference)!;
    }

    public LocationObject? ResolveNetworkLocation(string? LocationID, IEnumerable<string>? NetworkIDs)
    {
        lock (SyncRoot)
        {
            EnsureLoaded();
            if (LocationID is not null && Instance!.LocationPool.TryGetValue(LocationID, out var Location) && Location.Active)
                return Location;
            foreach (var NetworkID in NetworkIDs ?? [])
            {
                var Match = World!.LocationsByNetworkId.GetValueOrDefault(NetworkID)?
                    .FirstOrDefault(x => Instance!.LocationPool.ContainsKey(x.ID));
                if (Match is not null) return Instance!.LocationPool[Match.ID];
            }
            return null;
        }
    }

    internal InstanceUpdateResult RecompileCore(LogicPackDefinition Pack,
        LogicConfiguration Configuration, ResolvedSeedFacts ResolvedFacts,
        TrackerSessionState? Save = null)
    {
        Save ??= CaptureSession();
        if (!Save.StartingItemsConfigured)
        {
            foreach (var Item in Pack.DefaultTrackerState.StartingItems.Where(x => x.Value > 0))
                Save.ItemAdjustments.TryAdd(Item.Key, Item.Value);
            Save.StartingItemsConfigured = true;
        }
        var EntranceBindings = ResolvedFacts.EntranceBindings.ToDictionary();
        var EntranceDestinations = ResolvedFacts.EntranceDestinationIds.ToDictionary();
        foreach (var Entrance in Save.EntranceBindings)
        {
            EntranceBindings[Entrance.Key] = Entrance.Value;
            if (Save.EntranceDestinationIds.TryGetValue(Entrance.Key, out var DestinationID))
                EntranceDestinations[Entrance.Key] = DestinationID;
            else
                EntranceDestinations.Remove(Entrance.Key);
        }
        var Compilation = logicCompiler.Compile(new CompilationRequest(Pack, Configuration,
            ResolvedFacts with { EntranceBindings = EntranceBindings, EntranceDestinationIds = EntranceDestinations },
            Save.EntrancePoolModes, Save.LocationPoolModes));
        if (!Compilation.Success || Compilation.World is null)
            return new InstanceUpdateResult { Diagnostics = Compilation.Diagnostics };

        var NewInstance = TrackerInstanceCreation.CreateInstance(this, Pack, Compilation.World, Save, Instance);
        TrackerInstanceCreation.ApplySpoiler(NewInstance, ResolvedFacts, Compilation.World);
        var NewWorld = Compilation.World with { ResolvedFacts = new ResolvedSeedFacts { Values = Compilation.World.ResolvedFacts.Values } };
        var NewReachability = logicCalculation.CalculateLogic(NewWorld, NewInstance);
        TrackerInstanceCreation.ApplyReachability(NewInstance, NewReachability);
        World = NewWorld;
        Instance = NewInstance;
        Reachability = NewReachability;
        InitialSave = null;
        this.Pack = Pack;
        return CurrentUpdate(Compilation.Diagnostics);
    }

    internal InstanceUpdateResult RefreshCore()
    {
        Reachability = logicCalculation.CalculateLogic(World!, Instance!, Reachability);
        TrackerInstanceCreation.ApplyReachability(Instance!, Reachability);
        return CurrentUpdate();
    }

    private ResolvedSeedFacts CaptureResolvedFacts() => World is null ? new() :
        TrackerSaveSerializer.CaptureResolvedFacts(Instance, World!.ResolvedFacts);

    internal InstanceUpdateResult CurrentUpdate(IReadOnlyList<CompilationDiagnostic>? Diagnostics = null) => new()
    {
        Success = true,
        Diagnostics = Diagnostics ?? [],
    };

    internal void EnsureLoaded()
    {
        if (World is null) throw new InvalidOperationException("A world must be compiled before changing tracker state.");
    }
}

/// <summary>The live item, location, hint, and entrance objects. Each object owns its recorded state.</summary>
public sealed class TrackerInstance
{
    private InstanceContainer Parent;
    internal TrackerInstance(InstanceContainer Parent) => this.Parent = Parent;
    public InstanceContainer GetParentContainer() => Parent;
    internal void SetParentContainer(InstanceContainer Parent) => this.Parent = Parent;

    public Dictionary<string, LocationObject> LocationPool { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, HintObject> HintPool { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, ItemObject> ItemPool { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, TrackerPlayer> Players { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ExternalLocation> ExternalLocations { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, EntranceRandoExit> ExitPool { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, EntranceRandoArea> AreaPool { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, TrackerItemReceipt> ReceivedItems { get; } = new(StringComparer.Ordinal);
    public HashSet<string> ManualEvents { get; } = new(StringComparer.Ordinal);
    public bool StartingItemsConfigured { get; set; }
    internal bool PoolModesChanged { get; set; }
    public int TotalLocationCount { get; internal set; }
    public int CheckedLocationCount { get; internal set; }
    public int MarkedLocationCount { get; internal set; }
    public int ReachableUncompletedLocationCount { get; internal set; }
    public bool AllLocationsChecked => TotalLocationCount > 0 && CheckedLocationCount == TotalLocationCount;
    public bool HasCompletionObjectives { get; internal set; }
    public bool CompletionObjectivesSatisfied { get; internal set; }
    public bool IsComplete => HasCompletionObjectives ? CompletionObjectivesSatisfied : AllLocationsChecked;

    public CheckableLocation? GetCheckableLocationByID(string ID) =>
        (CheckableLocation?)LocationPool.GetValueOrDefault(ID) ?? (CheckableLocation?)HintPool.GetValueOrDefault(ID) ?? ExitPool.GetValueOrDefault(ID);

    public IEnumerable<ItemObject> GetValidItemsForLocation(LocationObject? Location, string Filter = "", bool IgnorePlaceability = false,
        IEnumerable<LocationTrackingChange>? PendingAssignments = null)
    {
        var Pending = IgnorePlaceability ? new Dictionary<ItemObject, int>() :
            GetPlacementCountChanges((PendingAssignments ?? []).Where(x => x.Location.ID != Location?.ID));
        return ItemPool.Values.Where(Item => Item.Active && (Location?.CanContainItem(Item) ?? true) &&
            (IgnorePlaceability || Item.CanBePlaced(Location, Pending.GetValueOrDefault(Item))) && SearchStringParser.Filter(new TrackerSearchObject
            { Id = Item.ID, Name = Item.GetName(), ValidItemTypes = Item.Tags.ToArray() }, Filter, Item.GetName()))
            .OrderBy(Item => Item.GetName(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Keep source-location receipts separate; combine locationless awards from the same sender.</summary>
    public IEnumerable<(TrackerItemReceipt Receipt, int Amount)> GetReceivedItemGroups() => ReceivedItems.Values
        .GroupBy(x => (Item: x.Reference.Item.CatalogKey, Sender: x.Reference.Sender?.CatalogKey ?? string.Empty,
            Receipt: x.SourceLocation is null ? null : x.ID))
        .Select(Group => (Receipt: Group.First(), Amount: Group.Sum(x => x.Amount)))
        .OrderBy(x => x.Receipt.GetName(), StringComparer.OrdinalIgnoreCase)
        .ThenBy(x => x.Receipt.Sender?.GetName() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
        .ThenBy(x => x.Receipt.SourceLocation?.GetName(), StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<EntranceRandoDestination> GetEntranceDestinations() => Parent.World!.EntranceDestinations.Values
        .Where(x => x.Entrance is { } Entrance && (Entrance.CanShuffle ||
            Entrance.Tags.Any(Tag => Tag.StartsWith("entrance:", StringComparison.Ordinal))))
        .OrderBy(x => x.Area.GetName(), StringComparer.OrdinalIgnoreCase)
        .ThenBy(x => x.SourceArea?.GetName(), StringComparer.OrdinalIgnoreCase)
        .ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();

    public IReadOnlySet<CompiledEntrance> GetAllowedPathfinderEntrances() => Parent.World!.Entrances.Values
        .Where(x => ExitPool[x.ID].IsChecked()).ToHashSet();

    private IEnumerable<CompiledEntrance> GetPathfinderEntrances(bool IncludeMacroEntrances)
    {
        var Allowed = GetAllowedPathfinderEntrances();
        return Parent.World!.Entrances.Values.Where(x => x.TargetArea is not null && !x.IsUnbound &&
            Allowed.Contains(x) && Parent.Reachability!.ReachableEntrances.Contains(x.ID) &&
            (IncludeMacroEntrances || ExitPool[x.ID].IsTrackable));
    }

    public IReadOnlyList<EntranceRandoArea> GetPathfinderStartingAreas(bool IncludeMacroEntrances) =>
        GetPathfinderEntrances(IncludeMacroEntrances).Select(x => x.Area)
            .DistinctBy(x => x.ID).OrderBy(x => x.GetName(), StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ID, StringComparer.Ordinal).ToArray();

    public IReadOnlyList<EntranceRandoArea> GetPathfinderDestinationAreas(bool IncludeMacroEntrances) =>
        GetPathfinderEntrances(IncludeMacroEntrances).Select(x => x.TargetArea!)
            .DistinctBy(x => x.ID).OrderBy(x => x.GetName(), StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ID, StringComparer.Ordinal).ToArray();

    /// <summary>Item-picker reservations for a batch, without changing any location.</summary>
    public Dictionary<ItemObject, int> GetPlacementCountChanges(IEnumerable<LocationTrackingChange> Changes)
    {
        var Counts = new Dictionary<ItemObject, int>();
        foreach (var Change in Changes.GroupBy(x => x.Location.ID).Select(x => x.Last()))
        {
            var Location = LocationPool[Change.Location.ID];
            if (!Location.Active || Location.IsUnrandomized()) continue;
            if (!Change.HasPlacementAssignment && Change.State != CheckState.Unchecked) continue;
            Count(Location.GetItemAtCheck(), Location.GetOwningPlayer(), -1);
            if (Change.HasPlacementAssignment) Count(Change.Item, Change.Recipient, 1);
            else Count(Location.Randomizeditem.SpoilerLogGivenItem, Location.Randomizeditem.SpoilerLogOwningPlayer, 1);
        }
        return Counts;

        void Count(ItemObject? Item, TrackerPlayer? Recipient, int Amount)
        {
            if (Item is null || Recipient?.IsLocal == false) return;
            Item = ItemPool[Item.ID];
            Counts[Item] = Counts.GetValueOrDefault(Item) + Amount;
        }
    }

    /// <summary>Manual picker limits; imports and network recording do not call this helper.</summary>
    public string? GetPlacementLimitError(IEnumerable<LocationTrackingChange> Changes)
    {
        var Batch = Changes.ToArray();
        var Counts = GetPlacementCountChanges(Batch);
        foreach (var Change in Batch.Where(x => x.HasPlacementAssignment && x.Item is not null &&
            x.Recipient?.IsLocal != false && x.Provenance == FactProvenance.Manual))
        {
            var Item = ItemPool[Change.Item!.ID];
            var Increase = Counts.GetValueOrDefault(Item);
            if (Increase > 0 && Item.MaxAmountInWorld >= 0 && Item.GetAmountPlaced() + Increase > Item.MaxAmountInWorld)
                return $"'{Item.GetName()}' has a maximum of {Item.MaxAmountInWorld} locally owned copies. This assignment would exceed it.";
        }
        return null;
    }

    public ItemObject? ResolveItem(TrackerItemReference Reference, CompiledWorld? World = null)
    {
        if (Reference.Kind == TrackerItemKind.Compiled)
        {
            World ??= Parent.World!;
            if (!string.IsNullOrWhiteSpace(Reference.PackId) && Reference.PackId != World.PackId) return null;
            var ID = Reference.ItemId;
            if (ItemPool.TryGetValue(ID, out var Item)) return Item;
            while (World.ItemAliases.TryGetValue(ID, out var Target)) ID = Target;
            return ItemPool.GetValueOrDefault(ID);
        }
        if (ItemPool.TryGetValue(Reference.CatalogKey, out var Existing))
        {
            ((ExternalItem)Existing).Refresh(Reference);
            return Existing;
        }
        ExternalItem Created = Reference.Kind == TrackerItemKind.AdHoc ? new AdHocItem(Reference) : new ExternalItem(Reference);
        Created.SetParent(this);
        ItemPool.Add(Created.ID, Created);
        return Created;
    }

    public ItemObject? ResolveNetworkItem(TrackerItemReference Reference, CompiledWorld World)
    {
        if (Reference.Kind != TrackerItemKind.External) return ResolveItem(Reference, World);
        var Matches = Reference.NetworkIds.SelectMany(ID => World.ItemsByNetworkId.GetValueOrDefault(ID) ?? [])
            .Concat(Reference.NetworkIds.Select(ID => World.Items.GetValueOrDefault(ID)).OfType<ItemObject>())
            .DistinctBy(Item => Item.ID).ToArray();
        if (Matches.Length == 1) return Matches[0];
        if (World.Items.TryGetValue(Reference.ItemId, out var ByID)) return ByID;
        Matches = World.Items.Values.Where(Item => Item.GetName().Equals(Reference.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return Matches.Length == 1 ? Matches[0] : ResolveItem(Reference, World);
    }

    public TrackerPlayer? ResolvePlayer(TrackerPlayerReference? Reference)
    {
        if (Reference is null) return null;
        if (Players.TryGetValue(Reference.CatalogKey, out var Player)) Player.Refresh(Reference);
        else Players.Add(Reference.CatalogKey, Player = new TrackerPlayer(Reference));
        return Player;
    }

    public ExternalLocation? ResolveExternalLocation(ExternalLocationReference? Reference, TrackerPlayer? Owner = null)
    {
        if (Reference is null) return null;
        if (ExternalLocations.TryGetValue(Reference.CatalogKey, out var Location)) Location.Refresh(Reference, Owner);
        else ExternalLocations.Add(Reference.CatalogKey, Location = new ExternalLocation(Reference, Owner));
        return Location;
    }

    internal void UpdateItems()
    {
        foreach (var Item in ItemPool.Values)
        {
            Item.AquiredLocally.Clear();
            Item.AquiredOnline.Clear();
        }
        foreach (var Receipt in ReceivedItems.Values)
        {
            if (Receipt.Item is not { } Item) continue;
            Item.AquiredOnline.Add(Receipt);
            if (Item.LogicItem != Item) Item.LogicItem.AquiredOnline.Add(Receipt);
        }
    }

    internal ItemObject? CollectItem(LocationObject Location)
    {
        if (!Location.IsChecked() || !Location.IsOwnedByLocalPlayer() ||
            Location.GetItemAtCheck() is not { } Item || Item.AquiredLocally.Contains(Location)) return null;
        Item.AquiredLocally.Add(Location);
        if (Item.LogicItem != Item) Item.LogicItem.AquiredLocally.Add(Location);
        return Item.LogicItem;
    }
}
