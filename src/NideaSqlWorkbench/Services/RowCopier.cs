using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Core.Text;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Services;

public enum CopyFormat { Csv, Json, Markdown, TextTable, Vertical, Insert, Update, InList }

/// <summary>A selection of a result's cells as text to paste elsewhere.</summary>
public static class RowCopier
{
    /// <summary>The text, or null with why not.</summary>
    /// <remarks>INSERT and UPDATE take every column of the selected rows, whichever columns are selected.</remarks>
    public static string? Copy(ResultSetViewModel r, (int Row1, int Col1, int Row2, int Col2) selection, CopyFormat format, out string? why)
    {
        why = null;
        var (r1, c1, r2, c2) = selection;
        if (r1 < 0 || r2 >= r.RowCount) { why = "Nothing is selected."; return null; }
        var rows = Enumerable.Range(r1, r2 - r1 + 1).ToList();
        if (format is CopyFormat.Insert or CopyFormat.Update) (c1, c2) = (0, r.ColumnCount - 1);
        var cols = Enumerable.Range(c1, c2 - c1 + 1).ToList();
        var headers = cols.Select(r.ColumnHeader).ToList();
        var data = rows.Select(row => cols.Select(c => r.GetValue(row, c)).ToArray());
        // the table's own column names (a result may show aliases)
        string Column(int c) => SqlQuote.Identifier(r.Data.Columns[c].BaseColumn is { Length: > 0 } b ? b : r.ColumnHeader(c));
        var table = SqlQuote.Identifier(r.Data.Table ?? "table");
        switch (format)
        {
            case CopyFormat.Csv:
                using (var w = new StringWriter { NewLine = "\n" })
                {
                    ResultExporter.Delimited(new ExportData(headers, data, null), w, ',');
                    return w.ToString();
                }
            case CopyFormat.Json:
                using (var m = new MemoryStream())
                {
                    ResultExporter.Json(new ExportData(headers, data, null), m);
                    return System.Text.Encoding.UTF8.GetString(m.ToArray());
                }
            case CopyFormat.Markdown:
            {
                static string M(string s) => s.Replace("|", "\\|").Replace("\r\n", "<br>").Replace("\n", "<br>");
                var lines = new List<string>
                {
                    "| " + string.Join(" | ", headers.Select(M)) + " |",
                    "|" + string.Concat(cols.Select(c => r.IsRightAligned(c) ? "---:|" : "---|")),
                };
                lines.AddRange(data.Select(row => "| " + string.Join(" | ", row.Select(v => M(Text(v)))) + " |"));
                return string.Join("\n", lines) + "\n";
            }
            case CopyFormat.TextTable:
                return TabText.Table(headers, [.. cols.Select(r.IsRightAligned)], data.Select(row => row.Select(Text).ToArray()));
            case CopyFormat.Vertical:
                return TabText.Vertical(headers, data.Select(row => row.Select(Text).ToArray()));
            case CopyFormat.Insert:
                return $"INSERT INTO {table} ({string.Join(", ", cols.Select(Column))}) VALUES\n" +
                       string.Join(",\n", data.Select(row => "(" + string.Join(", ", row.Select(SqlQuote.Literal)) + ")")) + ";";
            case CopyFormat.Update:
            {
                var key = r.Data.KeyColumns;
                if (key.Length == 0) { why = "UPDATE needs the table's whole key in the result, to find each row again."; return null; }
                var set = cols.Where(c => !key.Contains(c)).ToList();
                if (set.Count == 0) { why = "Every column in this result is part of the key, so there's nothing to set."; return null; }
                // the key as the row has it in the table, not as edited here
                object? Key(int row, int c) => r.RowAt(row).Original is { } o ? o[c] : r.GetValue(row, c);
                return string.Join("\n", rows.Select(row =>
                    $"UPDATE {table} SET {string.Join(", ", set.Select(c => $"{Column(c)} = {SqlQuote.Literal(r.GetValue(row, c))}"))}" +
                    $" WHERE {string.Join(" AND ", key.Select(c => $"{Column(c)} = {SqlQuote.Literal(Key(row, c))}"))};"));
            }
            case CopyFormat.InList:
            {
                if (c1 != c2) { why = "Select cells in one column for an IN (…) list."; return null; }
                var values = data.Select(row => row[0]).ToList();
                if (values.Any(v => v is null)) { why = "The selection has a NULL, which IN (…) never matches. Leave it out and use IS NULL as well."; return null; }
                return "IN (" + string.Join(", ", values.Select(SqlQuote.Literal).Distinct()) + ")";
            }
            default: throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static string Text(object? v) => v is null ? "NULL" : ValueFormatter.FormatFull(v);
}
