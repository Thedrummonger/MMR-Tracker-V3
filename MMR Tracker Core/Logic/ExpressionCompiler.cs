using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

/// <summary>Expands symbols and aliases, resolves compile-time conditions and counts, and simplifies requirements.</summary>
internal sealed class ExpressionCompiler(
    CompileTimeExpressionEvaluator compileTime,
    IReadOnlyDictionary<string, LogicExpression> symbols,
    IReadOnlyDictionary<string, string> aliases,
    CompilationDiagnostics diagnostics)
{
    private readonly Dictionary<string, LogicExpression> _compiledSymbols = new(StringComparer.Ordinal);

    public LogicExpression Compile(LogicExpression expression, string? subjectId = null) =>
        Compile(expression, subjectId, new HashSet<string>(StringComparer.Ordinal));

    private LogicExpression Compile(
        LogicExpression expression,
        string? subjectId,
        HashSet<string> expandingSymbols)
    {
        switch (expression)
        {
            case ConstantExpression:
                return expression;
            case OptionExpression:
            case FactExpression:
            case PoolStateExpression:
                return compileTime.Evaluate(expression, subjectId) switch
                {
                    true => LogicExpression.True,
                    false => LogicExpression.False,
                    null => LogicExpression.False,
                };
            case AllExpression all:
                return CompileAll(all.Terms, subjectId, expandingSymbols);
            case AnyExpression any:
                return CompileAny(any.Terms, subjectId, expandingSymbols);
            case NotExpression not:
                return CompileNot(not.Term, subjectId, expandingSymbols);
            case ItemCountExpression item:
                return item with { ItemId = ResolveAlias(item.ItemId) };
            case LocationItemExpression placement:
                return placement with { ItemId = ResolveAlias(placement.ItemId) };
            case CheckedLocationCountExpression locations:
                return locations with { LocationIds = locations.LocationIds.Distinct(StringComparer.Ordinal).ToArray() };
            case ConfiguredCheckedLocationCountExpression locations:
            {
                var minimum = compileTime.Evaluate(locations.Minimum, subjectId ?? "checked location count");
                if (!minimum.HasValue) return LogicExpression.False;
                if (minimum.Value <= 0) return LogicExpression.True;
                if (minimum.Value > int.MaxValue)
                {
                    diagnostics.Error("LOGIC_LOCATION_COUNT_INVALID", "Checked location requirement exceeds the supported count.", subjectId);
                    return LogicExpression.False;
                }
                return new CheckedLocationCountExpression
                {
                    LocationIds = locations.LocationIds.Distinct(StringComparer.Ordinal).ToArray(),
                    Minimum = (int)minimum.Value,
                };
            }
            case EntranceDestinationExpression:
            case EntranceAreaExpression:
                return expression;
            case ConfiguredItemCountExpression configuredItem:
                return CompileConfiguredItem(configuredItem, subjectId);
            case ItemGroupCountExpression group:
                return group with { ItemIds = group.ItemIds.Select(ResolveAlias).Distinct(StringComparer.Ordinal).ToArray() };
            case ItemGroupSumExpression sum:
                return sum with { Groups = CompileRuntimeGroups(sum.Groups) };
            case ConfiguredItemGroupCountExpression configured:
                return CompileConfiguredGroup(configured, subjectId);
            case EventExpression:
            case StateExpression:
            case StateConstraintExpression:
                return expression;
            case SymbolExpression symbol:
                return ExpandSymbol(symbol, subjectId, expandingSymbols);
            case StateReferenceExpression reference:
                return PreserveState(Compile(reference.Reference, subjectId, expandingSymbols), reference.Dimensions, reference.UnrandomizedDimensions);
            default:
                diagnostics.Error("EXPRESSION_UNSUPPORTED", $"Unsupported expression type '{expression.GetType().Name}'.", subjectId);
                return LogicExpression.False;
        }
    }

    private static LogicExpression PreserveState(LogicExpression expression, IReadOnlyList<string> dimensions,
        IReadOnlyList<string> unrandomizedDimensions) => expression switch
    {
        ConstantExpression or StateExpression or StateConstraintExpression or LocationItemExpression or CheckedLocationCountExpression or EntranceDestinationExpression or EntranceAreaExpression => expression,
        AllExpression all => new AllExpression(all.Terms.Select(x => PreserveState(x, dimensions, unrandomizedDimensions)).ToArray()),
        AnyExpression any => new AnyExpression(any.Terms.Select(x => PreserveState(x, dimensions, unrandomizedDimensions)).ToArray()),
        NotExpression not => new NotExpression(PreserveState(not.Term, dimensions, unrandomizedDimensions)),
        StateReferenceExpression nested => PreserveState(nested.Reference,
            nested.Dimensions.Concat(dimensions).Distinct(StringComparer.Ordinal).ToArray(),
            nested.UnrandomizedDimensions.Concat(unrandomizedDimensions).Distinct(StringComparer.Ordinal).ToArray()),
        EventExpression => new StateReferenceExpression { Reference = expression,
            Dimensions = dimensions.Concat(unrandomizedDimensions).Distinct(StringComparer.Ordinal).ToArray() },
        _ => new StateReferenceExpression { Reference = expression, Dimensions = dimensions,
            UnrandomizedDimensions = unrandomizedDimensions.Count == 0 ? []
                : dimensions.Concat(unrandomizedDimensions).Distinct(StringComparer.Ordinal).ToArray() },
    };

    private LogicExpression CompileConfiguredGroup(
        ConfiguredItemGroupCountExpression expression,
        string? subjectId)
    {
        var id = subjectId ?? "configured item group";
        var minimum = compileTime.Evaluate(expression.Minimum, id);
        if (!minimum.HasValue)
        {
            return LogicExpression.False;
        }
        if (minimum.Value <= 0)
        {
            return LogicExpression.True;
        }
        if (minimum.Value > int.MaxValue)
        {
            diagnostics.Error("LOGIC_ITEM_COUNT_INVALID", "Configured item requirement exceeds the supported count.", subjectId);
            return LogicExpression.False;
        }

        var groups = expression.Groups
            .Where(x => compileTime.EvaluateRequired(x.EnabledWhen, id, "item group activation"))
            .ToArray();
        return new ItemGroupSumExpression
        {
            Groups = CompileRuntimeGroups(groups),
            Minimum = (int)minimum.Value,
        };
    }

    private LogicExpression CompileConfiguredItem(
        ConfiguredItemCountExpression expression,
        string? subjectId)
    {
        var minimum = compileTime.Evaluate(expression.Minimum, subjectId ?? "configured item requirement");
        if (!minimum.HasValue)
        {
            return LogicExpression.False;
        }
        if (minimum.Value <= 0)
        {
            return LogicExpression.True;
        }
        if (minimum.Value > int.MaxValue)
        {
            diagnostics.Error("LOGIC_ITEM_COUNT_INVALID", "Configured item requirement exceeds the supported count.", subjectId);
            return LogicExpression.False;
        }
        return new ItemCountExpression(ResolveAlias(expression.ItemId), (int)minimum.Value);
    }

    private IReadOnlyList<ItemCountGroupDefinition> CompileRuntimeGroups(
        IEnumerable<ItemCountGroupDefinition> groups) => groups
        .Select(x => x with
        {
            ItemIds = x.ItemIds.Select(ResolveAlias).Distinct(StringComparer.Ordinal).ToArray(),
            EnabledWhen = LogicExpression.True,
        })
        .ToArray();

    private LogicExpression CompileAll(
        IEnumerable<LogicExpression> terms,
        string? subjectId,
        HashSet<string> expandingSymbols)
    {
        var compiled = new List<LogicExpression>();
        foreach (var term in terms)
        {
            var value = Compile(term, subjectId, expandingSymbols);
            if (value is ConstantExpression { Value: false })
            {
                return LogicExpression.False;
            }
            if (value is ConstantExpression { Value: true })
            {
                continue;
            }
            if (value is AllExpression nested)
            {
                compiled.AddRange(nested.Terms);
            }
            else
            {
                compiled.Add(value);
            }
        }

        var distinct = compiled.Distinct().ToArray();
        return distinct.Length switch
        {
            0 => LogicExpression.True,
            1 => distinct[0],
            _ => new AllExpression(distinct),
        };
    }

    private LogicExpression CompileAny(
        IEnumerable<LogicExpression> terms,
        string? subjectId,
        HashSet<string> expandingSymbols)
    {
        var compiled = new List<LogicExpression>();
        foreach (var term in terms)
        {
            var value = Compile(term, subjectId, expandingSymbols);
            if (value is ConstantExpression { Value: true })
            {
                return LogicExpression.True;
            }
            if (value is ConstantExpression { Value: false })
            {
                continue;
            }
            if (value is AnyExpression nested)
            {
                compiled.AddRange(nested.Terms);
            }
            else
            {
                compiled.Add(value);
            }
        }

        var distinct = compiled.Distinct().ToArray();
        return distinct.Length switch
        {
            0 => LogicExpression.False,
            1 => distinct[0],
            _ => new AnyExpression(distinct),
        };
    }

    private LogicExpression CompileNot(
        LogicExpression term,
        string? subjectId,
        HashSet<string> expandingSymbols)
    {
        var compiled = Compile(term, subjectId, expandingSymbols);
        return compiled switch
        {
            ConstantExpression constant => new ConstantExpression(!constant.Value),
            NotExpression nested => nested.Term,
            _ => new NotExpression(compiled),
        };
    }

    private LogicExpression ExpandSymbol(
        SymbolExpression symbol,
        string? subjectId,
        HashSet<string> expandingSymbols)
    {
        if (_compiledSymbols.TryGetValue(symbol.SymbolId, out var cached))
        {
            return cached;
        }
        if (!symbols.TryGetValue(symbol.SymbolId, out var expression))
        {
            diagnostics.Error("SYMBOL_NOT_FOUND", $"Unknown logic symbol '{symbol.SymbolId}'.", subjectId);
            return LogicExpression.False;
        }

        if (!expandingSymbols.Add(symbol.SymbolId))
        {
            diagnostics.Error("SYMBOL_CYCLE", $"Logic symbol cycle includes '{symbol.SymbolId}'.", subjectId);
            return LogicExpression.False;
        }

        var compiled = Compile(expression, subjectId, expandingSymbols);
        expandingSymbols.Remove(symbol.SymbolId);
        _compiledSymbols[symbol.SymbolId] = compiled;
        return compiled;
    }

    private string ResolveAlias(string itemId)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (aliases.TryGetValue(itemId, out var target))
        {
            if (!visited.Add(itemId))
            {
                diagnostics.Error("ITEM_ALIAS_CYCLE", $"Item alias cycle includes '{itemId}'.", itemId);
                break;
            }

            itemId = target;
        }

        return itemId;
    }
}
