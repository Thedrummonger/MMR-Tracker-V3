using MMR_Tracker_Core.TrackerObjects;

namespace MMR_Tracker_Core.Logic;

internal static class OptionNormalizer
{
    private const int MaximumPasses = 128;

    public static LogicConfiguration Normalize(
        LogicPackDefinition pack,
        LogicConfiguration requested,
        ResolvedSeedFacts facts,
        CompilationDiagnostics diagnostics)
    {
        var definitions = new Dictionary<string, OptionDefinition>(StringComparer.Ordinal);

        foreach (var definition in pack.Options.Concat(pack.Tricks))
        {
            if (!definitions.TryAdd(definition.Id, definition))
            {
                diagnostics.Error("OPTION_DUPLICATE", $"Option '{definition.Id}' is defined more than once.", definition.Id);
            }
        }

        var values = definitions.ToDictionary(
            x => x.Key,
            x => OptionValueOperations.Canonicalize(x.Value.DefaultValue),
            StringComparer.Ordinal);

        foreach (var pair in requested.Values)
        {
            if (!definitions.TryGetValue(pair.Key, out var definition))
            {
                diagnostics.Warning("OPTION_IGNORED", $"Unknown requested option '{pair.Key}' was ignored.", pair.Key);
                continue;
            }

            values[pair.Key] = ValidateValue(definition, pair.Value, diagnostics);
        }

        var stable = false;
        for (var pass = 0; pass < MaximumPasses; pass++)
        {
            var changed = false;
            var evaluator = new CompileTimeExpressionEvaluator(values, facts, diagnostics);

            foreach (var definition in definitions.Values)
            {
                var active = evaluator.EvaluateRequired(definition.ActiveWhen, definition.Id, "option activation");
                if (!active)
                {
                    changed |= Assign(values, definition.Id, definition.DefaultValue);
                    continue;
                }

                if (definition is ChoiceOptionDefinition choice &&
                    values[definition.Id] is ChoiceOptionValue selected)
                {
                    var selectedDefinition = choice.Choices.FirstOrDefault(
                        x => StringComparer.Ordinal.Equals(x.Value, selected.Value));
                    if (selectedDefinition is not null &&
                        !evaluator.EvaluateRequired(selectedDefinition.ActiveWhen, definition.Id, "option value activation"))
                    {
                        changed |= Assign(values, definition.Id, definition.DefaultValue);
                    }
                }

                if (definition is NumberOptionDefinition number &&
                    values[definition.Id] is NumberOptionValue numberValue)
                {
                    var minimum = number.MinimumExpression is null
                        ? number.Minimum
                        : evaluator.Evaluate(number.MinimumExpression, definition.Id);
                    var maximum = number.MaximumExpression is null
                        ? number.Maximum
                        : evaluator.Evaluate(number.MaximumExpression, definition.Id);
                    if (minimum.HasValue && maximum.HasValue)
                    {
                        if (minimum.Value > maximum.Value)
                        {
                            diagnostics.Error(
                                "OPTION_BOUNDS_INVALID",
                                $"Option '{definition.Id}' has minimum {minimum.Value} above maximum {maximum.Value}.",
                                definition.Id);
                        }
                        else
                        {
                            changed |= Assign(
                                values,
                                definition.Id,
                                new NumberOptionValue(Math.Clamp(numberValue.Value, minimum.Value, maximum.Value)));
                        }
                    }
                }
            }

            foreach (var rule in pack.OptionNormalizationRules)
            {
                if (!evaluator.EvaluateRequired(rule.When, rule.Id, "normalization rule"))
                {
                    continue;
                }

                foreach (var assignment in rule.Assign)
                {
                    if (!definitions.TryGetValue(assignment.Key, out var definition))
                    {
                        diagnostics.Error(
                            "OPTION_RULE_TARGET_NOT_FOUND",
                            $"Normalization rule '{rule.Id}' assigns unknown option '{assignment.Key}'.",
                            rule.Id);
                        continue;
                    }

                    var valid = ValidateValue(definition, assignment.Value, diagnostics);
                    changed |= Assign(values, assignment.Key, valid);
                }
            }

            if (!changed)
            {
                stable = true;
                break;
            }
        }

        if (!stable)
        {
            diagnostics.Error(
                "OPTION_NORMALIZATION_CYCLE",
                $"Options did not reach a stable configuration after {MaximumPasses} passes.");
        }

        return new LogicConfiguration { Values = values };
    }

    private static bool Assign(Dictionary<string, OptionValue> values, string id, OptionValue value)
    {
        value = OptionValueOperations.Canonicalize(value);
        if (values.TryGetValue(id, out var current) && OptionValueOperations.Same(current, value))
        {
            return false;
        }

        values[id] = value;
        return true;
    }

    private static OptionValue ValidateValue(
        OptionDefinition definition,
        OptionValue requested,
        CompilationDiagnostics diagnostics)
    {
        OptionValue? value = definition switch
        {
            BooleanOptionDefinition or TrickDefinition when requested is BooleanOptionValue => requested,
            NumberOptionDefinition number when requested is NumberOptionValue requestedNumber =>
                new NumberOptionValue(Math.Clamp(requestedNumber.Value, number.Minimum, number.Maximum)),
            ChoiceOptionDefinition choice when requested is ChoiceOptionValue requestedChoice &&
                choice.Choices.Any(x => StringComparer.Ordinal.Equals(x.Value, requestedChoice.Value)) => requested,
            SetOptionDefinition set when requested is SetOptionValue requestedSet =>
                ValidateSet(set, requestedSet),
            _ => null,
        };

        if (value is not null)
        {
            return OptionValueOperations.Canonicalize(value);
        }

        diagnostics.Warning(
            "OPTION_VALUE_INVALID",
            $"The requested value for option '{definition.Id}' is invalid; its default was used.",
            definition.Id);
        return OptionValueOperations.Canonicalize(definition.DefaultValue);
    }

    private static SetOptionValue ValidateSet(SetOptionDefinition definition, SetOptionValue requested)
    {
        var allowed = definition.Choices.Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
        return requested with
        {
            Values = requested.Values.Where(allowed.Contains).ToArray(),
            Set = requested.Set.Where(allowed.Contains).ToArray(),
            Unset = requested.Unset.Where(allowed.Contains).ToArray(),
        };
    }
}

internal static class OptionValueOperations
{
    public static OptionValue Canonicalize(OptionValue value) => value switch
    {
        SetOptionValue set => set with
        {
            Values = CanonicalStrings(set.Values),
            Set = CanonicalStrings(set.Set),
            Unset = CanonicalStrings(set.Unset),
        },
        _ => value,
    };

    public static bool Compare(OptionValue actual, ValueComparison comparison, OptionValue expected)
    {
        actual = Canonicalize(actual);
        expected = Canonicalize(expected);

        return comparison switch
        {
            ValueComparison.Equals => ValueEquals(actual, expected),
            ValueComparison.NotEquals => !ValueEquals(actual, expected),
            ValueComparison.Contains => Contains(actual, expected),
            ValueComparison.NotContains => !Contains(actual, expected),
            ValueComparison.GreaterThan => Number(actual) > Number(expected),
            ValueComparison.GreaterThanOrEqual => Number(actual) >= Number(expected),
            ValueComparison.LessThan => Number(actual) < Number(expected),
            ValueComparison.LessThanOrEqual => Number(actual) <= Number(expected),
            ValueComparison.DefinitelyExcludes => DefinitelyExcludes(actual, expected),
            _ => false,
        };
    }

    public static bool Same(OptionValue left, OptionValue right) =>
        ValueEquals(Canonicalize(left), Canonicalize(right));

    private static bool ValueEquals(OptionValue left, OptionValue right) => (left, right) switch
    {
        (BooleanOptionValue a, BooleanOptionValue b) => a.Value == b.Value,
        (NumberOptionValue a, NumberOptionValue b) => a.Value == b.Value,
        (ChoiceOptionValue a, ChoiceOptionValue b) => StringComparer.Ordinal.Equals(a.Value, b.Value),
        (SetOptionValue a, SetOptionValue b) =>
            a.Mode == b.Mode &&
            a.Values.SequenceEqual(b.Values, StringComparer.Ordinal) &&
            a.Set.SequenceEqual(b.Set, StringComparer.Ordinal) &&
            a.Unset.SequenceEqual(b.Unset, StringComparer.Ordinal),
        _ => false,
    };

    private static IReadOnlyList<string> CanonicalStrings(IEnumerable<string> values) =>
        values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static bool Contains(OptionValue actual, OptionValue expected)
    {
        if (actual is not SetOptionValue set)
        {
            return false;
        }

        string? expectedValue = expected switch
        {
            ChoiceOptionValue choice => choice.Value,
            _ => null,
        };

        if (expectedValue is null)
        {
            return false;
        }

        return set.Mode switch
        {
            SetSelectionMode.All => true,
            SetSelectionMode.None => false,
            SetSelectionMode.Specific => set.Values.Contains(expectedValue, StringComparer.Ordinal),
            SetSelectionMode.RandomMixed => set.Set.Contains(expectedValue, StringComparer.Ordinal),
            SetSelectionMode.Random => false,
            _ => false,
        };
    }

    private static bool DefinitelyExcludes(OptionValue actual, OptionValue expected)
    {
        if (actual is not SetOptionValue set || expected is not ChoiceOptionValue choice)
        {
            return false;
        }
        return set.Mode switch
        {
            SetSelectionMode.All => false,
            SetSelectionMode.None => true,
            SetSelectionMode.Specific => !set.Values.Contains(choice.Value, StringComparer.Ordinal),
            SetSelectionMode.Random => false,
            SetSelectionMode.RandomMixed => set.Unset.Contains(choice.Value, StringComparer.Ordinal),
            _ => false,
        };
    }

    private static long Number(OptionValue value) => value switch
    {
        NumberOptionValue number => number.Value,
        _ => throw new InvalidOperationException("A numeric comparison requires number option values."),
    };
}
