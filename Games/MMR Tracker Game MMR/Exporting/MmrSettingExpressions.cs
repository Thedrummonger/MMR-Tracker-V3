using System.Text.RegularExpressions;
using MMR_Tracker_Core.Building;
using MMR_Tracker_Core.TrackerObjects;
using static MMR_Tracker_Core.Building.LogicBuilder;

namespace MMR_Tracker_Game_MMR.Exporting;

// MMR stores these conditions as C# expressions. Translate the supported setting
// operations to pack data; do not compile or run code from a custom logic file.
public sealed class MmrSettingExpressions(MmrSource source)
{
    private readonly Dictionary<string, OptionDefinition> _options = new(StringComparer.Ordinal);
    public IEnumerable<OptionDefinition> Options => _options.Values;

    public LogicExpression Boolean(string id) { Register(id); return Option(id); }
    public IntegerExpression Number(string id) { Register(id); return OptionNumber(id); }

    public LogicExpression Flag(string id, string flag)
    {
        var definition = source.Settings.Single(x => x.Id == id);
        var mask = definition.Values.Single(x => x.Id == flag).Value;
        if (mask == 0) return True;
        if (id == "EntranceMode")
        {
            var type = flag switch
            {
                "DungeonEntrances" => "Dungeon", "BossRooms" => "Boss", "Grottos" => "Grotto",
                "SimpleInteriors" => "Interior", _ => throw new FormatException($"Unknown entrance flag '{flag}'."),
            };
            return Pool(source.Items.Where(x => x.EntranceType == type).Select(x => x.Id), PoolEntityKind.Entrance);
        }
        var members = definition.Values.Where(x => IsBit(x.Value) && (mask & x.Value) != 0).ToArray();
        var choices = (_options.GetValueOrDefault(id) as SetOptionDefinition)?.Choices ?? [];
        choices = choices.Concat(members.Where(x => !choices.Any(c => c.Value == x.Id))
            .Select(x => OptionBuilder.Value(x.Id, MmrSource.Words(x.Id)))).ToArray();
        var defaults = ToFlags(definition, definition.Default.ToString());
        _options[id] = OptionBuilder.Set(id, MmrSource.Words(id), choices)
            .Default(defaults with { Values = defaults.Values.Where(x => choices.Any(c => c.Value == x)).ToArray() })
            .Category("Logic").Description(definition.Description);
        return All(members.Select(x => SetContains(id, x.Id)));
    }

    public OptionDefinition Register(string id)
    {
        if (_options.TryGetValue(id, out var existing) && existing is not SetOptionDefinition) return existing;
        var setting = source.Settings.FirstOrDefault(x => x.Id == id)
            ?? throw new FormatException($"Unknown MMR setting '{id}'.");
        var name = MmrSource.Words(id);
        OptionDefinition option = setting.Type switch
        {
            "boolean" => OptionBuilder.Boolean(id, name).Default(setting.Default.GetBoolean()),
            "number" => OptionBuilder.Number(id, name).Default(setting.Default.GetInt64())
                .Minimum(0).Maximum(id == "RequiredZoraEggs" ? 7 : id == "RequiredBossRemains" ? 4 : int.MaxValue),
            _ when setting.Flags => OptionBuilder.Set(id, name, setting.Values.Where(x => IsBit(x.Value))
                    .Select(x => OptionBuilder.Value(x.Id, MmrSource.Words(x.Id))).ToArray())
                .Default(ToFlags(setting, setting.Default.ToString())),
            _ => OptionBuilder.Choice(id, name, setting.Default.ToString(), setting.Values
                .Select(x => OptionBuilder.Value(x.Id, MmrSource.Words(x.Id))).ToArray()),
        };
        option = option.Category("Logic").Description(setting.Description);
        _options[id] = option;
        return option;
    }

    public static SetOptionValue ToFlags(MmrSetting setting, string text)
    {
        var mask = long.TryParse(text, out var numeric) ? numeric : text.Split(',', StringSplitOptions.TrimEntries)
            .Aggregate(0L, (value, name) => value | setting.Values.Single(x => x.Id == name).Value);
        return new() { Mode = SetSelectionMode.Specific,
            Values = setting.Values.Where(x => IsBit(x.Value) && (mask & x.Value) != 0).Select(x => x.Id).ToArray() };
    }

    public static LogicExpression Pool(IEnumerable<string> ids, PoolEntityKind kind = PoolEntityKind.Location) =>
        new PoolStateExpression { EntityIds = ids.ToArray(), EntityKind = kind };
    public static bool IsBit(long value) => value > 0 && (value & (value - 1)) == 0;

    public LogicExpression Parse(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return True;
        var reader = new Reader(this, expression);
        var result = reader.Or();
        if (!reader.AtEnd) throw new FormatException($"Unsupported MMR setting expression: {expression}");
        return result;
    }

    private sealed class Reader(MmrSettingExpressions owner, string expression)
    {
        private readonly string[] _tokens = Regex.Matches(expression,
            @"&&|\|\||==|!=|>=|<=|[!><(),|&]|-?\d+|[A-Za-z_][A-Za-z_0-9.]*|\S").Select(x => x.Value).ToArray();
        private int _position;
        public bool AtEnd => _position == _tokens.Length;
        private string Take() => !AtEnd ? _tokens[_position++] : throw Error();
        private bool Eat(string value)
        {
            if (AtEnd || _tokens[_position] != value) return false;
            _position++;
            return true;
        }
        private void Expect(string value) { if (!Eat(value)) throw Error(); }
        private FormatException Error() => new($"Unsupported MMR setting expression '{expression}' near token {_position + 1}.");

        public LogicExpression Or()
        {
            var result = And();
            while (Eat("||")) result = Any(result, And());
            return result;
        }

        private LogicExpression And()
        {
            var result = Term();
            while (Eat("&&")) result = All(result, Term());
            return result;
        }

        private LogicExpression Term()
        {
            if (Eat("!")) return Not(Term());
            if (Eat("(")) { var result = Or(); Expect(")"); return result; }
            var token = Take();
            if (token == "true") return True;
            if (token == "false") return False;
            if (!token.StartsWith("settings.", StringComparison.Ordinal)) throw Error();
            var parts = token.Split('.');
            var id = parts[1];
            if (parts.Length == 3 && parts[2] == "Contains" && id == "CustomItemList")
            {
                Expect("(");
                var item = Take();
                if (!item.StartsWith("Item.", StringComparison.Ordinal)) throw Error();
                Expect(")");
                return Pool([item[5..]]);
            }
            if (parts.Length == 3 && parts[2] == "HasFlag")
            {
                Expect("(");
                var flags = new List<LogicExpression>();
                do
                {
                    var flag = Take().Split('.');
                    if (flag.Length != 2) throw Error();
                    flags.Add(owner.Flag(id, flag[1]));
                } while (Eat("|"));
                Expect(")");
                return All(flags);
            }
            if (parts.Length != 2) throw Error();
            if (id == "EntranceMode")
            {
                var operation = Take();
                if (operation is not ("==" or "!=")) throw Error();
                var setting = owner.GetSetting(id);
                var selected = ToFlags(setting, Take().Split('.').Last()).Values.ToHashSet();
                var equal = All(setting.Values.Where(x => IsBit(x.Value)).Select(x =>
                    selected.Contains(x.Id) ? owner.Flag(id, x.Id) : Not(owner.Flag(id, x.Id))));
                return operation == "==" ? equal : Not(equal);
            }
            var option = owner.Register(id);
            if (AtEnd || _tokens[_position] is "&&" or "||" or ")")
                return option is BooleanOptionDefinition ? Option(id) : throw Error();
            var comparison = Take() switch
            {
                "==" => ValueComparison.Equals, "!=" => ValueComparison.NotEquals,
                ">" => ValueComparison.GreaterThan, ">=" => ValueComparison.GreaterThanOrEqual,
                "<" => ValueComparison.LessThan, "<=" => ValueComparison.LessThanOrEqual,
                _ => throw Error(),
            };
            var value = Take();
            if (option is SetOptionDefinition)
            {
                if (comparison is not (ValueComparison.Equals or ValueComparison.NotEquals)) throw Error();
                var definition = owner.GetSetting(id);
                var selected = ToFlags(definition, value.Split('.').Last()).Values.ToHashSet();
                var equal = All(definition.Values.Where(x => IsBit(x.Value)).Select(x => selected.Contains(x.Id)
                    ? (LogicExpression)SetContains(id, x.Id) : Not(SetContains(id, x.Id))));
                return comparison == ValueComparison.Equals ? equal : Not(equal);
            }
            OptionValue optionValue = option switch
            {
                BooleanOptionDefinition => new BooleanOptionValue(bool.Parse(value)),
                NumberOptionDefinition => new NumberOptionValue(long.Parse(value)),
                _ => new ChoiceOptionValue(value.Split('.').Last()),
            };
            return Option(id, optionValue, comparison);
        }
    }

    private MmrSetting GetSetting(string id) => source.Settings.Single(x => x.Id == id);
}
