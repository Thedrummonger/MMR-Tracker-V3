using System.Text;
using System.Text.RegularExpressions;

namespace MMR_Tracker_Game_OOTMM.Exporting;

internal static partial class OOTMMTypeScriptData
{
    public static IReadOnlyList<OOTMMSettingSource> ReadSettings(string sourceRoot)
    {
        var path = Path.Combine(sourceRoot, "packages", "core", "src", "settings", "data.ts");
        var text = File.ReadAllText(path);
        var array = ExtractDelimited(text, text.IndexOf("export const SETTINGS", StringComparison.Ordinal), '[', ']');
        var result = new List<OOTMMSettingSource>();

        foreach (var entry in TopLevelObjects(array))
        {
            var key = StringValue(Property(entry, "key"));
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            var spreadPrice = entry.Contains("...SETTING_PRICE", StringComparison.Ordinal);
            var type = StringValue(Property(entry, "type")) ?? (spreadPrice ? "enum" : null);
            var values = ReadValues(Property(entry, "values"));
            if (spreadPrice && values.Count == 0)
            {
                values =
                [
                    ("affordable", "Affordable", "All prices are set to 10 rupees."),
                    ("vanilla", "Vanilla", "All prices use their vanilla values."),
                    ("weighted", "Weighted Random", "Lower prices are favored."),
                    ("random", "Random", "Prices are randomized."),
                ];
            }

            result.Add(new OOTMMSettingSource(
                key,
                StringValue(Property(entry, "name")) ?? Humanize(key),
                StringValue(Property(entry, "category")) ?? "ootmm",
                type ?? InferType(Property(entry, "default"), values),
                StringValue(Property(entry, "description")),
                LiteralValue(Property(entry, "default")) ?? (spreadPrice ? "vanilla" : null),
                LongValue(Property(entry, "min")),
                LongValue(Property(entry, "max")),
                values));
        }
        return result;
    }

    public static IReadOnlyList<string> ReadItemIds(string sourceRoot)
    {
        var text = File.ReadAllText(Path.Combine(sourceRoot, "packages", "logic", "src", "items", "defs.ts"));
        var array = ExtractDelimited(text, text.IndexOf("const ITEM_IDS", StringComparison.Ordinal), '[', ']');
        return QuotedStringRegex().Matches(array).Select(x => Unescape(x.Groups[2].Value)).ToArray();
    }

    public static IReadOnlyDictionary<string, string> ReadItemNames(string sourceRoot)
    {
        var path = Path.Combine(sourceRoot, "packages", "generator", "lib", "combo", "names.ts");
        var text = File.ReadAllText(path);
        return ItemNameRegex().Matches(text)
            .ToDictionary(
                x => x.Groups["id"].Value,
                x => StringValue(x.Groups["name"].Value)!,
                StringComparer.Ordinal);
    }

    public static IReadOnlyList<OOTMMTrickSource> ReadTricks(string sourceRoot)
    {
        var path = Path.Combine(sourceRoot, "packages", "core", "src", "settings", "tricks.ts");
        var text = File.ReadAllText(path);
        return TrickObjectRegex().Matches(text)
            .Select(match =>
            {
                var body = "{" + match.Groups["body"].Value + "}";
                return new OOTMMTrickSource(
                    match.Groups["id"].Value,
                    StringValue(Property(body, "name")) ?? Humanize(match.Groups["id"].Value),
                    StringValue(Property(body, "tooltip")));
            })
            .ToArray();
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadItemGroups(string sourceRoot)
    {
        var text = File.ReadAllText(Path.Combine(sourceRoot, "packages", "logic", "src", "items", "groups.ts"));
        var bodies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in GroupStartRegex().Matches(text))
        {
            var start = text.IndexOf('[', match.Index + match.Length - 1);
            bodies[match.Groups[1].Value] = ExtractDelimited(text, start, '[', ']');
        }

        var resolved = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        IReadOnlyList<string> Resolve(string id, HashSet<string> stack)
        {
            if (resolved.TryGetValue(id, out var existing))
            {
                return existing;
            }
            if (!bodies.TryGetValue(id, out var body) || !stack.Add(id))
            {
                return [];
            }

            var values = ItemReferenceRegex().Matches(body).Select(x => x.Groups[1].Value).ToList();
            foreach (Match spread in GroupSpreadRegex().Matches(body))
            {
                values.AddRange(Resolve(spread.Groups[1].Value, stack));
            }
            stack.Remove(id);
            return resolved[id] = values.Distinct(StringComparer.Ordinal).ToArray();
        }

        foreach (var id in bodies.Keys)
        {
            Resolve(id, new HashSet<string>(StringComparer.Ordinal));
        }
        return resolved;
    }

    public static string ReadVersion(string sourceRoot)
    {
        var changelog = Path.Combine(sourceRoot, "CHANGELOG.md");
        if (!File.Exists(changelog))
        {
            return "source";
        }
        var match = VersionRegex().Match(File.ReadAllText(changelog));
        return match.Success ? match.Groups[1].Value : "source";
    }

    private static List<(string Value, string Name, string? Description)> ReadValues(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !raw.Contains('['))
        {
            return [];
        }
        var array = ExtractDelimited(raw, raw.IndexOf('['), '[', ']');
        return TopLevelObjects(array)
            .Select(x => (
                Value: StringValue(Property(x, "value")),
                Name: StringValue(Property(x, "name")),
                Description: StringValue(Property(x, "description"))))
            .Where(x => x.Value is not null)
            .Select(x => (x.Value!, x.Name ?? Humanize(x.Value!), x.Description))
            .ToList();
    }

    private static string InferType(string? defaultValue, IReadOnlyCollection<(string, string, string?)> values)
    {
        if (values.Count != 0) return "enum";
        var literal = LiteralValue(defaultValue);
        if (bool.TryParse(literal, out _)) return "boolean";
        if (long.TryParse(literal, out _)) return "number";
        return "enum";
    }

    private static string? Property(string text, string property)
    {
        var depthBrace = 0;
        var depthBracket = 0;
        var depthParen = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (SkipTrivia(text, ref i)) continue;
            switch (text[i])
            {
                case '{': depthBrace++; continue;
                case '}': depthBrace--; continue;
                case '[': depthBracket++; continue;
                case ']': depthBracket--; continue;
                case '(': depthParen++; continue;
                case ')': depthParen--; continue;
            }
            if (depthBrace != 1 || depthBracket != 0 || depthParen != 0 || !IsIdentifierStart(text[i]))
            {
                continue;
            }

            var start = i;
            while (i + 1 < text.Length && IsIdentifierPart(text[i + 1])) i++;
            if (!text.AsSpan(start, i - start + 1).SequenceEqual(property)) continue;
            var cursor = i + 1;
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            if (cursor >= text.Length || text[cursor] != ':') continue;
            cursor++;
            var valueStart = cursor;
            var valueBrace = 0;
            var valueBracket = 0;
            var valueParen = 0;
            for (; cursor < text.Length; cursor++)
            {
                if (SkipTrivia(text, ref cursor)) continue;
                switch (text[cursor])
                {
                    case '{': valueBrace++; break;
                    case '}':
                        if (valueBrace == 0 && valueBracket == 0 && valueParen == 0)
                            return text[valueStart..cursor].Trim();
                        valueBrace--;
                        break;
                    case '[': valueBracket++; break;
                    case ']': valueBracket--; break;
                    case '(': valueParen++; break;
                    case ')': valueParen--; break;
                    case ',' when valueBrace == 0 && valueBracket == 0 && valueParen == 0:
                        return text[valueStart..cursor].Trim();
                }
            }
        }
        return null;
    }

    private static IEnumerable<string> TopLevelObjects(string text)
    {
        var braceDepth = 0;
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (SkipTrivia(text, ref i)) continue;
            if (text[i] == '{')
            {
                if (braceDepth++ == 0) start = i;
            }
            else if (text[i] == '}' && --braceDepth == 0 && start >= 0)
            {
                yield return text[start..(i + 1)];
                start = -1;
            }
        }
    }

    private static string ExtractDelimited(string text, int searchStart, char open, char close)
    {
        var start = searchStart >= 0 ? text.IndexOf(open, searchStart) : -1;
        if (start < 0) return string.Empty;
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            if (SkipTrivia(text, ref i)) continue;
            if (text[i] == open) depth++;
            else if (text[i] == close && --depth == 0) return text[start..(i + 1)];
        }
        throw new InvalidDataException($"Unterminated '{open}' block in TypeScript source.");
    }

    private static bool SkipTrivia(string text, ref int index)
    {
        var c = text[index];
        if (c is '\'' or '"' or '`')
        {
            var quote = c;
            for (index++; index < text.Length; index++)
            {
                if (text[index] == '\\') index++;
                else if (text[index] == quote) return true;
            }
            return true;
        }
        if (c == '/' && index + 1 < text.Length && text[index + 1] == '/')
        {
            index = text.IndexOf('\n', index + 2);
            if (index < 0) index = text.Length - 1;
            return true;
        }
        if (c == '/' && index + 1 < text.Length && text[index + 1] == '*')
        {
            index = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
            if (index < 0) index = text.Length - 1;
            else index++;
            return true;
        }
        return false;
    }

    private static string? StringValue(string? raw)
    {
        raw = raw?.Trim();
        if (string.IsNullOrEmpty(raw) || raw.Length < 2 || raw[0] is not ('\'' or '"') || raw[^1] != raw[0])
        {
            return null;
        }
        return Unescape(raw[1..^1]);
    }

    private static string? LiteralValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return StringValue(raw) ?? raw.Trim() switch
        {
            "true" => "true",
            "false" => "false",
            var value when long.TryParse(value, out _) => value,
            _ => null,
        };
    }

    private static long? LongValue(string? raw) => long.TryParse(LiteralValue(raw), out var value) ? value : null;

    private static string Unescape(string value)
    {
        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                result.Append(value[i]);
                continue;
            }
            result.Append(value[++i] switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                var escaped => escaped,
            });
        }
        return result.ToString();
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c is '_' or '$';
    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
    private static string Humanize(string id) => Regex.Replace(id, "(?<!^)([A-Z])", " $1").Replace('_', ' ');

    [GeneratedRegex("(['\"])(.*?)\\1", RegexOptions.Singleline)]
    private static partial Regex QuotedStringRegex();

    [GeneratedRegex(@"export\s+const\s+([A-Z0-9_]+)\s*=\s*new\s+Set\s*\(")]
    private static partial Regex GroupStartRegex();

    [GeneratedRegex(@"Items\.([A-Z0-9_]+)")]
    private static partial Regex ItemReferenceRegex();

    [GeneratedRegex("""(?m)^\s*(?<id>[A-Z0-9_]+)\s*:\s*(?<name>"(?:\\.|[^"])*"|'(?:\\.|[^'])*')\s*,""")]
    private static partial Regex ItemNameRegex();

    [GeneratedRegex(@"(?ms)^  (?<id>[A-Z0-9_]+):\s*\{(?<body>.*?)(?=^  [A-Z0-9_]+:\s*\{|^\};)")]
    private static partial Regex TrickObjectRegex();

    [GeneratedRegex(@"\.\.\.([A-Z0-9_]+)")]
    private static partial Regex GroupSpreadRegex();

    [GeneratedRegex(@"^##\s+\[([0-9]+(?:\.[0-9]+)+)\]", RegexOptions.Multiline)]
    private static partial Regex VersionRegex();
}
