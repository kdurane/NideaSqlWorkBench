using System.Text;

namespace NideaSqlWorkbench.Core.Text;

/// <summary>Reads rows copied from a grid or spreadsheet: tab separated, a cell with tabs or line breaks in double quotes.</summary>
public static class TabText
{
    /// <summary>The cells; null is the unquoted word NULL, as the grid copies it.</summary>
    public static List<string?[]> Parse(string text)
    {
        var rows = new List<string?[]>();
        var row = new List<string?>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '"' && ClosingQuote(text, i) is var close and > 0)
            {
                row.Add(text[(i + 1)..close].Replace("\"\"", "\""));
                i = close + 1;
            }
            else
            {
                var end = text.AsSpan(i).IndexOfAny('\t', '\n', '\r');
                end = end < 0 ? text.Length : i + end;
                var cell = text[i..end];
                row.Add(cell == "NULL" ? null : cell);
                i = end;
            }
            if (i < text.Length && text[i] == '\t')
            {
                i++;
                if (i == text.Length) row.Add("");   // ends in a tab: an empty last cell
                else if (text[i] is '\n' or '\r') row.Add("");
                else continue;
            }
            if (i < text.Length && text[i] == '\r') i++;
            if (i < text.Length && text[i] == '\n') i++;
            rows.Add([.. row]);
            row.Clear();
        }
        if (row.Count > 0) rows.Add([.. row]);
        return rows;
    }

    /// <summary>The quote ending the cell opened at <paramref name="open"/>, or -1 if the cell isn't a quoted one (a lone inch mark, say).</summary>
    private static int ClosingQuote(string text, int open)
    {
        for (var i = open + 1; i < text.Length; i++)
        {
            if (text[i] != '"') continue;
            if (i + 1 < text.Length && text[i + 1] == '"') { i++; continue; }
            return i + 1 == text.Length || text[i + 1] is '\t' or '\n' or '\r' ? i : -1;
        }
        return -1;
    }

    /// <summary>A plain text table with borders, as the mysql client prints one.</summary>
    public static string Table(IReadOnlyList<string> headers, IReadOnlyList<bool> rightAligned, IEnumerable<string[]> rows)
    {
        var cells = rows.Select(r => r.Select(OneLine).ToArray()).ToList();
        var widths = headers.Select((h, c) => Math.Max(Width(h), cells.Count == 0 ? 0 : cells.Max(r => Width(r[c])))).ToArray();
        var line = "+" + string.Concat(widths.Select(w => new string('-', w + 2) + "+")) + "\n";
        var sb = new StringBuilder(line);
        void Row(IReadOnlyList<string> r, bool header)
        {
            sb.Append('|');
            for (var c = 0; c < widths.Length; c++)
            {
                var pad = new string(' ', widths[c] - Width(r[c]));
                sb.Append(' ').Append(rightAligned[c] && !header ? pad + r[c] : r[c] + pad).Append(" |");
            }
            sb.Append('\n');
        }
        Row(headers, true);
        sb.Append(line);
        foreach (var r in cells) Row(r, false);
        if (cells.Count > 0) sb.Append(line);
        return sb.ToString();
    }

    /// <summary>One column per line, as the mysql client does for \G.</summary>
    public static string Vertical(IReadOnlyList<string> headers, IEnumerable<string[]> rows)
    {
        var width = headers.Count == 0 ? 0 : headers.Max(Width);
        var sb = new StringBuilder();
        var n = 0;
        foreach (var r in rows)
        {
            sb.Append($"*************************** {++n}. row ***************************\n");
            for (var c = 0; c < headers.Count; c++)
                sb.Append(new string(' ', width - Width(headers[c]))).Append(headers[c]).Append(": ").Append(r[c]).Append('\n');
        }
        return sb.ToString();
    }

    private static string OneLine(string s) => s.AsSpan().IndexOfAny("\r\n\t") < 0 ? s : s.Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");

    /// <summary>Columns a text takes in a fixed-width font: wide East Asian characters two, combining marks none.</summary>
    private static int Width(string s)
    {
        if (System.Text.Ascii.IsValid(s)) return s.Length;
        var w = 0;
        foreach (var r in s.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(r);
            if (cat is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark or System.Globalization.UnicodeCategory.Format) continue;
            var v = r.Value;
            w += v is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
                or >= 0xFE30 and <= 0xFE6F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or >= 0x1F300 and <= 0x1FAFF or >= 0x20000 and <= 0x3FFFD ? 2 : 1;
        }
        return w;
    }
}
