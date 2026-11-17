using CheckState = MMR_Tracker_Core.TrackerObjects.CheckState;
using MMR_Tracker_Core.Logic;
using MMR_Tracker_Core.TrackerObjects;
using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Core;
using MMR_Tracker_Core.NetCode;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MMR_Tracker_Frontend
{
    /// <summary>
    /// Desktop integration boundary for the new tracker core. Forms consume the
    /// small view models below instead of reaching into compiled logic structures.
    /// </summary>
    public sealed class CoreTrackerController : ITrackerConnectionHost
    {
        private readonly TrackerExtensionCatalog _extensions;
        private readonly InstalledLogicPackCatalog _installedPacks;

        /// <summary>
        /// Raised after a durable tracker mutation has been committed. Network
        /// clients use this boundary to publish local changes without coupling the
        /// core runtime to sockets or a particular UI.
        /// </summary>
        public event Action StateChanged;

        public CoreTrackerController(
            TrackerExtensionCatalog extensions = null,
            InstalledLogicPackCatalog installedPacks = null,
            TrackerUiOptions uiOptions = null)
        {
            _extensions = extensions ?? TrackerExtensionCatalog.Discover();
            _installedPacks = installedPacks ?? InstalledLogicPackCatalog.Discover();
            UiOptions = uiOptions ?? TrackerUiOptionsStore.Read();
            if (string.IsNullOrWhiteSpace(UiOptions.WinformData.FormFont))
            {
                UiOptions.WinformData.FormFont = FrontendUtils.DefaultFont;
            }
        }

        public InstanceContainer Runtime { get; private set; } = new();
        public LogicPackDefinition Pack { get; private set; }
        public TrackerUiOptions UiOptions { get; set; }
        public bool IsLoaded => Pack is not null && Runtime.World is not null;
        public bool UnsavedChanges { get; private set; }
        public string CurrentSavePath { get; set; } = string.Empty;
        public string CurrentPackPath { get; private set; } = string.Empty;
        public int UndoCount => Runtime.History.UndoStringList.Count;
        public int RedoCount => Runtime.History.RedoStringList.Count;
        public IReadOnlyList<InstalledLogicPack> InstalledPacks => _installedPacks.Packs;
        public IReadOnlyList<string> ExtensionDiagnostics => _extensions.Diagnostics;
        public IReadOnlyList<string> PackDiagnostics => _installedPacks.Diagnostics;
        public bool SupportsSpoilerImport => IsLoaded &&
            _extensions.ForPack<ITrackerSpoilerImporter>(Pack).Count > 0;
        public bool HasImportedSpoiler => Runtime.HasImportedSpoiler;
        public string ImportedSpoilerSource => Runtime.ImportedSpoilerSource;
        public TrackerExtensionCatalog Extensions => _extensions;
        public TrackerConnection Connection { get; set; }
        public Func<string, Task<bool>> SpoilerImportRequested { get; set; }
        public Task<bool> RequestSpoilerImportAsync(string reason, CancellationToken cancellationToken = default) =>
            SpoilerImportRequested?.Invoke(reason) ?? Task.FromResult(false);
        public bool HasPathfinderGraph => IsLoaded && Runtime.World.Areas.Values
            .SelectMany(x => x.Entrances)
            .Any(x => x.CanShuffle);

        public bool IsNetworkManagedLocation(LocationObject location) =>
            Connection?.IsConnected == true && Connection.ManagesLocation(location);

        public IReadOnlyList<UnlockExplanation> GetLocationUnlockExplanations(string locationId)
        {
            if (!IsLoaded || Runtime.Reachability is null) return Array.Empty<UnlockExplanation>();
            return new UnlockExplanationQuery().ExplainLocation(
                Runtime.World,
                Runtime.Reachability,
                locationId);
        }

        public UnlockExplanation GetEntranceUnlockExplanation(string entranceId)
        {
            if (!IsLoaded || Runtime.Reachability is null) return null;
            return new UnlockExplanationQuery().ExplainEntrance(
                Runtime.World,
                Runtime.Reachability,
                entranceId);
        }

        public string FormatUnlockExplanation(UnlockExplanation explanation)
        {
            if (!IsLoaded || Runtime.Reachability is null || explanation is null) return string.Empty;
            return string.Join(
                Environment.NewLine,
                UnlockExplanationFormatter.Format(Runtime.World, explanation));
        }
        public string SpoilerFileFilter => SupportsSpoilerImport
            ? string.Join("|", _extensions.ForPack<ITrackerSpoilerImporter>(Pack)
                .Select(x => $"{x.FileTypeName}|{string.Join(";", x.FileExtensions.Select(FilePattern))}")
                .Distinct(StringComparer.Ordinal)
                .Append("All Files|*.*"))
            : "All Files|*.*";

        public CoreOperationResult LoadPack(string path)
        {
            try
            {
                var pack = LogicPackSerializer.Deserialize(File.ReadAllText(path));
                var runtime = new InstanceContainer();
                var update = runtime.GenerateInstance(pack, new LogicConfiguration(), new ResolvedSeedFacts());
                if (!update.Success)
                {
                    return CoreOperationResult.Fail(FormatDiagnostics(update.Diagnostics));
                }

                Pack = pack;
                Runtime = runtime;
                CurrentPackPath = Path.GetFullPath(path);
                UiOptions.MinimizedHeaders = new HashSet<string>(StringComparer.Ordinal)
                {
                    "Hidden Locations:::Locations",
                };
                UiOptions.ShowOptionsInListBox = null;
                CurrentSavePath = string.Empty;
                UnsavedChanges = false;
                Runtime.History.Clear();
                var result = CoreOperationResult.Ok(FormatWarnings(update.Diagnostics));
                NotifyStateChanged();
                return result;
            }
            catch (Exception ex)
            {
                return CoreOperationResult.Fail(ex.Message);
            }
        }

        public CoreOperationResult Save(string path)
        {
            if (!IsLoaded) return CoreOperationResult.Fail("No tracker world is loaded.");
            try
            {
                var envelope = new FrontendTrackerSave(Runtime.CaptureState())
                {
                    UiOptions = UiOptions,
                    PackSourcePath = CurrentPackPath,
                };
                var serialized = TrackerSaveSerializer.SerializeState(envelope, indented: true);
                TrackerSaveSerializer.WriteFile(path, serialized, UiOptions.CompressSave);
                CurrentSavePath = path;
                UnsavedChanges = false;
                return CoreOperationResult.Ok();
            }
            catch (Exception ex)
            {
                return CoreOperationResult.Fail(ex.Message);
            }
        }

        public CoreOperationResult LoadSave(string path, string knownPackPath = null)
        {
            try
            {
                var state = TrackerSaveSerializer.DeserializeState<FrontendTrackerSave>(TrackerSaveSerializer.ReadFile(path));
                var save = state.CoreSave;
                var candidatePack = Pack;
                var candidatePackPath = CurrentPackPath;

                if (!IsLoaded || !StringComparer.Ordinal.Equals(Pack.Id, save.PackId))
                {
                    knownPackPath ??= ResolveSavedPackPath(path, state.PackSourcePath, save.PackId);
                    if (knownPackPath is null || !File.Exists(knownPackPath))
                    {
                        return CoreOperationResult.Fail($"No installed logic pack matches save pack '{save.PackId}'.");
                    }
                    candidatePack = LogicPackSerializer.Deserialize(File.ReadAllText(knownPackPath));
                    candidatePackPath = Path.GetFullPath(knownPackPath);
                }

                var update = Runtime.RestoreState(candidatePack, state);
                if (!update.Success)
                {
                    return CoreOperationResult.Fail(update.ErrorMessage ?? FormatDiagnostics(update.Diagnostics));
                }
                Pack = candidatePack;
                CurrentPackPath = candidatePackPath;
                CurrentSavePath = path;
                if (state.UiOptions is not null) UiOptions = state.UiOptions;
                UnsavedChanges = false;
                Runtime.History.Clear();
                var result = CoreOperationResult.Ok(FormatWarnings(update.Diagnostics));
                NotifyStateChanged();
                return result;
            }
            catch (Exception ex)
            {
                return CoreOperationResult.Fail(ex.Message);
            }
        }

        public string CaptureState() => IsLoaded
            ? Runtime.CaptureStateJson()
            : string.Empty;

        public CoreOperationResult RestoreCapturedState(string state)
        {
            if (!IsLoaded) return CoreOperationResult.Fail("No tracker world is loaded.");
            var result = RestoreState(state);
            if (result.Success)
            {
                UnsavedChanges = true;
                NotifyStateChanged();
            }
            return result;
        }

        public void CommitExternalChanges(string previousState)
        {
            if (!IsLoaded) return;
            PushUndo(previousState);
        }

        public void MarkUiOptionsChanged() => UnsavedChanges = true;

        public CoreOperationResult Undo()
        {
            Runtime.History.MaxUndo = UiOptions.MaxUndo;
            if (UndoCount == 0) return CoreOperationResult.Ok();
            var result = CoreOperationResult.Ok();
            if (Runtime.History.DoUndo(CaptureState(), state => (result = RestoreState(state)).Success))
            {
                UnsavedChanges = true;
                NotifyStateChanged();
            }
            return result;
        }

        public CoreOperationResult Redo()
        {
            Runtime.History.MaxUndo = UiOptions.MaxUndo;
            if (RedoCount == 0) return CoreOperationResult.Ok();
            var result = CoreOperationResult.Ok();
            if (Runtime.History.DoRedo(CaptureState(), state => (result = RestoreState(state)).Success))
            {
                UnsavedChanges = true;
                NotifyStateChanged();
            }
            return result;
        }

        public CoreOperationResult Refresh()
        {
            if (!IsLoaded) return CoreOperationResult.Fail("No tracker world is loaded.");
            Runtime.CalculateLogic();
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult UpdateOption(string optionId, OptionValue value, bool trackUndo = true)
            => UpdateConfiguration(new Dictionary<string, OptionValue> { [optionId] = value }, trackUndo);

        public CoreOperationResult UpdateConfiguration(IReadOnlyDictionary<string, OptionValue> changes, bool trackUndo = true)
        {
            var previous = CaptureState();
            var update = Runtime.UpdateConfiguration(changes);
            if (!update.Success)
            {
                return CoreOperationResult.Fail(update.ErrorMessage ?? FormatDiagnostics(update.Diagnostics));
            }
            if (trackUndo) PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult ApplyPreset(TrackerPresetDefinition preset)
        {
            var previous = CaptureState();
            var update = Runtime.ApplyPreset(preset);
            if (!update.Success) return CoreOperationResult.Fail(FormatDiagnostics(update.Diagnostics));
            PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult ImportSpoiler(string path)
        {
            if (!SupportsSpoilerImport)
                return CoreOperationResult.Fail($"Spoiler importing is not available for pack '{Pack?.Id}'.");
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return CoreOperationResult.Fail("The selected spoiler log does not exist.");

            try
            {
                var previousState = Runtime.CaptureState();
                var previous = TrackerSaveSerializer.SerializeState(previousState);
                var text = File.ReadAllText(path);
                var sourceName = Path.GetFileName(path);
                var update = Runtime.ImportSpoiler(_extensions, text, sourceName, previousState);
                if (!update.Success)
                    return CoreOperationResult.Fail(update.ErrorMessage ?? FormatDiagnostics(update.Diagnostics));

                PushUndo(previous);
                NotifyStateChanged();
                return CoreOperationResult.Ok(update.Warnings.Concat(FormatWarnings(update.Diagnostics)));
            }
            catch (Exception ex)
            {
                return CoreOperationResult.Fail(ex.Message);
            }
        }

        public CoreOperationResult RemoveSpoilerImport()
        {
            if (!HasImportedSpoiler) return CoreOperationResult.Ok();

            var previousState = Runtime.CaptureState();
            var previous = TrackerSaveSerializer.SerializeState(previousState);
            var update = Runtime.RemoveSpoilerImport(previousState);
            if (!update.Success)
                return CoreOperationResult.Fail(update.ErrorMessage ?? FormatDiagnostics(update.Diagnostics));

            PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok(update.Warnings.Concat(FormatWarnings(update.Diagnostics)));
        }

        public void ApplyConnectionState(InstanceContainer runtime, string importedSource = null)
        {
            Runtime.ApplyConnectionState(runtime, importedSource);
            UnsavedChanges = true;
            NotifyStateChanged();
        }

        public CoreOperationResult UpdateResolvedFact(string factId, OptionValue value, bool trackUndo = true)
        {
            if (!IsLoaded) return CoreOperationResult.Fail("No tracker world is loaded.");
            var previous = CaptureState();
            var update = Runtime.UpdateResolvedFact(factId, value);
            if (!update.Success) return CoreOperationResult.Fail(update.ErrorMessage ?? FormatDiagnostics(update.Diagnostics));
            if (trackUndo) PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult SetLocationState(
            IEnumerable<LocationObject> locations,
            CheckState? requestedState,
            IReadOnlyDictionary<LocationObject, ItemObject> assignments = null,
            bool enforceMark = false,
            bool trackUndo = true)
        {
            var selectedLocations = locations.DistinctBy(x => x.ID, StringComparer.Ordinal).ToArray();
            if (selectedLocations.Length == 0) return CoreOperationResult.Ok();
            var assignmentsById = assignments?
                .GroupBy(x => x.Key.ID, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.Last().Value, StringComparer.Ordinal);
            var previous = trackUndo ? CaptureState() : null;
            var changes = new List<LocationTrackingChange>();
            foreach (var selectedLocation in selectedLocations)
            {
                if (!Runtime.Instance.LocationPool.TryGetValue(selectedLocation.ID, out var location) || !location.Active)
                    return CoreOperationResult.Fail($"The active world has no location '{selectedLocation.ID}'.");
                if (IsNetworkManagedLocation(location))
                    return CoreOperationResult.Fail(
                        $"Location '{location.GetName()}' is controlled by the active connection and cannot be manually changed.");

                // A null state edits assignments while retaining each location's state.
                var state = requestedState ?? location.CheckState;
                if (requestedState == CheckState.Marked &&
                    location.CheckState == CheckState.Marked && !enforceMark)
                {
                    state = CheckState.Unchecked;
                }

                ItemObject assignment = null;
                var hasAssignment = assignmentsById is not null &&
                    assignmentsById.TryGetValue(selectedLocation.ID, out assignment);
                changes.Add(new LocationTrackingChange(location, state)
                {
                    HasPlacementAssignment = hasAssignment,
                    Item = assignment,
                    Provenance = FactProvenance.Manual,
                });
            }

            var mutation = Runtime.RecordManualLocations(changes);
            if (!mutation.Success) return CoreOperationResult.Fail(mutation.ErrorMessage);
            if (trackUndo) PushUndo(previous, skipComparison: true);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public ExternalItem RegisterExternalItem(TrackerItemReference reference) =>
            Runtime.RegisterExternalItem(reference);

        public AdHocItem RegisterAdHocItem(TrackerItemReference reference) =>
            Runtime.RegisterAdHocItem(reference);

        public TrackerPlayer RegisterPlayer(TrackerPlayerReference reference) =>
            Runtime.RegisterPlayer(reference);

        public CoreOperationResult SetLocationPlacement(
            LocationObject location,
            CheckState state,
            ItemObject item,
            TrackerPlayer recipient = null,
            FactProvenance provenance = FactProvenance.Manual,
            bool trackUndo = true)
        {
            if (IsNetworkManagedLocation(location))
                return CoreOperationResult.Fail(
                    $"Location '{location.GetName()}' is controlled by the active connection and cannot be manually assigned.");
            var previous = CaptureState();
            var mutation = provenance == FactProvenance.Manual
                ? Runtime.RecordManualLocations([new LocationTrackingChange(location, state)
                {
                    HasPlacementAssignment = state != CheckState.Unchecked,
                    Item = item,
                    Recipient = recipient,
                }])
                : Runtime.RecordLocation(location, state, item, recipient, provenance);
            if (!mutation.Success) return CoreOperationResult.Fail(mutation.ErrorMessage);
            if (trackUndo) PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult SetRandomizedState(
            IEnumerable<string> locationIds,
            RandomizedState mode,
            bool trackUndo = true)
        {
            var previous = trackUndo ? CaptureState() : null;
            var ids = (locationIds ?? Array.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            foreach (var id in ids)
            {
                var location = Runtime.Instance.GetCheckableLocationByID(id);
                if (location is null || !location.Active)
                {
                    return CoreOperationResult.Fail($"The active world has no location '{id}'.");
                }
                if (location is LocationObject itemLocation && IsNetworkManagedLocation(itemLocation))
                {
                    return CoreOperationResult.Fail(
                        $"Location '{location.GetName()}' is controlled by the active connection and cannot change pool membership.");
                }
            }

            var mutation = Runtime.SetRandomizedState(ids, mode);
            if (!mutation.Success)
            {
                return CoreOperationResult.Fail(
                    mutation.ErrorMessage ?? FormatDiagnostics(mutation.Diagnostics));
            }
            if (trackUndo) PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult SetStartingItemCounts(
            IReadOnlyDictionary<string, int> counts,
            bool trackUndo = true)
        {
            var previous = CaptureState();
            var clampedCounts = (counts ?? new Dictionary<string, int>(StringComparer.Ordinal))
                .ToDictionary(x => x.Key, x => ClampStartingItemCount(x.Key, x.Value), StringComparer.Ordinal);
            var mutation = Runtime.ReplaceStartingItemCounts(clampedCounts);
            if (!mutation.Success) return CoreOperationResult.Fail(mutation.ErrorMessage);
            if (trackUndo) PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult SetStartingItemCount(string itemId, int count, bool trackUndo = true)
        {
            var previous = CaptureState();
            var mutation = Runtime.SetStartingItemCount(itemId, ClampStartingItemCount(itemId, count));
            if (!mutation.Success) return CoreOperationResult.Fail(mutation.ErrorMessage);
            if (trackUndo) PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        private int ClampStartingItemCount(string itemId, int count)
        {
            var item = Runtime.Instance.ResolveItem(TrackerItemReference.Compiled(itemId), Runtime.World);
            return item is null ? Math.Max(0, count) : Math.Clamp(count, 0, item.GetMaxStartingItemCount());
        }

        public CoreOperationResult SetEntrance(
            EntranceRandoExit entrance,
            EntranceRandoDestination destination,
            CheckState state,
            bool trackUndo = true) => SetEntranceStates(
                [new EntranceTrackingChange(entrance, state) { Destination = destination }],
                trackUndo);

        public CoreOperationResult SetExistingEntranceState(
            EntranceRandoExit entrance,
            CheckState state,
            bool trackUndo = true) => SetEntranceStates(
                [new EntranceTrackingChange(entrance, state) { Destination = entrance.Destination }],
                trackUndo);

        public CoreOperationResult SetEntranceStates(
            IEnumerable<EntranceTrackingChange> changes,
            bool trackUndo = true)
        {
            var batch = changes
                .GroupBy(x => x.Entrance.ID, StringComparer.Ordinal)
                .Select(x => x.Last())
                .ToArray();
            if (batch.Length == 0) return CoreOperationResult.Ok();
            var previous = trackUndo ? CaptureState() : null;
            var mutation = Runtime.RecordEntrances(batch, UiOptions.AutoCheckCoupleEntrances);
            if (!mutation.Success) return CoreOperationResult.Fail(mutation.ErrorMessage);
            if (trackUndo) PushUndo(previous, skipComparison: true);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult SetStarred(IEnumerable<string> ids, bool starred)
        {
            var previous = CaptureState();
            var mutation = Runtime.SetStarred(ids.Distinct(StringComparer.Ordinal), starred);
            if (!mutation.Success) return CoreOperationResult.Fail(mutation.ErrorMessage);
            PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult SetHidden(IEnumerable<string> ids, bool hidden)
        {
            var previous = CaptureState();
            var mutation = Runtime.SetHidden(ids.Distinct(StringComparer.Ordinal), hidden);
            if (!mutation.Success) return CoreOperationResult.Fail(mutation.ErrorMessage);
            PushUndo(previous);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public CoreOperationResult SetHintStates(
            IEnumerable<CoreHintChange> changes,
            bool trackUndo = true)
        {
            var batch = changes
                .GroupBy(x => x.Hint.ID, StringComparer.Ordinal)
                .Select(x => x.Last())
                .Select(change => new HintTrackingChange(change.Hint, change.State, change.Text))
                .ToArray();
            if (batch.Length == 0) return CoreOperationResult.Ok();
            var previous = CaptureState();
            var mutation = Runtime.RecordHints(batch, UiOptions.CheckHintMarkItem, x => !IsNetworkManagedLocation(x));
            if (!mutation.Success) return CoreOperationResult.Fail(mutation.ErrorMessage);

            if (trackUndo) PushUndo(previous, skipComparison: true);
            NotifyStateChanged();
            return CoreOperationResult.Ok();
        }

        public IReadOnlyList<CoreLocationListEntry> GetLocations()
        {
            if (!IsLoaded) return Array.Empty<CoreLocationListEntry>();
            var categories = GetAreaSortOrder();
            return Runtime.Instance.LocationPool.Values.Cast<CheckableLocation>()
                .Concat(Runtime.Instance.HintPool.Values)
                .Where(location => location.Active)
                .SelectMany(location => location.GetDisplayEntries())
                .Select(row => new CoreLocationListEntry(row))
                .OrderByDescending(x => x.IsStarred)
                .ThenBy(x => categories.GetValueOrDefault(x.AreaName.ToLowerInvariant(), int.MaxValue))
                .ThenBy(x => x.AreaName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public IReadOnlyList<CoreReceivedItemListEntry> GetReceivedItemDisplayEntries()
        {
            if (!IsLoaded) return Array.Empty<CoreReceivedItemListEntry>();
            return Runtime.Instance.GetReceivedItemGroups()
                .Select(group => new CoreReceivedItemListEntry(group.Receipt, group.Amount))
                .ToArray();
        }

        public IReadOnlyList<CoreEntranceListEntry> GetEntrances(bool includeInactiveCandidates = false)
        {
            if (!IsLoaded) return Array.Empty<CoreEntranceListEntry>();
            return Runtime.Instance.ExitPool.Values
                .Where(x => x.Active)
                .Select(x => new CoreEntranceListEntry(x))
                .Where(x => x.Entrance.CanShuffle && (includeInactiveCandidates || x.IsTrackable))
                .OrderByDescending(x => x.IsStarred)
                .ThenBy(x => x.SourceAreaName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public IReadOnlyDictionary<string, int> GetAreaSortOrder() => !IsLoaded
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : Pack.AreaOrder
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select((name, index) => (name, index))
                .ToDictionary(x => x.name, x => x.index, StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<ItemObject> GetItems(string filter = null) => !IsLoaded
            ? Array.Empty<ItemObject>()
            : Runtime.Instance.GetValidItemsForLocation(null, filter ?? string.Empty, IgnorePlaceability: true)
                .OrderBy(x => x.GetName(), StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.ID, StringComparer.Ordinal)
                .ToArray();

        public IReadOnlyList<ItemObject> GetItemsForLocation(
            CoreLocationListEntry location,
            string filter = null,
            IEnumerable<CoreLocationAssignment> pendingAssignments = null)
        {
            if (!IsLoaded || location?.ItemLocation is not { } itemLocation) return Array.Empty<ItemObject>();
            if (!Runtime.Instance.LocationPool.TryGetValue(itemLocation.ID, out itemLocation) || !itemLocation.Active)
                return Array.Empty<ItemObject>();
            var pending = (pendingAssignments ?? Array.Empty<CoreLocationAssignment>())
                .Select(x => new LocationTrackingChange(x.Location, x.Location.CheckState)
                {
                    HasPlacementAssignment = true,
                    Item = x.Item,
                });
            return Runtime.Instance.GetValidItemsForLocation(itemLocation, filter ?? string.Empty, PendingAssignments: pending)
                .OrderBy(item => item.GetName(), StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.ID, StringComparer.Ordinal)
                .ToArray();
        }

        public IReadOnlyList<ItemObject> GetLogicItems(string filter = null) => !IsLoaded
            ? Array.Empty<ItemObject>()
            : Runtime.Instance.ItemPool.Values
                .Where(x => x.IsActivePackItem && Matches(filter, x.GetName(), x.ID, string.Join(' ', x.Tags)))
                .OrderBy(x => x.GetName(), StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.ID, StringComparer.Ordinal)
                .ToArray();

        public IReadOnlyList<CoreOptionListEntry> GetOptions()
        {
            if (!IsLoaded) return Array.Empty<CoreOptionListEntry>();
            return Pack.Options
                .Where(IsOptionActive)
                .OrderBy(x => x.Order)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(option => new CoreOptionListEntry(
                    option,
                    Runtime.World.Configuration.Values.GetValueOrDefault(option.Id) ?? option.DefaultValue))
                .ToArray();
        }

        public IReadOnlyList<object> GetOptionDisplayEntries() => GetOptions()
            .SelectMany(option => option.Definition is SetOptionDefinition set
                ? new object[] { option }.Concat(set.Choices
                    .Where(IsChoiceActive)
                    .Select(choice => (object)new CoreSetOptionChoiceListEntry(option, choice)))
                : [option])
            .ToArray();

        public bool IsOptionActive(OptionDefinition option) => IsLoaded &&
            LogicCompiler.IsConditionActive(
                option.ActiveWhen,
                Runtime.World.Configuration,
                Runtime.World.ResolvedFacts);

        public IReadOnlyList<TrickDefinition> GetTricks() => IsLoaded
            ? Pack.Tricks.Where(IsOptionActive).OrderBy(x => x.Order)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray()
            : Array.Empty<TrickDefinition>();

        public bool IsChoiceActive(ChoiceDefinition choice) => IsLoaded &&
            LogicCompiler.IsConditionActive(
                choice.ActiveWhen,
                Runtime.World.Configuration,
                Runtime.World.ResolvedFacts);

        public IReadOnlyList<EntranceRandoDestination> GetEntranceDestinations(string filter = null)
        {
            if (!IsLoaded) return Array.Empty<EntranceRandoDestination>();
            return Runtime.Instance.GetEntranceDestinations()
                .Where(x => Matches(filter, x.Area.GetName(), x.SourceArea?.GetName(), x.Id, x.Area.ID))
                .ToArray();
        }

        public IReadOnlyList<EntranceRandoArea> GetPathfinderStartingAreas(bool includeMacroEntrances)
        {
            if (!IsLoaded) return Array.Empty<EntranceRandoArea>();
            return Runtime.Instance.GetPathfinderStartingAreas(includeMacroEntrances).ToArray();
        }

        public IReadOnlyList<EntranceRandoArea> GetPathfinderDestinationAreas(bool includeMacroEntrances)
        {
            if (!IsLoaded) return Array.Empty<EntranceRandoArea>();
            return Runtime.Instance.GetPathfinderDestinationAreas(includeMacroEntrances).ToArray();
        }

        public WorldPathfinderResult FindPaths(
            EntranceRandoArea startArea,
            EntranceRandoArea destinationArea,
            bool includeRedundantPaths)
        {
            if (!IsLoaded)
            {
                return new WorldPathfinderResult { ErrorMessage = "No tracker world is loaded." };
            }
            return new MMR_Tracker_Core.Pathfinder().FindPaths(
                Runtime.World,
                Runtime.Reachability,
                startArea,
                destinationArea,
                new WorldPathfinderOptions
                {
                    IncludeRedundantPaths = includeRedundantPaths,
                    AllowedEntrances = Runtime.Instance.GetAllowedPathfinderEntrances(),
                });
        }

        public WorldPathfinderResult FindPaths(
            string startAreaId,
            string destinationAreaId,
            bool includeRedundantPaths)
        {
            if (!IsLoaded)
            {
                return new WorldPathfinderResult { ErrorMessage = "No tracker world is loaded." };
            }

            return new MMR_Tracker_Core.Pathfinder().FindPaths(
                Runtime.World,
                Runtime.Reachability,
                startAreaId,
                destinationAreaId,
                new WorldPathfinderOptions
                {
                    IncludeRedundantPaths = includeRedundantPaths,
                    AllowedEntrances = Runtime.Instance.GetAllowedPathfinderEntrances(),
                });
        }

        public string ItemName(string itemId) => itemId is not null && Runtime.Instance.ItemPool.TryGetValue(itemId, out var item)
            ? item.GetName()
            : itemId ?? "Empty";

        public string AreaName(string areaId) => areaId is not null && Runtime.World.Areas.TryGetValue(areaId, out var area)
            ? area.GetName()
            : areaId ?? string.Empty;

        public string EntranceName(string entranceId) => Runtime.World.Areas.Values
            .SelectMany(x => x.Entrances)
            .FirstOrDefault(x => StringComparer.Ordinal.Equals(x.ID, entranceId))?.GetName()            ?? entranceId;

        public static bool Matches(string filter, params string[] values)
        {
            if (string.IsNullOrWhiteSpace(filter)) return true;
            var alternatives = filter.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return alternatives.Any(term => values.Any(value =>
                value?.Contains(term.TrimStart('#'), StringComparison.OrdinalIgnoreCase) == true));
        }

        public static bool FilterSearch(string filter, CoreSearchData value) =>
            MMR_Tracker_Core.SearchStringParser.Filter(
                new TrackerSearchObject
                {
                    Starred = value.Starred,
                    Id = value.Id,
                    Name = value.Name,
                    OriginalItem = value.OriginalItem,
                    AssignedItem = value.RandomizedItem,
                    Area = value.Area,
                    ValidItemTypes = value.ValidItemTypes?.ToArray(),
                },
                filter ?? string.Empty,
                value.Display ?? value.Name ?? value.Id ?? string.Empty);

        private CoreOperationResult RestoreState(string json)
        {
            try
            {
                var update = Runtime.RestoreState(Pack, TrackerSaveSerializer.DeserializeState(json),
                    Connection is null ? null : Connection.RestoreState);
                if (!update.Success) return CoreOperationResult.Fail(update.ErrorMessage ?? FormatDiagnostics(update.Diagnostics));
                return CoreOperationResult.Ok();
            }
            catch (Exception ex)
            {
                return CoreOperationResult.Fail(ex.Message);
            }
        }

        private void PushUndo(string previous, bool skipComparison = false)
        {
            if (string.IsNullOrWhiteSpace(previous)) return;
            Runtime.History.MaxUndo = UiOptions.MaxUndo;
            if (skipComparison) Runtime.History.SaveState(previous);
            else if (!Runtime.History.SaveState(previous, CaptureState())) return;
            UnsavedChanges = true;
        }

        private void NotifyStateChanged() => StateChanged?.Invoke();

        private static string FormatDiagnostics(IEnumerable<CompilationDiagnostic> diagnostics) =>
            string.Join(Environment.NewLine, diagnostics.Select(x => $"{x.Code}: {x.Message}"));

        private static string FilePattern(string extension) =>
            extension == "*" ? "*.*" : $"*.{extension.TrimStart('.', '*')}";

        private static IReadOnlyList<string> FormatWarnings(IEnumerable<CompilationDiagnostic> diagnostics) =>
            diagnostics
                .Where(x => x.Severity != DiagnosticSeverity.Error)
                .Select(x => $"{x.Code}: {x.Message}")
                .Distinct(StringComparer.Ordinal)
                .ToArray();

        private string ResolveSavedPackPath(string savePath, string savedPackPath, string packId)
        {
            if (!string.IsNullOrWhiteSpace(savedPackPath))
            {
                if (Path.IsPathRooted(savedPackPath) && File.Exists(savedPackPath)) return savedPackPath;
                var relative = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(savePath)!, savedPackPath));
                if (File.Exists(relative)) return relative;
            }
            return _installedPacks.Find(packId)?.Path;
        }

    }

    public sealed record FrontendTrackerSave : TrackerState
    {
        public FrontendTrackerSave() { }
        public FrontendTrackerSave(TrackerState state) : base(state) { }

        public TrackerUiOptions UiOptions { get; init; }
        public string PackSourcePath { get; init; }
    }

    public sealed record CoreOperationResult(bool Success, string ErrorMessage)
    {
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public static CoreOperationResult Ok(IEnumerable<string> warnings = null) => new(true, null)
        {
            Warnings = warnings?.ToArray() ?? Array.Empty<string>(),
        };
        public static CoreOperationResult Fail(string message) => new(false, message ?? "The operation failed.");
    }

    public sealed record CoreHintChange(
        HintObject Hint,
        CheckState State,
        string Text);

    public sealed record CoreSearchData
    {
        public string Id { get; init; }
        public string Name { get; init; }
        public string Display { get; init; }
        public string Area { get; init; }
        public string OriginalItem { get; init; }
        public string RandomizedItem { get; init; }
        public IReadOnlyCollection<string> ValidItemTypes { get; init; }
        public bool Starred { get; init; }
    }

    public sealed class CoreAreaHeader(
        string areaName,
        EntranceRandoArea navigationArea = null)
    {
        public CoreAreaHeader(EntranceRandoArea area) : this(area.GetName(), area) { }
        public EntranceRandoArea NavigationArea { get; } = navigationArea;
        public EntranceRandoArea Area => NavigationArea;
        public string AreaId { get; } = areaName;
        public string AreaName { get; } = areaName;
        public override string ToString() => $"{AreaName.ToUpperInvariant()}:";
    }

    public sealed class CoreLocationListEntry
    {
        public CoreLocationListEntry(LocationDisplayEntry row)
        {
            Row = row;
        }

        public LocationDisplayEntry Row { get; }
        public string Key => Row.Key;
        public CheckableLocation Location => Row.Location;
        public LocationObject ItemLocation => Location as LocationObject;
        public HintObject Hint => Location as HintObject;
        public IReadOnlyList<CompiledLogicEntry> LogicEntries => Row.LogicEntries;
        public string Id => Location.ID;
        public string Name => Row.Name;
        public string AreaId => AreaName;
        public string AreaName => Row.AreaName;
        public EntranceRandoArea NavigationArea => Row.NavigationArea;
        public CheckState State => Location.CheckState;
        public bool Available => Row.Available;
        public bool IsStarred => Location.Starred;
        public bool IsHidden => Location.Hidden;
        public bool IsHint => Hint is not null;
        public string HintText => Hint?.HintText;
        public string SpoilerHintText => Hint?.SpoilerHintText;
        public RandomizedState PoolMode => Location.RandomizedState;
        public IEnumerable<ResolvedFactDefinition> Facts => Row.Facts;
        public string FactText => Row.FactText;
        public CoreSearchData SearchData => new()
        {
            Id = Id,
            Name = Name,
            Display = ToString(),
            Area = IsHint ? "hints" : AreaName,
            OriginalItem = ItemLocation?.OriginalItem?.ID,
            RandomizedItem = IsHint ? Hint.GetKnownHintText() : ItemLocation?.GetItemAtCheck()?.ID,
            ValidItemTypes = IsHint ? ["hint"] : ItemLocation.ValidItemTypes,
            Starred = IsStarred,
        };
        public string AssignedItemName => ItemLocation is null || !ItemLocation.HasItem()
            ? null
            : ItemLocation.IsEmpty()
                ? "Empty"
                : ItemLocation.GetItemAtCheck()?.GetName() ?? "Unknown Item";
        public string PlacementDisplayName => ItemLocation?.GetOwningPlayer() is TrackerPlayer recipient
            ? $"{AssignedItemName} [Player: {recipient.GetName()}]"
            : AssignedItemName;

        public override string ToString()
        {
            var star = IsStarred ? "*" : string.Empty;
            var factText = FactText;
            var facts = string.IsNullOrEmpty(factText) ? string.Empty : $" [{factText}]";
            if (IsHint)
                return State == CheckState.Unchecked
                    ? $"{Name}{star}{facts}"
                    : $"{Name}: {Hint.GetKnownHintText() ?? "Unknown"}{star}{facts}";
            return State switch
            {
                _ when PoolMode == RandomizedState.Unrandomized => $"{PlacementDisplayName ?? "Empty"}: {Name} (Unrandomized){star}{facts}",
                CheckState.Marked => $"{Name}: {PlacementDisplayName ?? "Unknown"}{star}{facts}",
                CheckState.Checked => $"{PlacementDisplayName ?? "Empty"}: {Name}{star}{facts}",
                _ => $"{Name}{star}{facts}",
            };
        }
    }

    public sealed class CoreEntranceListEntry
    {
        public CoreEntranceListEntry(EntranceRandoExit entrance)
        {
            EntranceRandoExit = entrance;
        }

        public EntranceRandoExit EntranceRandoExit { get; }
        public CompiledEntrance Entrance => EntranceRandoExit.Entrance;
        public EntranceRandoArea Area => EntranceRandoExit.SourceArea;
        public EntranceRandoDestination Destination => EntranceRandoExit.Destination;
        public string Id => EntranceRandoExit.ID;
        public string Name => EntranceRandoExit.GetName();
        public string SourceAreaId => SourceAreaName;
        public string SourceAreaName => string.IsNullOrWhiteSpace(Entrance.DisplayArea)
            ? EntranceRandoExit.SourceArea.GetName()
            : Entrance.DisplayArea;
        public bool IsTrackable => EntranceRandoExit.IsTrackable;
        public RandomizedState PoolMode => EntranceRandoExit.RandomizedState;
        public bool Available => EntranceRandoExit.Available;
        public CheckState State => EntranceRandoExit.CheckState;
        public bool IsStarred => EntranceRandoExit.Starred;
        public bool IsHidden => EntranceRandoExit.Hidden;
        public string DestinationAreaId => EntranceRandoExit.DestinationArea?.ID;
        public string DestinationEntranceId => EntranceRandoExit.DestinationEntrance?.ID;
        public string DestinationDisplayName => Destination?.ToString();
        public IEnumerable<ResolvedFactDefinition> Facts => EntranceRandoExit.GetFacts();
        public string FactText => EntranceRandoExit.GetFactText();
        public CoreSearchData SearchData => new()
        {
            Id = Id,
            Name = Name,
            Display = ToString(),
            Area = SourceAreaName,
            OriginalItem = Entrance.OriginalTargetArea?.GetName(),
            RandomizedItem = DestinationDisplayName,
            ValidItemTypes = ["exit"],
            Starred = IsStarred,
        };

        public override string ToString()
        {
            var star = IsStarred ? "*" : string.Empty;
            var factText = FactText;
            var facts = string.IsNullOrEmpty(factText) ? string.Empty : $" [{factText}]";
            return State switch
            {
                CheckState.Marked => $"{Name}: {DestinationDisplayName}{star}{facts}",
                CheckState.Checked => $"{DestinationDisplayName}: {Name}{star}{facts}",
                _ => $"{Name}{star}{facts}",
            };
        }
    }

    public sealed record CoreStartingItemListEntry(ItemObject Item, int Count)
    {
        public string Id => Item.ID;
        public string Name => Item.GetName();
        public CoreSearchData SearchData => new()
        {
            Id = Id,
            Name = Name,
            Display = ToString(),
            Area = "starting item",
            OriginalItem = Name,
            RandomizedItem = Name,
            ValidItemTypes = Item.Tags,
        };
        public override string ToString() => $"{Name} X{Count}";
    }

    public sealed record CoreReceivedItemListEntry(TrackerItemReceipt Receipt, int Amount)
    {
        public string Name => Receipt.Item?.GetName() ?? Receipt.Reference.Item.Name;
        public CoreSearchData SearchData => new()
        {
            Id = Receipt.Reference.ReceiptId,
            Name = Name,
            Display = ToString(),
            Area = "online item",
            OriginalItem = Name,
            RandomizedItem = Name,
            ValidItemTypes = Receipt.Item?.Tags,
        };
        public override string ToString() => Receipt.SourceLocation is { } location
            ? $"{Name}: {location.GetName()} [Player: {Receipt.Sender?.GetName() ?? "Unknown Player"}]"
            : $"{Name} X{Amount}: {Receipt.Sender?.GetName() ?? "Unknown Player"}";
    }

    public sealed record CoreArchipelagoRemoteHintListEntry(TrackerArchipelagoHint Hint)
    {
        public string Name => string.IsNullOrWhiteSpace(Hint.ItemName)
            ? $"Archipelago Item {Hint.ItemId}"
            : Hint.ItemName;
        public CoreSearchData SearchData => new()
        {
            Id = $"ap-hint:{Hint.LocationId}:{Hint.FindingPlayer}",
            Name = Name,
            Display = ToString(),
            Area = "Archipelago Item Hints",
            OriginalItem = Name,
            RandomizedItem = Hint.LocationName,
            ValidItemTypes = ["hint", "archipelago"],
        };
        public override string ToString() =>
            $"{Name}: {Hint.LocationName} [Player: {Hint.FindingPlayerName}]";
    }

    public sealed record CoreOptionListEntry(OptionDefinition Definition, OptionValue Value)
    {
        public string Id => Definition.Id;
        public string Name => Definition.Name;
        public string Category => string.IsNullOrWhiteSpace(Definition.Category)
            ? "Options"
            : $"Options: {Definition.Category.Replace('.', '/')}";
        public string ValueText => (Definition, Value) switch
        {
            (BooleanOptionDefinition, BooleanOptionValue boolean) => boolean.Value.ToString(),
            (NumberOptionDefinition, NumberOptionValue number) => number.Value.ToString(),
            (ChoiceOptionDefinition choice, ChoiceOptionValue selected) =>
                choice.Choices.FirstOrDefault(x => x.Value == selected.Value)?.Name ?? selected.Value,
            (SetOptionDefinition, SetOptionValue set) when set.Mode == SetSelectionMode.Specific =>
                set.Values.Count == 0 ? "None" : string.Join(", ", set.Values),
            (_, SetOptionValue set) => set.Mode.ToString(),
            _ => Value?.ToString() ?? string.Empty,
        };
        public CoreSearchData SearchData => new()
        {
            Id = Id,
            Name = Name,
            Display = ToString(),
            Area = "Options",
            OriginalItem = ValueText,
            RandomizedItem = ValueText,
            ValidItemTypes = ["Option", Definition switch
            {
                BooleanOptionDefinition => "Toggle",
                NumberOptionDefinition => "Int",
                ChoiceOptionDefinition => "Choice",
                SetOptionDefinition => "Multi",
                _ => "Option",
            }],
            Starred = true,
        };
        public override string ToString() => $"{Name}: {ValueText}";
    }

    public sealed record CoreSetOptionChoiceListEntry(
        CoreOptionListEntry Parent,
        ChoiceDefinition Choice)
    {
        public bool Selected => Parent.Value is SetOptionValue set &&
            (set.Mode == SetSelectionMode.All || set.Values.Contains(Choice.Value));
        public string Category => Parent.Category;
        public CoreSearchData SearchData => new()
        {
            Id = $"{Parent.Id}:{Choice.Value}",
            Name = Choice.Name,
            Display = ToString(),
            Area = "Options",
            OriginalItem = Selected.ToString(),
            RandomizedItem = Selected.ToString(),
            ValidItemTypes = ["Option", "Multi"],
            Starred = true,
        };
        public override string ToString() => $"  [{(Selected ? 'X' : ' ')}] {Choice.Name}";
    }
}


