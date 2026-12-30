using System.Text;

namespace NideaSqlWorkbench.Core.Server;

/// <summary>
/// A my.cnf file, edited line by line: only the lines of options that change are touched, comments and everything else
/// stay as they are. The server takes - and _ in a name as the same, and the last of several.
/// </summary>
public sealed class OptionFile
{
    private readonly List<string> _lines;

    private OptionFile(List<string> lines) => _lines = lines;

    public static OptionFile Parse(string text) => new([.. text.Split('\n')]);

    public override string ToString() => string.Join('\n', _lines);

    public IReadOnlyList<string> Sections => [.. _lines.Select(SectionOf).OfType<string>().Distinct()];

    /// <summary>The options set in a section: name and value (null: just the name, as skip-networking).</summary>
    public IReadOnlyList<(string Name, string? Value)> Options(string section)
    {
        var list = new List<(string, string?)>();
        foreach (var (i, name) in Lines(section))
        {
            var eq = _lines[i].IndexOf('=');
            list.Add((name, eq < 0 ? null : Value(_lines[i][(eq + 1)..])));
        }
        return list;
    }

    public string? Get(string section, string name) => Options(section).LastOrDefault(o => Same(o.Name, name)).Value;

    /// <summary>Sets an option: on its line if there is one (the last, which is the one that counts), else at the end of the section.</summary>
    public void Set(string section, string name, string? value)
    {
        if (name.Trim().Length == 0 || name.AsSpan().IndexOfAny("=\r\n#[") >= 0 || value?.AsSpan().IndexOfAny("\r\n") >= 0)
            throw new ArgumentException("That can't be written in an options file.");
        var line = value is null ? name.Trim() : $"{name.Trim()} = {Written(value)}";
        var at = Lines(section).Where(l => Same(l.Name, name)).Select(l => (int?)l.Line).LastOrDefault();
        if (at is { } i) { _lines[i] = line + (_lines[i].EndsWith('\r') ? "\r" : ""); return; }
        var start = _lines.FindLastIndex(l => SectionOf(l) == section);
        if (start < 0)
        {
            while (_lines.Count > 0 && _lines[^1].Trim().Length == 0) _lines.RemoveAt(_lines.Count - 1);
            if (_lines.Count > 0) _lines.Add("");
            _lines.AddRange([$"[{section}]", line, ""]);
            return;
        }
        var end = start + 1;
        while (end < _lines.Count && SectionOf(_lines[end]) is null && !_lines[end].TrimStart().StartsWith('!')) end++;
        while (end > start + 1 && _lines[end - 1].Trim().Length == 0) end--;
        _lines.Insert(end, line);
    }

    /// <summary>Takes an option out by making its lines comments.</summary>
    public void Remove(string section, string name)
    {
        foreach (var (i, _) in Lines(section).Where(l => Same(l.Name, name)).ToList()) _lines[i] = "#" + _lines[i];
    }

    private IEnumerable<(int Line, string Name)> Lines(string section)
    {
        string? current = null;
        for (var i = 0; i < _lines.Count; i++)
        {
            var t = _lines[i].Trim();
            if (SectionOf(t) is { } s) { current = s; continue; }
            if (current != section || t.Length == 0 || t[0] is '#' or ';' or '!') continue;
            var end = t.AsSpan().IndexOfAny('=', '#');
            var name = (end < 0 ? t : t[..end]).Trim();
            if (name.Length > 0) yield return (i, name);
        }
    }

    private static string? SectionOf(string line)
    {
        var t = line.Trim();
        return t.StartsWith('[') && t.IndexOf(']') is var end and > 1 ? t[1..end].Trim() : null;
    }

    private static bool Same(string a, string b) => Plain(a) == Plain(b);
    private static string Plain(string s) => s.Trim().Replace('-', '_').ToLowerInvariant();

    /// <summary>The value as the server reads it: a # after a space starts a comment, quotes around it go, \ escapes.</summary>
    private static string Value(string raw)
    {
        var s = raw.Trim();
        if (s.Length > 0 && s[0] is '\'' or '"')
        {
            var close = s.IndexOf(s[0], 1);
            if (close > 0) return Unescape(s[1..close]);
        }
        var hash = s.IndexOf('#');
        return Unescape((hash < 0 ? s : s[..hash]).Trim());
    }

    private static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 == s.Length) { sb.Append(s[i]); continue; }
            var c = s[++i];
            switch (c)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'b': sb.Append('\b'); break;
                case 's': sb.Append(' '); break;
                case '\\' or '"' or '\'': sb.Append(c); break;
                default: sb.Append('\\').Append(c); break;
            }
        }
        return sb.ToString();
    }

    private static string Written(string value)
    {
        var v = value.Trim().Replace("\\", "\\\\");
        return v.Contains('#') || v.Contains('\'') || v.Contains('"') ? "\"" + v.Replace("\"", "\\\"") + "\"" : v;
    }
}
