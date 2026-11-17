using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

internal sealed class CompileTimeExpressionEvaluator(
    IReadOnlyDictionary<string, OptionValue> options,
    ResolvedSeedFacts facts,
    CompilationDiagnostics diagnostics,
    TrackerDefaultState? defaults = null,
    IReadOnlyDictionary<string, RandomizedState>? locationPoolModes = null,
    IReadOnlyDictionary<string, RandomizedState>? entrancePoolModes = null)
{
    public bool? Evaluate(LogicExpression expression, string? subjectId = null) => expression switch
    {
        ConstantExpression constant => constant.Value,
        AllExpression all => EvaluateAll(all.Terms, subjectId),
        AnyExpression any => EvaluateAny(any.Terms, subjectId),
        NotExpression not => Negate(Evaluate(not.Term, subjectId)),
        OptionExpression option => EvaluateOption(option, subjectId),
        FactExpression fact => EvaluateFact(fact, subjectId),
        PoolStateExpression pool => EvaluatePoolState(pool, subjectId),
        _ => null,
    };

    public bool EvaluateRequired(LogicExpression expression, string subjectId, string purpose)
    {
        var value = Evaluate(expression, subjectId);
        if (value is null)
        {
            diagnostics.Error(
                "COMPILE_CONDITION_UNRESOLVED",
                $"The {purpose} condition for '{subjectId}' did not reduce to true or false.",
                subjectId);
        }
        return value == true;
    }

    private bool? EvaluateAll(IEnumerable<LogicExpression> terms, string? subjectId)
    {
        var unknown = false;
        foreach (var term in terms)
        {
            var value = Evaluate(term, subjectId);
            if (value == false)
            {
                return false;
            }

            unknown |= value is null;
        }

        return unknown ? null : true;
    }

    private bool? EvaluateAny(IEnumerable<LogicExpression> terms, string? subjectId)
    {
        var unknown = false;
        foreach (var term in terms)
        {
            var value = Evaluate(term, subjectId);
            if (value == true)
            {
                return true;
            }

            unknown |= value is null;
        }

        return unknown ? null : false;
    }

    private bool? EvaluateOption(OptionExpression expression, string? subjectId)
    {
        if (!options.TryGetValue(expression.OptionId, out var actual))
        {
            diagnostics.Error(
                "OPTION_NOT_FOUND",
                $"Expression references unknown option '{expression.OptionId}'.",
                subjectId);
            return null;
        }

        try
        {
            return OptionValueOperations.Compare(actual, expression.Comparison, expression.Value);
        }
        catch (InvalidOperationException exception)
        {
            diagnostics.Error("OPTION_COMPARISON_INVALID", exception.Message, subjectId);
            return null;
        }
    }

    private bool? EvaluateFact(FactExpression expression, string? subjectId)
    {
        try
        {
            return OptionValueOperations.Compare(facts.GetValue(expression.FactId, expression.Value.EmptyValue),
                expression.Comparison, expression.Value);
        }
        catch (InvalidOperationException exception)
        {
            diagnostics.Error("FACT_COMPARISON_INVALID", exception.Message, subjectId);
            return null;
        }
    }

    private bool? EvaluatePoolState(PoolStateExpression expression, string? subjectId)
    {
        if (expression.EntityIds.Count == 0)
        {
            diagnostics.Error(
                "POOL_ENTITY_REQUIRED",
                "A pool-state expression must reference at least one location or entrance.",
                subjectId);
            return null;
        }

        var values = expression.EntityIds.Select(id => expression.EntityKind switch
        {
            PoolEntityKind.Location => IsLocationRandomized(id),
            PoolEntityKind.Entrance => IsEntranceRandomized(id),
            _ => false,
        });
        return expression.Match == PoolMatchMode.All ? values.All(x => x) : values.Any(x => x);
    }

    private bool IsLocationRandomized(string id)
    {
        if (locationPoolModes?.TryGetValue(id, out var configured) == true)
        {
            return configured == RandomizedState.Randomized;
        }

        var mode = defaults?.LocationPoolModes.GetValueOrDefault(
            id,
            defaults.DefaultLocationPoolMode) ?? RandomizedState.Randomized;
        return mode == RandomizedState.Randomized;
    }

    private bool IsEntranceRandomized(string id)
    {
        var defaultMode = defaults?.EntrancePoolModes.GetValueOrDefault(id, defaults.DefaultEntrancePoolMode)
            ?? RandomizedState.Unrandomized;
        var mode = entrancePoolModes?.GetValueOrDefault(id, defaultMode) ?? defaultMode;
        return mode == RandomizedState.Randomized;
    }

    private static bool? Negate(bool? value) => value.HasValue ? !value.Value : null;

    public long? Evaluate(IntegerExpression expression, string subjectId) => expression switch
    {
        ConstantIntegerExpression constant => constant.Value,
        OptionIntegerExpression option => Option(option, subjectId),
        FactIntegerExpression fact => Fact(fact, subjectId),
        AddIntegerExpression add => Aggregate(add.Terms, subjectId, values => checked(values.Sum())),
        MinIntegerExpression min => Aggregate(min.Terms, subjectId, values => values.Min()),
        MaxIntegerExpression max => Aggregate(max.Terms, subjectId, values => values.Max()),
        ConditionalIntegerExpression conditional => Conditional(conditional, subjectId),
        _ => null,
    };

    private long? Option(OptionIntegerExpression expression, string subjectId)
    {
        if (options.GetValueOrDefault(expression.OptionId) is NumberOptionValue number)
        {
            return number.Value;
        }
        diagnostics.Error(
            "INTEGER_OPTION_INVALID",
            $"Integer expression references missing or non-numeric option '{expression.OptionId}'.",
            subjectId);
        return null;
    }

    private long? Fact(FactIntegerExpression expression, string subjectId)
    {
        if (facts.GetValue(expression.FactId, new NumberOptionValue(0)) is NumberOptionValue number)
        {
            return number.Value;
        }
        diagnostics.Error("INTEGER_FACT_INVALID", $"Fact '{expression.FactId}' must be numeric.", subjectId);
        return null;
    }

    private long? Aggregate(
        IEnumerable<IntegerExpression> terms,
        string subjectId,
        Func<IReadOnlyList<long>, long> operation)
    {
        var values = new List<long>();
        foreach (var term in terms)
        {
            var value = Evaluate(term, subjectId);
            if (!value.HasValue)
            {
                return null;
            }
            values.Add(value.Value);
        }
        if (values.Count == 0)
        {
            diagnostics.Error("INTEGER_EXPRESSION_EMPTY", "Integer aggregate expressions require at least one term.", subjectId);
            return null;
        }
        return operation(values);
    }

    private long? Conditional(ConditionalIntegerExpression expression, string subjectId)
    {
        var condition = Evaluate(expression.When, subjectId);
        if (!condition.HasValue)
        {
            diagnostics.Error(
                "INTEGER_CONDITION_UNRESOLVED",
                "An integer conditional did not reduce to true or false.",
                subjectId);
            return null;
        }
        return Evaluate(condition.Value ? expression.Then : expression.Otherwise, subjectId);
    }
}
