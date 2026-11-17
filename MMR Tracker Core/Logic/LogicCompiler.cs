using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

public enum DiagnosticSeverity
{
    Information,
    Warning,
    Error,
}

public sealed record CompilationDiagnostic(
    string Code,
    DiagnosticSeverity Severity,
    string Message,
    string? SubjectId = null);

public sealed class CompilationDiagnostics
{
    private readonly List<CompilationDiagnostic> _diagnostics = [];

    public IReadOnlyList<CompilationDiagnostic> Items => _diagnostics;
    public bool HasErrors => _diagnostics.Any(x => x.Severity == DiagnosticSeverity.Error);

    public void Warning(string code, string message, string? subjectId = null) =>
        _diagnostics.Add(new CompilationDiagnostic(code, DiagnosticSeverity.Warning, message, subjectId));

    public void Error(string code, string message, string? subjectId = null) =>
        _diagnostics.Add(new CompilationDiagnostic(code, DiagnosticSeverity.Error, message, subjectId));
}

public sealed record CompilationRequest(
    LogicPackDefinition Pack,
    LogicConfiguration Configuration,
    ResolvedSeedFacts ResolvedFacts,
    IReadOnlyDictionary<string, RandomizedState>? EntrancePoolModes = null,
    IReadOnlyDictionary<string, RandomizedState>? LocationPoolModes = null);

/// <summary>Selects the seed's world layout and reduces pack expressions to runtime access rules.</summary>
public sealed class LogicCompiler
{
    public static bool IsConditionActive(
        LogicExpression expression,
        LogicConfiguration configuration,
        ResolvedSeedFacts resolvedFacts)
    {
        var diagnostics = new CompilationDiagnostics();
        return new CompileTimeExpressionEvaluator(
            configuration.Values,
            resolvedFacts,
            diagnostics).Evaluate(expression) == true;
    }

    public CompilationResult Compile(CompilationRequest request)
    {
        request = request with { ResolvedFacts = request.ResolvedFacts.WithDefaults(request.Pack.ResolvedFactDefinitions) };
        var diagnostics = new CompilationDiagnostics();
        ValidatePackHeader(request.Pack, diagnostics);

        var normalized = OptionNormalizer.Normalize(
            request.Pack,
            request.Configuration,
            request.ResolvedFacts,
            diagnostics);

        if (diagnostics.HasErrors)
        {
            return Failure(diagnostics);
        }

        var compileTime = new CompileTimeExpressionEvaluator(
            normalized.Values,
            request.ResolvedFacts,
            diagnostics,
            request.Pack.DefaultTrackerState,
            request.LocationPoolModes,
            request.EntrancePoolModes);

        var aliases = BuildAliases(request.Pack.TransformRules, compileTime, diagnostics);
        var fragments = SelectFragments(request.Pack, compileTime, diagnostics);
        var sourceItems = new Dictionary<string, ItemDefinition>(StringComparer.Ordinal);
        var sourceAreas = new Dictionary<string, AreaDefinition>(StringComparer.Ordinal);

        MergeFragment(request.Pack.BaseWorld, "base", false, sourceItems, sourceAreas, diagnostics);
        foreach (var fragment in fragments.Variants)
        {
            MergeFragment(fragment.World, fragment.Id, false, sourceItems, sourceAreas, diagnostics);
        }
        foreach (var overlay in fragments.Overlays)
        {
            MergeFragment(overlay.World, overlay.Id, true, sourceItems, sourceAreas, diagnostics);
        }

        var patches = BuildExpressionPatches(request.Pack.TransformRules, compileTime, diagnostics);
        var expressionCompiler = new ExpressionCompiler(
            compileTime,
            request.Pack.Symbols,
            aliases,
            diagnostics);

        var stateDimensions = CompileStateDimensions(request.Pack.StateDimensions, diagnostics);
        var items = CompileItems(
            request.Pack.Id,
            request.Pack.GameId,
            sourceItems.Values,
            compileTime,
            aliases,
            diagnostics);
        var areas = CompileAreas(
            sourceAreas.Values,
            compileTime,
            expressionCompiler,
            patches,
            request.ResolvedFacts,
            request.Pack.DefaultTrackerState,
            request.EntrancePoolModes,
            stateDimensions,
            items,
            aliases,
            diagnostics);
        var objectives = request.Pack.Objectives
            .Where(x => compileTime.EvaluateRequired(x.EnabledWhen, x.Id, "objective activation"))
            .Select(x => new CompiledObjective(
                x.Id,
                x.Name,
                expressionCompiler.Compile(x.Requirement, x.Id),
                x.RequiredForCompletion))
            .ToArray();

        ValidateWorld(items, areas, objectives, stateDimensions, diagnostics);
        if (diagnostics.HasErrors)
        {
            return Failure(diagnostics);
        }

        var entrances = areas.Values
            .SelectMany(x => x.Entrances)
            .ToDictionary(x => x.ID, StringComparer.Ordinal);
        foreach (var entrance in entrances.Values)
        {
            entrance.LinkAreas(areas);
        }
        var entranceDestinations = entrances.Values
            .Where(x => x.OriginalTargetArea is not null)
            .ToDictionary(x => x.ID, x => new EntranceRandoDestination(x), StringComparer.Ordinal);
        foreach (var assignment in request.ResolvedFacts.EntranceDestinationIds)
        {
            if (!entrances.TryGetValue(assignment.Key, out var source))
            {
                // Seed/session evidence for entities disabled by the current options is
                // deliberately retained and becomes active again after recompilation.
                continue;
            }
            if (!entranceDestinations.TryGetValue(assignment.Value, out var destination))
            {
                // The receiving entrance can likewise belong to an inactive variant.
                continue;
            }
            var assignedTargetAreaId = request.ResolvedFacts.EntranceBindings
                .GetValueOrDefault(source.ID);
            if (assignedTargetAreaId is not null &&
                !StringComparer.Ordinal.Equals(assignedTargetAreaId, destination.Area.ID))
            {
                diagnostics.Error(
                    "ENTRANCE_DESTINATION_TARGET_MISMATCH",
                    $"Entrance '{assignment.Key}' is bound to area '{assignedTargetAreaId}', but destination entrance '{assignment.Value}' enters '{destination.Area.ID}'.",
                    assignment.Key);
                continue;
            }
        }
        var locationLogicEntries = areas.Values
            .SelectMany(x => x.Locations)
            .GroupBy(x => x.ID, StringComparer.Ordinal)
            .ToDictionary(
                x => x.Key,
                x => (IReadOnlyList<CompiledLocationLogic>)x.ToArray(),
                StringComparer.Ordinal);
        var itemsByNetworkId = items.Values
            .SelectMany(item => item.NetworkIds.Select(networkId => (networkId, item)))
            .GroupBy(x => x.networkId, StringComparer.Ordinal)
            .ToDictionary(
                x => x.Key,
                x => (IReadOnlyList<ItemObject>)x.Select(y => y.item).Distinct().ToArray(),
                StringComparer.Ordinal);
        var locationsByNetworkId = areas.Values
            .SelectMany(x => x.Locations)
            .SelectMany(location => location.NetworkIds.Select(networkId => (networkId, location)))
            .GroupBy(x => x.networkId, StringComparer.Ordinal)
            .ToDictionary(
                x => x.Key,
                x => (IReadOnlyList<CompiledLocationLogic>)x.Select(y => y.location).Distinct().ToArray(),
                StringComparer.Ordinal);

        if (diagnostics.HasErrors)
        {
            return Failure(diagnostics);
        }

        var dependencies = DependencyIndexBuilder.Build(areas.Values, objectives);
        var world = new CompiledWorld
        {
            PackId = request.Pack.Id,
            GameId = request.Pack.GameId,
            PackVersion = request.Pack.Version,
            Configuration = normalized,
            ResolvedFacts = request.ResolvedFacts,
            Items = items,
            Areas = areas,
            Entrances = entrances,
            EntranceDestinations = entranceDestinations,
            LocationLogicEntries = locationLogicEntries,
            ItemsByNetworkId = itemsByNetworkId,
            LocationsByNetworkId = locationsByNetworkId,
            StateDimensions = stateDimensions,
            Objectives = objectives,
            DefaultTrackerState = request.Pack.DefaultTrackerState,
            ItemAliases = aliases,
            Dependencies = dependencies,
        };

        return new CompilationResult { World = world, Diagnostics = diagnostics.Items };
    }

    private static void ValidatePackHeader(LogicPackDefinition pack, CompilationDiagnostics diagnostics)
    {
        if (pack.SchemaVersion != LogicPackDefinition.CurrentSchemaVersion)
        {
            diagnostics.Error(
                "PACK_SCHEMA_UNSUPPORTED",
                $"Pack schema {pack.SchemaVersion} is not supported; expected {LogicPackDefinition.CurrentSchemaVersion}.");
        }
        if (string.IsNullOrWhiteSpace(pack.Id))
        {
            diagnostics.Error("PACK_ID_REQUIRED", "A logic pack must have a stable ID.");
        }
    }

    private static IReadOnlyDictionary<string, string> BuildAliases(
        IEnumerable<WorldTransformRule> rules,
        CompileTimeExpressionEvaluator compileTime,
        CompilationDiagnostics diagnostics)
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rule in rules.OfType<ItemAliasRule>())
        {
            if (!compileTime.EvaluateRequired(rule.When, rule.Id, "item alias rule"))
            {
                continue;
            }

            if (!aliases.TryAdd(rule.FromItemId, rule.ToItemId))
            {
                diagnostics.Error("ITEM_ALIAS_DUPLICATE", $"Multiple aliases target item '{rule.FromItemId}'.", rule.Id);
            }
        }

        foreach (var itemId in aliases.Keys)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var current = itemId;
            while (aliases.TryGetValue(current, out var target))
            {
                if (!visited.Add(current))
                {
                    diagnostics.Error("ITEM_ALIAS_CYCLE", $"Item alias cycle includes '{current}'.", current);
                    break;
                }
                current = target;
            }
        }

        return aliases;
    }

    private static (IReadOnlyList<WorldVariantDefinition> Variants, IReadOnlyList<WorldOverlayDefinition> Overlays)
        SelectFragments(
            LogicPackDefinition pack,
            CompileTimeExpressionEvaluator compileTime,
            CompilationDiagnostics diagnostics)
    {
        var variants = new List<WorldVariantDefinition>();
        foreach (var group in pack.VariantGroups)
        {
            var selected = group.Variants
                .Where(x => compileTime.EvaluateRequired(x.SelectedWhen, $"{group.Id}/{x.Id}", "variant selector"))
                .ToArray();

            if (selected.Length > 1)
            {
                diagnostics.Error(
                    "VARIANT_AMBIGUOUS",
                    $"Variant group '{group.Id}' selected more than one source: {string.Join(", ", selected.Select(x => x.Id))}.",
                    group.Id);
            }
            else if (selected.Length == 0 && group.Required)
            {
                diagnostics.Error(
                    "VARIANT_UNRESOLVED",
                    $"Variant group '{group.Id}' did not select a source. Check its option and fact selectors.",
                    group.Id);
            }
            else if (selected.Length == 1)
            {
                variants.Add(selected[0]);
            }
        }

        var overlays = pack.Overlays
            .Where(x => compileTime.EvaluateRequired(x.SelectedWhen, x.Id, "overlay selector"))
            .ToArray();
        return (variants, overlays);
    }

    private static void MergeFragment(
        WorldFragmentDefinition fragment,
        string sourceId,
        bool replaceExisting,
        Dictionary<string, ItemDefinition> items,
        Dictionary<string, AreaDefinition> areas,
        CompilationDiagnostics diagnostics)
    {
        foreach (var item in fragment.Items)
        {
            if (!replaceExisting && items.ContainsKey(item.Id))
            {
                diagnostics.Error("ITEM_DUPLICATE", $"Source '{sourceId}' duplicates item '{item.Id}'.", item.Id);
                continue;
            }
            items[item.Id] = item;
        }

        foreach (var area in fragment.Areas)
        {
            if (!replaceExisting && areas.ContainsKey(area.Id))
            {
                diagnostics.Error("AREA_DUPLICATE", $"Source '{sourceId}' duplicates area '{area.Id}'.", area.Id);
                continue;
            }
            areas[area.Id] = area;
        }
    }

    private static RandomizedState GetEntrancePoolMode(
        TrackerDefaultState defaults,
        EntranceDefinition entrance,
        IReadOnlyDictionary<string, RandomizedState>? poolModes)
    {
        var defaultMode = defaults.EntrancePoolModes.GetValueOrDefault(entrance.Id, defaults.DefaultEntrancePoolMode);
        return poolModes?.GetValueOrDefault(entrance.Id, defaultMode) ?? defaultMode;
    }

    private static IReadOnlyDictionary<(LogicTargetKind Kind, string Id), IReadOnlyList<ExpressionPatchRule>>
        BuildExpressionPatches(
            IEnumerable<WorldTransformRule> rules,
            CompileTimeExpressionEvaluator compileTime,
            CompilationDiagnostics diagnostics)
    {
        var result = new Dictionary<(LogicTargetKind, string), List<ExpressionPatchRule>>();
        foreach (var rule in rules.OfType<ExpressionPatchRule>())
        {
            if (!compileTime.EvaluateRequired(rule.When, rule.Id, "expression patch rule"))
            {
                continue;
            }

            var key = (rule.TargetKind, rule.TargetId);
            if (!result.TryGetValue(key, out var list))
            {
                list = [];
                result[key] = list;
            }
            list.Add(rule);
        }

        return result.ToDictionary(x => x.Key, x => (IReadOnlyList<ExpressionPatchRule>)x.Value);
    }

    private static IReadOnlyDictionary<string, StateDimensionDefinition> CompileStateDimensions(
        IEnumerable<StateDimensionDefinition> definitions,
        CompilationDiagnostics diagnostics)
    {
        var result = new Dictionary<string, StateDimensionDefinition>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            if (!result.TryAdd(definition.Id, definition))
            {
                diagnostics.Error("STATE_DIMENSION_DUPLICATE", $"State dimension '{definition.Id}' is duplicated.", definition.Id);
                continue;
            }
            if (!definition.Values.Contains(definition.DefaultValue, StringComparer.Ordinal))
            {
                diagnostics.Error(
                    "STATE_DEFAULT_INVALID",
                    $"Default '{definition.DefaultValue}' is not valid for state dimension '{definition.Id}'.",
                    definition.Id);
            }
            if (definition.UnconstrainedValue is not null &&
                !definition.Values.Contains(definition.UnconstrainedValue, StringComparer.Ordinal))
            {
                diagnostics.Error(
                    "STATE_UNCONSTRAINED_INVALID",
                    $"Unconstrained value '{definition.UnconstrainedValue}' is not valid for state dimension '{definition.Id}'.",
                    definition.Id);
            }
        }
        return result;
    }

    private static IReadOnlyDictionary<string, ItemObject> CompileItems(
        string packId,
        string gameId,
        IEnumerable<ItemDefinition> definitions,
        CompileTimeExpressionEvaluator compileTime,
        IReadOnlyDictionary<string, string> aliases,
        CompilationDiagnostics diagnostics)
    {
        var result = new Dictionary<string, ItemObject>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            if (!compileTime.EvaluateRequired(definition.EnabledWhen, definition.Id, "item activation"))
            {
                continue;
            }

            var id = ResolveAlias(definition.Id, aliases);
            var item = new ItemObject(
                packId,
                gameId,
                id,
                definition.Name,
                definition.Tags,
                definition.NetworkIds)
            {
                StartingItemAllowed = definition.ValidStartingItem,
                MaxAmountInWorld = definition.MaxAmountInWorld,
            };
            if (result.TryGetValue(id, out var current))
            {
                result[id] = new ItemObject(
                    packId,
                    gameId,
                    id,
                    current.GetName(),
                    current.Tags.Concat(item.Tags).ToHashSet(StringComparer.Ordinal),
                    current.NetworkIds.Concat(item.NetworkIds).ToHashSet(StringComparer.Ordinal))
                {
                    StartingItemAllowed = definition.Id == id ? item.StartingItemAllowed : current.StartingItemAllowed,
                    MaxAmountInWorld = definition.Id == id ? item.MaxAmountInWorld : current.MaxAmountInWorld,
                };
            }
            else
            {
                result[id] = item;
            }
        }
        return result;
    }

    private static IReadOnlyDictionary<string, EntranceRandoArea> CompileAreas(
        IEnumerable<AreaDefinition> definitions,
        CompileTimeExpressionEvaluator compileTime,
        ExpressionCompiler expressionCompiler,
        IReadOnlyDictionary<(LogicTargetKind Kind, string Id), IReadOnlyList<ExpressionPatchRule>> patches,
        ResolvedSeedFacts facts,
        TrackerDefaultState defaults,
        IReadOnlyDictionary<string, RandomizedState>? poolModes,
        IReadOnlyDictionary<string, StateDimensionDefinition> stateDimensions,
        IReadOnlyDictionary<string, ItemObject> items,
        IReadOnlyDictionary<string, string> aliases,
        CompilationDiagnostics diagnostics)
    {
        var result = new Dictionary<string, EntranceRandoArea>(StringComparer.Ordinal);
        var seenEntityIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var area in definitions)
        {
            if (!compileTime.EvaluateRequired(area.EnabledWhen, area.Id, "area activation"))
            {
                continue;
            }

            var locations = area.Locations
                .Where(x => compileTime.EvaluateRequired(x.EnabledWhen, x.Id, "location activation"))
                .Select(x =>
                {
                    if (x.OriginalItemId is { } originalId)
                    {
                        var itemId = ResolveAlias(originalId, aliases);
                        if (!items.ContainsKey(itemId))
                            diagnostics.Error("ORIGINAL_ITEM_NOT_FOUND",
                                $"Location '{x.Id}' uses unknown original item '{itemId}'.", x.Id);
                    }
                    return new CompiledLocationLogic(
                        x.Id,
                        x.Name,
                        x.DisplayArea,
                        x.Kind,
                        x.ValidItemTypes,
                        expressionCompiler.Compile(ApplyPatches(x.Requirement, LogicTargetKind.Location, x.Id, patches), x.Id),
                        x.OriginalItemId,
                        x.Tags,
                        x.NetworkIds) { FactIds = x.FactIds };
                })
                .ToArray();

            var events = area.Events
                .Where(x => compileTime.EvaluateRequired(x.EnabledWhen, x.Id, "event activation"))
                .Select(x => new CompiledEvent(
                    x.Id,
                    expressionCompiler.Compile(ApplyPatches(x.Requirement, LogicTargetKind.Event, x.Id, patches), x.Id)) { FactIds = x.FactIds })
                .ToArray();

            var entrances = area.Entrances
                .Where(x => compileTime.EvaluateRequired(x.EnabledWhen, x.Id, "entrance activation"))
                .Select(x =>
                {
                    var canShuffle = x.CanShuffle;
                    var mode = canShuffle ? GetEntrancePoolMode(defaults, x, poolModes) : RandomizedState.Unrandomized;
                    var target = mode switch
                    {
                        RandomizedState.Randomized or RandomizedState.ForcedJunk => facts.EntranceBindings.GetValueOrDefault(x.Id),
                        _ => x.TargetAreaId,
                    };
                    return new CompiledEntrance(
                        x.Id,
                        string.IsNullOrWhiteSpace(x.Name) ? x.Id : x.Name,
                        x.DisplayArea,
                        x.ReverseEntranceId,
                        x.TargetAreaId,
                        target,
                        expressionCompiler.Compile(ApplyPatches(x.Requirement, LogicTargetKind.Entrance, x.Id, patches), x.Id),
                        canShuffle,
                        x.StateEffects,
                        x.Tags) { FactIds = x.FactIds };
                })
                .ToArray();

            var transitions = area.StateTransitions
                .Where(x => compileTime.EvaluateRequired(x.EnabledWhen, x.Id, "state transition activation"))
                .Select(x => new CompiledStateTransition(
                    x.Id,
                    expressionCompiler.Compile(ApplyPatches(x.Requirement, LogicTargetKind.StateTransition, x.Id, patches), x.Id),
                    x.StateEffects) { FactIds = x.FactIds })
                .ToArray();

            var expansions = area.StateExpansions.Select(expansion =>
            {
                if (!stateDimensions.TryGetValue(expansion.DimensionId, out var dimension))
                {
                    diagnostics.Error(
                        "AREA_STATE_EXPANSION_DIMENSION_NOT_FOUND",
                        $"Area '{area.Id}' expands unknown state dimension '{expansion.DimensionId}'.",
                        area.Id);
                    return null;
                }
                foreach (var value in expansion.ContinueRequirements.Keys.Where(
                             value => !dimension.Values.Contains(value, StringComparer.Ordinal)))
                {
                    diagnostics.Error(
                        "AREA_STATE_EXPANSION_VALUE_INVALID",
                        $"Area '{area.Id}' has a continuation requirement for invalid '{expansion.DimensionId}' value '{value}'.",
                        area.Id);
                }
                foreach (var value in expansion.IncludedValues.Where(
                             value => !dimension.Values.Contains(value, StringComparer.Ordinal)))
                {
                    diagnostics.Error(
                        "AREA_STATE_EXPANSION_VALUE_INVALID",
                        $"Area '{area.Id}' includes invalid '{expansion.DimensionId}' value '{value}'.",
                        area.Id);
                }
                var requirements = expansion.ContinueRequirements.ToDictionary(
                    x => x.Key,
                    x => expressionCompiler.Compile(
                        x.Value,
                        $"{area.Id}/{expansion.DimensionId}/{x.Key}"),
                    StringComparer.Ordinal);
                return new CompiledAreaStateExpansion(
                    expansion.DimensionId,
                    dimension.Values,
                    expansion.IncludedValues.ToHashSet(StringComparer.Ordinal),
                    expansion.ExpandForward,
                    requirements);
            }).Where(x => x is not null).Cast<CompiledAreaStateExpansion>().ToArray();

            foreach (var duplicate in expansions
                         .GroupBy(x => x.DimensionId, StringComparer.Ordinal)
                         .Where(x => x.Count() > 1))
            {
                diagnostics.Error(
                    "AREA_STATE_EXPANSION_DUPLICATE",
                    $"Area '{area.Id}' expands state dimension '{duplicate.Key}' more than once.",
                    area.Id);
            }

            ValidateInitialStates(area, stateDimensions, diagnostics);
            ValidateStateEffects(entrances.SelectMany(x => x.StateEffects).Concat(transitions.SelectMany(x => x.StateEffects)), stateDimensions, diagnostics);

            foreach (var entityId in entrances.Select(x => x.ID)
                         .Concat(transitions.Select(x => x.ID)))
            {
                if (!seenEntityIds.Add(entityId))
                {
                    diagnostics.Error("ENTITY_ID_DUPLICATE", $"Runtime entity ID '{entityId}' is not globally unique.", entityId);
                }
            }
            result[area.Id] = new EntranceRandoArea(
                area.Id,
                area.Name,
                area.IsStart,
                area.InitialStates,
                locations,
                events,
                entrances,
                transitions,
                expansions,
                area.Tags);
        }

        foreach (var area in result.Values)
        {
            foreach (var entrance in area.Entrances.Where(x => x.TargetAreaId is not null))
            {
                if (!result.ContainsKey(entrance.TargetAreaId!))
                {
                    diagnostics.Error(
                        "ENTRANCE_TARGET_NOT_FOUND",
                        $"Entrance '{entrance.ID}' targets unknown area '{entrance.TargetAreaId}'.",
                        entrance.ID);
                }
            }
        }

        return result;
    }

    private static LogicExpression ApplyPatches(
        LogicExpression expression,
        LogicTargetKind kind,
        string id,
        IReadOnlyDictionary<(LogicTargetKind Kind, string Id), IReadOnlyList<ExpressionPatchRule>> patches)
    {
        if (!patches.TryGetValue((kind, id), out var applicable))
        {
            return expression;
        }

        foreach (var patch in applicable)
        {
            expression = patch.Mode switch
            {
                ExpressionPatchMode.Replace => patch.Expression,
                ExpressionPatchMode.And => new AllExpression(expression, patch.Expression),
                ExpressionPatchMode.Or => new AnyExpression(expression, patch.Expression),
                _ => expression,
            };
        }
        return expression;
    }

    private static void ValidateInitialStates(
        AreaDefinition area,
        IReadOnlyDictionary<string, StateDimensionDefinition> dimensions,
        CompilationDiagnostics diagnostics)
    {
        foreach (var state in area.InitialStates)
        {
            foreach (var value in state)
            {
                ValidateStateValue(value.Key, value.Value, area.Id, dimensions, diagnostics);
            }
        }
    }

    private static void ValidateStateEffects(
        IEnumerable<StateEffectDefinition> effects,
        IReadOnlyDictionary<string, StateDimensionDefinition> dimensions,
        CompilationDiagnostics diagnostics)
    {
        foreach (var effect in effects)
        {
            ValidateStateValue(effect.DimensionId, effect.Value, effect.DimensionId, dimensions, diagnostics);
        }
    }

    private static void ValidateStateValue(
        string dimensionId,
        string value,
        string subjectId,
        IReadOnlyDictionary<string, StateDimensionDefinition> dimensions,
        CompilationDiagnostics diagnostics)
    {
        if (!dimensions.TryGetValue(dimensionId, out var dimension))
        {
            diagnostics.Error("STATE_DIMENSION_NOT_FOUND", $"Unknown state dimension '{dimensionId}'.", subjectId);
        }
        else if (!dimension.Values.Contains(value, StringComparer.Ordinal))
        {
            diagnostics.Error("STATE_VALUE_INVALID", $"'{value}' is not valid for state dimension '{dimensionId}'.", subjectId);
        }
    }

    private static void ValidateWorld(
        IReadOnlyDictionary<string, ItemObject> items,
        IReadOnlyDictionary<string, EntranceRandoArea> areas,
        IReadOnlyList<CompiledObjective> objectives,
        IReadOnlyDictionary<string, StateDimensionDefinition> stateDimensions,
        CompilationDiagnostics diagnostics)
    {
        if (!areas.Values.Any(x => x.IsRoot))
        {
            diagnostics.Error("WORLD_START_REQUIRED", "The compiled world has no starting area.");
        }

        var eventIds = areas.Values
            .SelectMany(x => x.Events)
            .Select(x => x.ID)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var area in areas.Values)
        {
            foreach (var location in area.Locations)
            {
                ValidateRuntimeExpression(location.Requirement, location.ID, items, areas, eventIds, stateDimensions, diagnostics);
            }
            foreach (var worldEvent in area.Events)
            {
                ValidateRuntimeExpression(worldEvent.Requirement, worldEvent.ID, items, areas, eventIds, stateDimensions, diagnostics);
            }
            foreach (var entrance in area.Entrances)
            {
                ValidateRuntimeExpression(entrance.Requirement, entrance.ID, items, areas, eventIds, stateDimensions, diagnostics);
            }
            foreach (var transition in area.StateTransitions)
            {
                ValidateRuntimeExpression(transition.Requirement, transition.ID, items, areas, eventIds, stateDimensions, diagnostics);
            }
            foreach (var expansion in area.StateExpansions)
            {
                foreach (var requirement in expansion.ContinueRequirements)
                {
                    ValidateRuntimeExpression(
                        requirement.Value,
                        $"{area.ID}/{expansion.DimensionId}/{requirement.Key}",
                        items,
                        areas,
                        eventIds,
                        stateDimensions,
                        diagnostics);
                }
            }
        }
        foreach (var objective in objectives)
        {
            ValidateRuntimeExpression(objective.Requirement, objective.ID, items, areas, eventIds, stateDimensions, diagnostics);
        }
        foreach (var locationEntries in areas.Values.SelectMany(x => x.Locations).GroupBy(x => x.ID, StringComparer.Ordinal))
        {
            ValidatePlacementConsistency(locationEntries.Select(x => x.OriginalItemId), "original", locationEntries.Key);
        }
        foreach (var duplicate in objectives.GroupBy(x => x.ID, StringComparer.Ordinal).Where(x => x.Count() > 1))
        {
            diagnostics.Error("OBJECTIVE_ID_DUPLICATE", $"Objective ID '{duplicate.Key}' is duplicated.", duplicate.Key);
        }

        void ValidatePlacementConsistency(IEnumerable<string?> itemIds, string kind, string locationId)
        {
            var distinct = itemIds.Where(x => x is not null).Distinct(StringComparer.Ordinal).ToArray();
            if (distinct.Length > 1)
            {
                diagnostics.Error(
                    "LOCATION_PLACEMENT_CONFLICT",
                    $"Location '{locationId}' has conflicting {kind} item metadata across its logic entries: {string.Join(", ", distinct)}.",
                    locationId);
            }
        }
    }

    private static void ValidateRuntimeExpression(
        LogicExpression expression,
        string subjectId,
        IReadOnlyDictionary<string, ItemObject> items,
        IReadOnlyDictionary<string, EntranceRandoArea> areas,
        IReadOnlySet<string> events,
        IReadOnlyDictionary<string, StateDimensionDefinition> stateDimensions,
        CompilationDiagnostics diagnostics,
        bool negated = false)
    {
        switch (expression)
        {
            case ConstantExpression:
                return;
            case CheckedLocationCountExpression locations:
                foreach (var id in locations.LocationIds)
                {
                    if (!areas.Values.Any(area => area.Locations.Any(x => x.ID == id && x.Kind == LocationDefinitionKind.Item)))
                        diagnostics.Error("LOGIC_LOCATION_NOT_FOUND", $"Logic references unknown item location '{id}'.", subjectId);
                }
                if (locations.Minimum < 0)
                    diagnostics.Error("LOGIC_LOCATION_COUNT_INVALID", "Checked location requirements cannot use a negative minimum.", subjectId);
                return;
            case LocationItemExpression placement:
                if (!areas.Values.Any(area => area.Locations.Any(x => x.ID == placement.LocationId)))
                    diagnostics.Error("LOGIC_LOCATION_NOT_FOUND", $"Logic references unknown location '{placement.LocationId}'.", subjectId);
                if (!items.ContainsKey(placement.ItemId))
                    diagnostics.Error("LOGIC_ITEM_NOT_FOUND", $"Logic references unknown item '{placement.ItemId}'.", subjectId);
                return;
            case EntranceDestinationExpression entrance:
                ValidateEntrance(entrance.EntranceId);
                ValidateEntrance(entrance.DestinationId);
                return;
            case EntranceAreaExpression entrance:
                ValidateEntrance(entrance.EntranceId);
                if (!areas.ContainsKey(entrance.AreaId))
                    diagnostics.Error("LOGIC_AREA_NOT_FOUND", $"Logic references unknown area '{entrance.AreaId}'.", subjectId);
                return;
            case StateReferenceExpression reference:
                if (negated)
                    diagnostics.Error("LOGIC_STATE_REFERENCE_NEGATION", "A state-preserving reference cannot be negated because its result grows during calculation.", subjectId);
                if (reference.Dimensions.Count == 0 && reference.UnrandomizedDimensions.Count == 0)
                    diagnostics.Error("LOGIC_STATE_REFERENCE_DIMENSIONS", "A state-preserving reference must name at least one dimension.", subjectId);
                foreach (var id in reference.Dimensions.Concat(reference.UnrandomizedDimensions).Distinct().Where(id => !stateDimensions.ContainsKey(id)))
                    diagnostics.Error("LOGIC_STATE_NOT_FOUND", $"Logic references unknown state dimension '{id}'.", subjectId);
                if (reference.Reference is not (ItemCountExpression or ItemGroupCountExpression or ItemGroupSumExpression or EventExpression))
                    diagnostics.Error("LOGIC_STATE_REFERENCE_TARGET", "A state-preserving reference must resolve to an item, item group, or event.", subjectId);
                else
                    ValidateRuntimeExpression(reference.Reference, subjectId, items, areas, events, stateDimensions, diagnostics);
                return;
            case StateExpression state:
                if (!stateDimensions.TryGetValue(state.DimensionId, out var dimension))
                {
                    diagnostics.Error("LOGIC_STATE_NOT_FOUND", $"Logic references unknown state dimension '{state.DimensionId}'.", subjectId);
                }
                else
                {
                    foreach (var value in state.Values.Where(x => !dimension.Values.Contains(x, StringComparer.Ordinal)))
                    {
                        diagnostics.Error("LOGIC_STATE_VALUE_INVALID", $"Logic references invalid value '{value}' for '{state.DimensionId}'.", subjectId);
                    }
                }
                return;
            case StateConstraintExpression constraint:
                if (!stateDimensions.TryGetValue(constraint.DimensionId, out var constraintDimension))
                {
                    diagnostics.Error("LOGIC_STATE_NOT_FOUND", $"Logic references unknown state dimension '{constraint.DimensionId}'.", subjectId);
                }
                else
                {
                    foreach (var value in new[] { constraint.UnknownValue, constraint.RequiredValue }
                                 .Where(x => !constraintDimension.Values.Contains(x, StringComparer.Ordinal)))
                    {
                        diagnostics.Error("LOGIC_STATE_VALUE_INVALID", $"Logic references invalid value '{value}' for '{constraint.DimensionId}'.", subjectId);
                    }
                }
                return;
            case ItemCountExpression item:
                if (!items.ContainsKey(item.ItemId))
                {
                    diagnostics.Error("LOGIC_ITEM_NOT_FOUND", $"Logic references unknown item '{item.ItemId}'.", subjectId);
                }
                if (item.Minimum < 0)
                {
                    diagnostics.Error("LOGIC_ITEM_COUNT_INVALID", "Item requirements cannot use a negative minimum.", subjectId);
                }
                return;
            case ItemGroupCountExpression group:
                foreach (var itemId in group.ItemIds)
                {
                    if (!items.ContainsKey(itemId))
                    {
                        diagnostics.Error("LOGIC_ITEM_NOT_FOUND", $"Logic references unknown item '{itemId}'.", subjectId);
                    }
                }
                return;
            case ItemGroupSumExpression sum:
                if (sum.Minimum < 0)
                {
                    diagnostics.Error("LOGIC_ITEM_COUNT_INVALID", "Item requirements cannot use a negative minimum.", subjectId);
                }
                foreach (var itemId in sum.Groups.SelectMany(x => x.ItemIds))
                {
                    if (!items.ContainsKey(itemId))
                    {
                        diagnostics.Error("LOGIC_ITEM_NOT_FOUND", $"Logic references unknown item '{itemId}'.", subjectId);
                    }
                }
                return;
            case EventExpression worldEvent:
                if (worldEvent.Required && !events.Contains(worldEvent.EventId))
                {
                    diagnostics.Error("LOGIC_EVENT_NOT_FOUND", $"Logic references unknown event '{worldEvent.EventId}'.", subjectId);
                }
                if (negated)
                {
                    diagnostics.Error(
                        "LOGIC_EVENT_NEGATION_UNSUPPORTED",
                        "Negating a globally acquired event is non-monotonic; model it as a path-state dimension instead.",
                        subjectId);
                }
                return;
            case AllExpression all:
                foreach (var term in all.Terms)
                {
                    ValidateRuntimeExpression(term, subjectId, items, areas, events, stateDimensions, diagnostics, negated);
                }
                return;
            case AnyExpression any:
                foreach (var term in any.Terms)
                {
                    ValidateRuntimeExpression(term, subjectId, items, areas, events, stateDimensions, diagnostics, negated);
                }
                return;
            case NotExpression not:
                ValidateRuntimeExpression(not.Term, subjectId, items, areas, events, stateDimensions, diagnostics, !negated);
                return;
            case OptionExpression:
            case FactExpression:
            case PoolStateExpression:
            case SymbolExpression:
            case ConfiguredItemCountExpression:
            case ConfiguredItemGroupCountExpression:
            case ConfiguredCheckedLocationCountExpression:
                diagnostics.Error(
                    "LOGIC_EXPRESSION_NOT_COMPILED",
                    $"Compile-time expression '{expression.GetType().Name}' remained in runtime logic.",
                    subjectId);
                return;
        }

        void ValidateEntrance(string id)
        {
            if (!areas.Values.Any(area => area.Entrances.Any(x => x.ID == id)))
                diagnostics.Error("LOGIC_ENTRANCE_NOT_FOUND", $"Logic references unknown entrance '{id}'.", subjectId);
        }
    }

    private static string ResolveAlias(string itemId, IReadOnlyDictionary<string, string> aliases)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (aliases.TryGetValue(itemId, out var target) && visited.Add(itemId))
        {
            itemId = target;
        }
        return itemId;
    }

    private static CompilationResult Failure(CompilationDiagnostics diagnostics) =>
        new() { Diagnostics = diagnostics.Items };
}
