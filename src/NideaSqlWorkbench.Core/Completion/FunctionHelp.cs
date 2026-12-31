using System.Text.RegularExpressions;

namespace NideaSqlWorkbench.Core.Completion;

/// <summary>
/// The short version of a function's page in the server's help (HELP 'LEFT'): how it's called, what it does, and one
/// example with its result. The pages differ by server version: 10.11's have no Syntax section, others start with
/// "MariaDB starting with 10.3"; whatever isn't there is left empty.
/// </summary>
public sealed partial record FunctionHelp(string Signature, string Summary, string Example)
{
    private const int MaxSummary = 320;
    private const int MaxExample = 120;

    public static FunctionHelp? Parse(string function, string page)
    {
        var sections = Sections(page);
        string[] Body(string title) => sections.FirstOrDefault(s => s.Title.StartsWith(title, StringComparison.OrdinalIgnoreCase)).Lines ?? [];

        var summary = Paragraphs(Body("Description")).FirstOrDefault()
                      ?? sections.Where(s => !s.Title.StartsWith("Syntax", StringComparison.OrdinalIgnoreCase) && !s.Title.StartsWith("Example", StringComparison.OrdinalIgnoreCase))
                          .SelectMany(s => Paragraphs(s.Lines)).FirstOrDefault(p => !SinceVersion().IsMatch(p));
        if (summary is null) return null;
        return new FunctionHelp(SignatureIn(function, Body("Syntax")), Shorten(Emphasis().Replace(summary, "$1")),
            ExampleIn(function, [.. sections.SelectMany(s => s.Lines)]));
    }

    /// <summary>The function this one is only another name for, when that's all its page says.</summary>
    public string? SynonymOf(string function) =>
        Summary.Length < 120 && !Summary.Contains(" which ") &&
        (Summary.StartsWith(function, StringComparison.OrdinalIgnoreCase) || Summary.StartsWith("This ")) && Synonym().Match(Summary) is { Success: true } m &&
        !m.Groups[1].Value.Equals(function, StringComparison.OrdinalIgnoreCase) ? m.Groups[1].Value.ToUpperInvariant() : null;

    /// <summary>Titles are underlined with dashes; what's before the first has none.</summary>
    private static List<(string Title, string[] Lines)> Sections(string page)
    {
        var lines = page.ReplaceLineEndings("\n").Split('\n');
        var sections = new List<(string, string[])>();
        var (title, from) = ("", 0);
        for (var i = 0; i + 1 < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0 || !lines[i + 1].StartsWith("---") || lines[i + 1].Trim().Trim('-').Length > 0) continue;
            sections.Add((title, lines[from..i]));
            (title, from) = (lines[i].Trim(), i + 2);
        }
        sections.Add((title, lines[from..]));
        return sections;
    }

    /// <summary>Paragraphs of prose, unwrapped: not lists, tables or the page's address.</summary>
    private static IEnumerable<string> Paragraphs(string[] lines)
    {
        var words = new List<string>();
        foreach (var line in lines.Append(""))
        {
            if (line.Trim().Length > 0) { words.Add(line.Trim().TrimEnd('\\')); continue; }
            if (words.Count > 0 && words[0][0] is not ('|' or '*' or '+') && !words[0].StartsWith("URL:")) yield return string.Join(' ', words);
            words.Clear();
        }
    }

    private static string SignatureIn(string function, string[] lines)
    {
        var at = Array.FindIndex(lines, l => l.TrimStart().StartsWith(function, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return "";
        // up to its closing bracket, which can be some lines on
        var text = string.Join(' ', lines[at..].TakeWhile(l => l.Trim().Length > 0).Select(l => l.Trim()));
        var open = text.IndexOf('(');
        if (open < 0 || text[function.Length..open].Trim().Length > 0) return lines[at].Trim();
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth == 0) return Emphasis().Replace(text[..(i + 1)], "$1");
        }
        return "";
    }

    /// <summary>The first one-line SELECT that is a call of the function and gives a single value: "LEFT('MariaDB', 5) → Maria".</summary>
    private static string ExampleIn(string function, string[] lines)
    {
        for (var i = 0; i + 5 < lines.Length; i++)
        {
            var sql = lines[i].Trim();
            if (!sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase) || !sql.EndsWith(';') || sql.Length > MaxExample) continue;
            if (!Regex.IsMatch(sql, $@"^SELECT\s+{Regex.Escape(function)}\b", RegexOptions.IgnoreCase)) continue;
            var (border, value) = (lines[i + 1].Trim(), lines[i + 4].Trim());
            if (!border.StartsWith("+-") || border.Count(c => c == '+') != 2 || lines[i + 3].Trim() != border || lines[i + 5].Trim() != border) continue;
            if (value.Length < 2 || value[0] != '|' || value[^1] != '|' || value.Length > MaxExample) continue;
            return $"{sql[7..^1].Trim()}  →  {value[1..^1].Trim()}";
        }
        return "";
    }

    private static string Shorten(string text)
    {
        if (text.Length <= MaxSummary) return text;
        var end = text.LastIndexOf(". ", MaxSummary, StringComparison.Ordinal);
        return end > 40 ? text[..(end + 1)] : text[..text.LastIndexOf(' ', MaxSummary)] + "…";
    }

    [GeneratedRegex(@"(?<!\w)_(\w+?)_(?!\w)")]
    private static partial Regex Emphasis();

    [GeneratedRegex(@"\b(?:was|were) (?:added|introduced)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SinceVersion();

    [GeneratedRegex(@"\b(?:synonyms?|alias(?:es)?) (?:for|of) (?:the )?(\w+)", RegexOptions.IgnoreCase)]
    private static partial Regex Synonym();
}
