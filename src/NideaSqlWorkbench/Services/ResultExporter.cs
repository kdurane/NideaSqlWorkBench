using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml;
using ClosedXML.Excel;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Services;

/// <summary>Rows to export: column names and the rows themselves (read once, in order, so they can stream from a query).</summary>
public sealed record ExportData(IReadOnlyList<string> Headers, IEnumerable<object?[]> Rows, string? Table);

/// <summary>
/// Writes rows to a file; the format comes from the extension. Used for result grids (rows as shown: filtered and
/// sorted) and for whole tables streamed from the server (Table Data Export).
/// </summary>
public static class ResultExporter
{
    public static readonly (string Name, string[] Patterns)[] Filters =
    [
        ("CSV", ["*.csv"]), ("Tab separated", ["*.tsv", "*.txt"]), ("JSON", ["*.json"]), ("SQL INSERT statements", ["*.sql"]),
        ("Excel", ["*.xlsx"]), ("HTML", ["*.html"]), ("XML", ["*.xml"]), ("Markdown", ["*.md"]),
    ];

    public static void Export(ResultSetViewModel r, string path)
    {
        var headers = Enumerable.Range(0, r.ColumnCount).Select(r.ColumnHeader).ToList();
        Export(new ExportData(headers, GridRows(r), r.Data.Table), path);
    }

    private static IEnumerable<object?[]> GridRows(ResultSetViewModel r)
    {
        for (var i = 0; i < r.RowCount; i++)
        {
            var row = new object?[r.ColumnCount];
            for (var c = 0; c < row.Length; c++) row[c] = r.GetValue(i, c);
            yield return row;
        }
    }

    /// <summary>Writes the rows; returns how many were written.</summary>
    /// <remarks>Written under another name first: one that fails or is stopped leaves no file that looks complete, and an earlier one as it was.</remarks>
    public static long Export(ExportData d, string path)
    {
        var tmp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Guid.NewGuid():N}.partial{Path.GetExtension(path)}");
        try
        {
            var n = Write(d, tmp);
            File.Move(tmp, path, overwrite: true);
            return n;
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }

    private static long Write(ExportData d, string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".xlsx" => Excel(d, path),
            ".json" => Json(d, path),
            ".sql" => Sql(d, path),
            ".html" or ".htm" => Html(d, path),
            ".xml" => Xml(d, path),
            ".md" => Markdown(d, path),
            ".tsv" or ".txt" => Delimited(d, path, '\t'),
            _ => Delimited(d, path, ','),
        };
    }

    private static long Markdown(ExportData d, string path)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16);
        static string M(string s) => s.Replace("|", "\\|").Replace("\r\n", "<br>").Replace("\n", "<br>");
        w.WriteLine("| " + string.Join(" | ", d.Headers.Select(M)) + " |");
        w.WriteLine("|" + string.Concat(d.Headers.Select(_ => "---|")));
        long n = 0;
        foreach (var row in d.Rows)
        {
            w.WriteLine("| " + string.Join(" | ", row.Select(v => M(v is null ? "NULL" : ValueFormatter.FormatFull(v)))) + " |");
            n++;
        }
        return n;
    }

    private static long Delimited(ExportData d, string path, char sep)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(true), 1 << 16);
        return Delimited(d, w, sep);
    }

    public static long Delimited(ExportData d, TextWriter w, char sep)
    {
        // quoted when it would otherwise read back as something else: the separator, quotes, line breaks, and text that
        // an unquoted field means NULL by ("NULL", "\N", empty) — NULL itself is written unquoted
        string Q(string s) => s.Length == 0 || s is "NULL" or "\\N" || s.IndexOfAny([sep, '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        w.WriteLine(string.Join(sep, d.Headers.Select(Q)));
        long n = 0;
        foreach (var row in d.Rows)
        {
            w.WriteLine(string.Join(sep, row.Select(v => v is not null ? Q(ValueFormatter.FormatFull(v)) : "NULL")));
            n++;
        }
        return n;
    }

    private static long Json(ExportData d, string path)
    {
        using var fs = File.Create(path);
        return Json(d, fs);
    }

    public static long Json(ExportData d, Stream stream)
    {
        using var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        w.WriteStartArray();
        long n = 0;
        foreach (var row in d.Rows)
        {
            w.WriteStartObject();
            for (var c = 0; c < d.Headers.Count; c++)
            {
                w.WritePropertyName(d.Headers[c]);
                switch (row[c])
                {
                    case null: w.WriteNullValue(); break;
                    case bool b: w.WriteBooleanValue(b); break;
                    case int or long or short or sbyte or byte or uint or ulong or ushort or decimal or double or float:
                        w.WriteRawValue(ValueFormatter.Format(row[c]));
                        break;
                    case var v: w.WriteStringValue(ValueFormatter.FormatFull(v)); break;
                }
            }
            w.WriteEndObject();
            if (++n % 1000 == 0) w.Flush();
        }
        w.WriteEndArray();
        return n;
    }

    private static long Sql(ExportData d, string path)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16);
        var table = SqlQuote.Identifier(d.Table ?? "result");
        var cols = string.Join(", ", d.Headers.Select(SqlQuote.Identifier));
        long n = 0;
        foreach (var row in d.Rows)
        {
            w.WriteLine($"INSERT INTO {table} ({cols}) VALUES ({string.Join(", ", row.Select(SqlQuote.Literal))});");
            n++;
        }
        return n;
    }

    private static long Html(ExportData d, string path)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16);
        w.WriteLine("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><style>table{border-collapse:collapse;font-family:sans-serif;font-size:13px}td,th{border:1px solid #ccc;padding:3px 6px}th{background:#eee}</style></head><body><table><tr>");
        foreach (var h in d.Headers) w.Write($"<th>{WebUtility.HtmlEncode(h)}</th>");
        w.WriteLine("</tr>");
        long n = 0;
        foreach (var row in d.Rows)
        {
            w.Write("<tr>");
            foreach (var v in row) w.Write($"<td>{WebUtility.HtmlEncode(v is not null ? ValueFormatter.FormatFull(v) : "NULL")}</td>");
            w.WriteLine("</tr>");
            n++;
        }
        w.WriteLine("</table></body></html>");
        return n;
    }

    private static long Xml(ExportData d, string path)
    {
        using var w = XmlWriter.Create(path, new XmlWriterSettings { Indent = true });
        w.WriteStartElement("rows");
        long n = 0;
        foreach (var row in d.Rows)
        {
            w.WriteStartElement("row");
            for (var c = 0; c < d.Headers.Count; c++)
            {
                w.WriteStartElement("field");
                w.WriteAttributeString("name", d.Headers[c]);
                if (row[c] is { } v) w.WriteString(ValueFormatter.FormatFull(v));
                else w.WriteAttributeString("null", "true");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            n++;
        }
        w.WriteEndElement();
        return n;
    }

    /// <summary>An Excel sheet holds 1,048,576 rows: the header and this many more.</summary>
    private const int ExcelMaxRows = 1_048_575;

    private static long Excel(ExportData d, string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(SafeSheetName(d.Table ?? "Result"));
        for (var c = 0; c < d.Headers.Count; c++)
        {
            ws.Cell(1, c + 1).Value = d.Headers[c];
            ws.Cell(1, c + 1).Style.Font.Bold = true;
        }
        var n = 0;
        foreach (var row in d.Rows)
        {
            if (n == ExcelMaxRows) throw new InvalidOperationException($"An Excel sheet holds at most {ExcelMaxRows:N0} rows; export to CSV instead.");
            for (var c = 0; c < row.Length; c++)
            {
                var cell = ws.Cell(n + 2, c + 1);
                switch (row[c])
                {
                    case null: break;
                    // Excel's dates start in 1900: older ones go in as text
                    case DateOnly { Year: >= 1900 } day: cell.Value = day.ToDateTime(TimeOnly.MinValue); break;
                    case MySqlConnector.MySqlDateTime { IsValidDateTime: true, Year: >= 1900 } md: cell.Value = md.GetDateTime(); break;
                    case DateTime { Year: >= 1900 } dt: cell.Value = dt; break;
                    case bool b: cell.Value = b; break;
                    case int or long or short or sbyte or byte or uint or ushort or double or float or decimal:
                        cell.Value = Convert.ToDouble(row[c], CultureInfo.InvariantCulture);
                        break;
                    case var v: cell.Value = ValueFormatter.FormatFull(v); break;
                }
            }
            n++;
        }
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents(1, Math.Min(n + 1, 200));
        wb.SaveAs(path);
        return n;
    }

    private static string SafeSheetName(string name)
    {
        var s = string.Concat(name.Where(ch => ch is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':')));
        return s.Length == 0 ? "Result" : s.Length > 31 ? s[..31] : s;
    }
}
