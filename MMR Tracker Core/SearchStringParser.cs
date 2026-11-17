using System.Data;

namespace MMR_Tracker_Core;

/// <summary>
/// Game-independent form of the original tracker search language.
/// </summary>
public sealed record TrackerSearchObject
{
    public bool Starred { get; init; }
    public string? Id { get; init; }
    public string? Name { get; init; }
    public string? OriginalItem { get; init; }
    public string? AssignedItem { get; init; }
    public string? Area { get; init; }
    public IReadOnlyList<string>? ValidItemTypes { get; init; }
}

public static class SearchStringParser
{
    private static readonly HashSet<char> LogicCharacters = ['&', '|', '+', '*', '(', ')'];
    private static string currentString = string.Empty;
    private static bool currentStringIsError;

    public static bool Filter(TrackerSearchObject value, string searchTerm, string nameToCompare)
    {
        if (searchTerm != currentString)
        {
            currentString = searchTerm;
            currentStringIsError = false;
        }
        else if (currentStringIsError) return false;

        if (string.IsNullOrWhiteSpace(searchTerm)) return true;

        var starredOnly = false;
        while (searchTerm.Length > 0 && searchTerm[0] is '^' or '*')
        {
            if (searchTerm[0] == '*') starredOnly = true;
            searchTerm = searchTerm[1..];
        }
        if (starredOnly && !value.Starred) return false;
        if (string.IsNullOrWhiteSpace(searchTerm)) return true;

        var expression = string.Concat(Tokenize(searchTerm)
            .Select(token => EvaluateToken(token, value, nameToCompare)));
        try
        {
            var solution = new DataTable().Compute(expression, string.Empty);
            return !int.TryParse(solution.ToString(), out var result) || result > 0;
        }
        catch
        {
            currentStringIsError = true;
            return false;
        }
    }

    private static IReadOnlyList<string> Tokenize(string input)
    {
        var result = new List<string>();
        var current = string.Empty;
        var escaped = false;
        foreach (var character in input)
        {
            if (character == '\\' && !escaped)
            {
                escaped = true;
                continue;
            }
            if (LogicCharacters.Contains(character) && !escaped)
            {
                if (current.Length > 0)
                {
                    result.Add(current);
                    current = string.Empty;
                }
                result.Add(character switch { '&' => "*", '|' => "+", _ => character.ToString() });
            }
            else current += character;
            escaped = false;
        }
        if (current.Length > 0) result.Add(current);
        return result;
    }

    private static string EvaluateToken(string token, TrackerSearchObject value, string nameToCompare)
    {
        if (token.Length == 1 && LogicCharacters.Contains(token[0])) return token;

        var inverse = false;
        var exact = false;
        while (token.Length > 0 && token[0] is '!' or '=')
        {
            if (token[0] == '!') inverse = true;
            if (token[0] == '=') exact = true;
            token = token[1..];
        }
        if (token.Length == 0) return "1";
        if (string.IsNullOrWhiteSpace(token)) return string.Empty;
        token = token.Trim();
        if (token.Length == 1 && "_#@~$%".Contains(token[0])) return "1";

        var matched = token[0] switch
        {
            '_' => Match(value.AssignedItem, token[1..], exact),
            '#' => Match(value.Area, token[1..], exact),
            '@' => MatchAny(value.ValidItemTypes, token[1..], exact),
            '~' => Match(value.Id, token[1..], exact),
            '$' => Match(value.OriginalItem, token[1..], exact),
            '%' => Match(value.Name, token[1..], exact),
            _ => Match(nameToCompare, token, exact),
        };
        return matched is null || matched == inverse ? "0" : "1";
    }

    private static bool? Match(string? value, string term, bool exact) =>
        value is null ? null : (exact
            ? value.Equals(term, StringComparison.CurrentCultureIgnoreCase)
            : value.Contains(term, StringComparison.CurrentCultureIgnoreCase));

    private static bool? MatchAny(IEnumerable<string>? values, string term, bool exact) =>
        values is null ? null : values.Any(value => Match(value, term, exact) == true);
}
