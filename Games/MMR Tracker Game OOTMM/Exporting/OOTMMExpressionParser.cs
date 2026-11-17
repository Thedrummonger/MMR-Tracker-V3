using MMR_Tracker_Core.TrackerObjects;
using static MMR_Tracker_Core.Building.LogicBuilder;
using YamlDotNet.Serialization;

namespace MMR_Tracker_Game_OOTMM.Exporting;

internal sealed class OOTMMExpressionParser
{
    public static readonly string[] MmTimeSlices =
    [
        "DAY1_AM_06_00", "DAY1_AM_07_00", "DAY1_AM_08_00", "DAY1_AM_10_00",
        "DAY1_PM_01_45", "DAY1_PM_03_00", "DAY1_PM_04_00", "NIGHT1_PM_06_00",
        "NIGHT1_PM_08_00", "NIGHT1_PM_09_00", "NIGHT1_PM_10_00", "NIGHT1_PM_11_00",
        "NIGHT1_AM_12_00", "NIGHT1_AM_02_30", "NIGHT1_AM_04_00", "NIGHT1_AM_05_00",
        "DAY2_AM_06_00", "DAY2_AM_07_00", "DAY2_AM_08_00", "DAY2_AM_10_00",
        "DAY2_AM_11_30", "DAY2_PM_02_00", "DAY2_PM_04_00", "NIGHT2_PM_06_00",
        "NIGHT2_PM_08_00", "NIGHT2_PM_09_00", "NIGHT2_PM_10_00", "NIGHT2_PM_11_00",
        "NIGHT2_AM_12_00", "NIGHT2_AM_04_00", "NIGHT2_AM_05_00", "NIGHT2_AM_05_30",
        "DAY3_AM_06_00", "DAY3_AM_07_00", "DAY3_AM_08_00", "DAY3_AM_10_00",
        "DAY3_AM_11_30", "DAY3_PM_01_00", "NIGHT3_PM_06_00", "NIGHT3_PM_08_00",
        "NIGHT3_PM_09_00", "NIGHT3_PM_10_00", "NIGHT3_PM_11_00", "NIGHT3_AM_12_00",
        "NIGHT3_AM_04_00", "NIGHT3_AM_05_00",
    ];

    public static readonly string[] ConstraintFlags =
    [
        "MM_REGION_SWAMP_CURSED", "MM_REGION_SWAMP_CLEARED",
        "MM_REGION_NORTH_CURSED", "MM_REGION_NORTH_CLEARED",
        "MM_REGION_OCEAN_CURSED", "MM_REGION_OCEAN_CLEARED",
        "MM_REGION_VALLEY_CURSED", "MM_REGION_VALLEY_CLEARED",
    ];

    private static readonly int[] DefaultSongEventsOot =
    [
        5, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    ];

    private static readonly int[] DefaultSongEventsMm =
    [
        14, 15, 17, 12, 12, 12, 12, 12, 14, 14, 16, 3, 19,
    ];

    private readonly string game;
    private readonly OOTMMOptionCatalog options;
    private readonly OOTMMPriceCatalog prices;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> itemGroups;
    private readonly Dictionary<string, Macro> macros = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LogicExpression> symbols = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, LogicExpression> Symbols => symbols;

    public OOTMMExpressionParser(
        string sourceRoot,
        string game,
        OOTMMOptionCatalog options,
        OOTMMPriceCatalog prices,
        IReadOnlyDictionary<string, IReadOnlyList<string>> itemGroups)
    {
        this.game = game;
        this.options = options;
        this.prices = prices;
        this.itemGroups = itemGroups;
        LoadMacros(Path.Combine(sourceRoot, "data", "macros", "macros_common.yml"));
        LoadMacros(Path.Combine(sourceRoot, "data", "macros", $"macros_{game}.yml"));
    }

    public LogicExpression Parse(string input, string subject)
    {
        try
        {
            return new Parser(this, input, subject, 0).Parse();
        }
        catch (Exception exception) when (exception is not OOTMMExpressionException)
        {
            throw new OOTMMExpressionException(subject, input, exception.Message, exception);
        }
    }

    private void LoadMacros(string path)
    {
        var data = new DeserializerBuilder().Build().Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
        foreach (var pair in data)
        {
            var open = pair.Key.IndexOf('(');
            if (open < 0)
            {
                macros[pair.Key] = new Macro([], pair.Value);
                continue;
            }
            var parameters = pair.Key[(open + 1)..^1]
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            macros[pair.Key[..open]] = new Macro(parameters, pair.Value);
        }
    }

    private sealed record Macro(IReadOnlyList<string> Parameters, string Body);

    private sealed class Parser
    {
        private readonly OOTMMExpressionParser owner;
        private readonly string input;
        private readonly string subject;
        private readonly int macroDepth;
        private int cursor;
        private Token? lookahead;

        public Parser(OOTMMExpressionParser owner, string input, string subject, int macroDepth)
        {
            this.owner = owner;
            this.input = input;
            this.subject = subject;
            this.macroDepth = macroDepth;
        }

        public LogicExpression Parse()
        {
            var result = ParseOr();
            Expect(TokenType.End);
            return result;
        }

        private LogicExpression ParseOr()
        {
            var terms = new List<LogicExpression> { ParseAnd() };
            while (Accept("||")) terms.Add(ParseAnd());
            return Any(terms);
        }

        private LogicExpression ParseAnd()
        {
            var terms = new List<LogicExpression> { ParseSingle() };
            while (Accept("&&")) terms.Add(ParseSingle());
            return All(terms);
        }

        private LogicExpression ParseSingle()
        {
            if (Accept("!")) return new NotExpression(ParseSingle());
            if (Accept("("))
            {
                var value = ParseOr();
                Expect(")");
                return value;
            }
            if (Peek().Type == TokenType.True)
            {
                Take();
                return LogicExpression.True;
            }
            if (Peek().Type == TokenType.False)
            {
                Take();
                return LogicExpression.False;
            }

            var name = Expect(TokenType.Identifier).Text;
            if (owner.macros.TryGetValue(name, out var macro))
            {
                return ExpandMacro(name, macro);
            }
            if (!Accept("("))
            {
                throw Error($"Unknown expression identifier '{name}'");
            }
            return ParseFunction(name);
        }

        private LogicExpression ExpandMacro(string name, Macro macro)
        {
            if (macroDepth > 256) throw Error($"Macro expansion is too deep at '{name}'");
            var arguments = new List<string>();
            if (Accept("("))
            {
                if (!Accept(")"))
                {
                    do
                    {
                        var token = Take();
                        if (token.Type is not (TokenType.Identifier or TokenType.Number))
                            throw Error($"Macro '{name}' expects identifier or number arguments");
                        arguments.Add(token.Text);
                    } while (Accept(","));
                    Expect(")");
                }
            }
            if (arguments.Count != macro.Parameters.Count)
                throw Error($"Macro '{name}' expects {macro.Parameters.Count} arguments, got {arguments.Count}");

            var body = macro.Body;
            for (var i = 0; i < arguments.Count; i++)
            {
                body = System.Text.RegularExpressions.Regex.Replace(
                    body,
                    $@"\b{System.Text.RegularExpressions.Regex.Escape(macro.Parameters[i])}\b",
                    arguments[i]);
            }

            // A source macro can be referenced thousands of times. Preserve each
            // game/argument specialization once as a pack symbol instead of writing
            // its fully expanded tree into every location and exit.
            var symbolId = $"ootmm:{owner.game}:macro:{name}";
            if (arguments.Count != 0)
            {
                symbolId += $"({string.Join(',', arguments)})";
            }
            if (!owner.symbols.ContainsKey(symbolId))
            {
                // Register a placeholder first so a source-level macro cycle becomes
                // a symbol cycle reported by the generic compiler.
                owner.symbols[symbolId] = LogicExpression.False;
                try
                {
                    owner.symbols[symbolId] = new Parser(owner, body, symbolId, macroDepth + 1).Parse();
                }
                catch
                {
                    owner.symbols.Remove(symbolId);
                    throw;
                }
            }
            return new SymbolExpression(symbolId);
        }

        private LogicExpression ParseFunction(string name) => name switch
        {
            "cond" => ParseConditional(),
            "age" => ParseAge(),
            "has" => ParseHas(),
            // Tracker policy: both predicates are intentionally approximated as
            // possession. Upstream uses renewable for repeatable supply safety and
            // license to distinguish qualifying first-acquisition sources; those
            // source-history details are not required for initial manual tracking.
            "renewable" or "license" => ParseOwnedItem(),
            "event" => ParseEvent(),
            "masks" => ParseMasks(),
            "setting" => ParseSetting(),
            "trick" => ParseTrick(),
            "special" => ParseSpecial(),
            "oot_time" => ParseOotTime(),
            "mm_time" => ParseMmTime(),
            "price" => ParsePrice(),
            "_song_event_oot" => ParseSongEvent("oot"),
            "_song_event_mm" => ParseSongEvent("mm"),
            "has_pond_fish" => ParsePondFish(),
            "flag_on" => ParseFlag("on"),
            "flag_off" => ParseFlag("off"),
            _ => throw Error($"Unknown logic function '{name}'"),
        };

        private LogicExpression ParseConditional()
        {
            var condition = ParseOr();
            Expect(",");
            var whenTrue = ParseOr();
            Expect(",");
            var whenFalse = ParseOr();
            Expect(")");
            return If(condition, whenTrue, whenFalse);
        }

        private LogicExpression ParseAge()
        {
            var age = Identifier();
            Expect(")");
            if (age is not ("child" or "adult")) throw Error($"Invalid age '{age}'");
            return State("age", age);
        }

        private LogicExpression ParseHas()
        {
            var item = GameId(owner.game, Identifier(), '_');
            var count = 1;
            if (Accept(",")) count = Numeric();
            Expect(")");
            return count <= 0 ? LogicExpression.True : Item(item, count);
        }

        private LogicExpression ParseOwnedItem()
        {
            var item = GameId(owner.game, Identifier(), '_');
            Expect(")");
            return Item(item);
        }

        private LogicExpression ParseEvent()
        {
            var id = GameId(owner.game, Identifier(), '_');
            Expect(")");
            // OOTMM deliberately keeps impossible cross-game and generated-event
            // alternatives in its macro expansion. An event with no logic entry is unavailable.
            return Event(id, required: false);
        }

        private LogicExpression ParseMasks()
        {
            var count = Numeric();
            Expect(")");
            return new ItemGroupCountExpression
            {
                ItemIds = owner.itemGroups.GetValueOrDefault("MASKS_REGULAR_VANILLA_MM") ?? [],
                Minimum = count,
                Mode = ItemGroupCountMode.DistinctItems,
            };
        }

        private LogicExpression ParseSetting()
        {
            var key = Identifier();
            string? value = null;
            if (Accept(",")) value = Identifier();
            Expect(")");
            return owner.options.Setting(key, value);
        }

        private LogicExpression ParseTrick()
        {
            var id = Identifier();
            Expect(")");
            return owner.options.Trick(id);
        }

        private LogicExpression ParseSpecial()
        {
            var id = Identifier();
            Expect(")");
            return owner.options.Special(id, owner.itemGroups);
        }

        private LogicExpression ParseOotTime()
        {
            var value = Identifier();
            Expect(")");
            if (value is not ("day" or "night" or "dusk")) throw Error($"Invalid OoT time '{value}'");
            return State("ootTime", value);
        }

        private LogicExpression ParseMmTime()
        {
            var operation = Identifier();
            Expect(",");
            var first = Identifier();
            string? second = null;
            if (Accept(",")) second = Identifier();
            Expect(")");
            var start = Array.IndexOf(MmTimeSlices, first);
            if (start < 0) throw Error($"Unknown MM time slice '{first}'");
            IEnumerable<string> values = operation switch
            {
                "at" => [MmTimeSlices[start]],
                "before" => MmTimeSlices.Take(start),
                "after" => MmTimeSlices.Skip(start),
                "between" when second is not null && Array.IndexOf(MmTimeSlices, second) >= start =>
                    MmTimeSlices.Skip(start).Take(Array.IndexOf(MmTimeSlices, second) - start),
                _ => throw Error($"Invalid MM time expression '{operation}'"),
            };
            return StateIn("mmTime", values);
        }

        private LogicExpression ParsePrice()
        {
            var range = Identifier();
            Expect(",");
            var id = Number();
            Expect(",");
            var maximum = Number();
            Expect(")");
            return owner.prices.Requirement(range, id, maximum);
        }

        private LogicExpression ParseSongEvent(string songGame)
        {
            var id = Number();
            Expect(",");
            var song = Number();
            Expect(")");
            var defaults = songGame == "oot" ? DefaultSongEventsOot : DefaultSongEventsMm;
            if (id < 0 || id >= defaults.Length)
            {
                throw Error($"Unknown {songGame} song-event index '{id}'");
            }
            var shuffleOption = owner.options.Setting(
                songGame == "oot" ? "songEventsShuffleOot" : "songEventsShuffleMm",
                null);
            var resolvedMapping = new FactExpression
            {
                FactId = $"songEvent:{songGame}:{id}",
                Value = new NumberOptionValue(song),
            };
            return new AnyExpression(
                new AllExpression(
                    new NotExpression(shuffleOption),
                    new ConstantExpression(defaults[id] == song)),
                new AllExpression(shuffleOption, resolvedMapping));
        }

        private LogicExpression ParsePondFish()
        {
            var ageAndType = Identifier();
            Expect(",");
            var minimum = Number();
            Expect(",");
            var maximum = Number();
            Expect(")");
            return Any(Enumerable.Range(minimum, maximum - minimum + 1)
                .Select(x => (LogicExpression)new ItemCountExpression($"OOT_FISHING_POND_{ageAndType}_{x}LBS"))
                .ToArray());
        }

        private LogicExpression ParseFlag(string requiredValue)
        {
            var flag = Identifier();
            Expect(")");
            if (!ConstraintFlags.Contains(flag, StringComparer.Ordinal)) throw Error($"Unknown constraint flag '{flag}'");
            return new StateConstraintExpression
            {
                DimensionId = $"constraint.{flag}",
                UnknownValue = "unknown",
                RequiredValue = requiredValue,
            };
        }

        private int Numeric()
        {
            var value = NumericSingle();
            while (Peek().Text is "+" or "-")
            {
                var operation = Take().Text;
                var operand = NumericSingle();
                value = operation == "+" ? checked(value + operand) : checked(value - operand);
            }
            return value;
        }

        private int NumericSingle()
        {
            if (Accept("("))
            {
                var nested = Numeric();
                Expect(")");
                return nested;
            }
            if (Peek().Type == TokenType.Number) return Number();
            if (Peek().Type == TokenType.Identifier && Peek().Text == "var")
            {
                Take();
                Expect("(");
                var variable = Identifier();
                Expect(")");
                return variable == "STRAY_FAIRY_COUNT" ? 15 : throw Error($"Unknown numeric variable '{variable}'");
            }
            throw Error("Expected a numeric expression");
        }

        private string Identifier() => Expect(TokenType.Identifier).Text;
        private int Number() => int.Parse(Expect(TokenType.Number).Text, System.Globalization.CultureInfo.InvariantCulture);

        private Token Peek() => lookahead ??= NextToken();
        private Token Take()
        {
            var value = Peek();
            lookahead = null;
            return value;
        }
        private bool Accept(string text)
        {
            if (Peek().Text != text) return false;
            Take();
            return true;
        }
        private Token Expect(string text)
        {
            var value = Take();
            if (value.Text != text) throw Error($"Expected '{text}', got '{value.Text}'");
            return value;
        }
        private Token Expect(TokenType type)
        {
            var value = Take();
            if (value.Type != type) throw Error($"Expected {type}, got '{value.Text}'");
            return value;
        }

        private Token NextToken()
        {
            while (cursor < input.Length && char.IsWhiteSpace(input[cursor])) cursor++;
            if (cursor >= input.Length) return new Token(TokenType.End, string.Empty);
            foreach (var symbol in new[] { "||", "&&", "(", ")", ",", "!", "+", "-" })
            {
                if (input.AsSpan(cursor).StartsWith(symbol, StringComparison.Ordinal))
                {
                    cursor += symbol.Length;
                    return new Token(TokenType.Symbol, symbol);
                }
            }
            if (char.IsLetter(input[cursor]) || input[cursor] == '_')
            {
                var start = cursor++;
                while (cursor < input.Length && (char.IsLetterOrDigit(input[cursor]) || input[cursor] == '_')) cursor++;
                var value = input[start..cursor];
                return new Token(value switch
                {
                    "true" => TokenType.True,
                    "false" => TokenType.False,
                    _ => TokenType.Identifier,
                }, value);
            }
            if (char.IsDigit(input[cursor]))
            {
                var start = cursor;
                if (cursor + 2 <= input.Length && input.AsSpan(cursor).StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    cursor += 2;
                    var hexStart = cursor;
                    while (cursor < input.Length && Uri.IsHexDigit(input[cursor])) cursor++;
                    var number = Convert.ToInt32(input[hexStart..cursor], 16);
                    return new Token(TokenType.Number, number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                while (cursor < input.Length && char.IsDigit(input[cursor])) cursor++;
                return new Token(TokenType.Number, input[start..cursor]);
            }
            throw Error($"Unknown token '{input[cursor]}' at offset {cursor}");
        }

        private OOTMMExpressionException Error(string message) => new(subject, input, message);
    }

    private enum TokenType { Identifier, Number, Symbol, True, False, End }
    private sealed record Token(TokenType Type, string Text);

    public static string GameId(string game, string id, char separator)
    {
        foreach (var prefix in new[] { "OOT", "MM", "SHARED" })
        {
            if (id.StartsWith($"{prefix}{separator}", StringComparison.Ordinal)) return id;
        }
        return $"{game.ToUpperInvariant()}{separator}{id}";
    }
}

internal sealed class OOTMMExpressionException : Exception
{
    public OOTMMExpressionException(string subject, string expression, string message, Exception? inner = null)
        : base($"{message}{Environment.NewLine}Subject: {subject}{Environment.NewLine}Expression: {expression}", inner)
    {
    }
}
