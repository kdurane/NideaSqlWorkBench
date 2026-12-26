using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml;
using ClosedXML.Excel;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Services;

/// <summary>Writes a result grid's rows (as shown: filtered and sorted) to a file; the format comes from the extension.</summary>
public static class ResultExporter
{
    public static void Export(ResultSetViewModel r, string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".xlsx": Excel(r, path); return;
            case ".json": Json(r, path); return;
            case ".sql": Sql(r, path); return;
            case ".html" or ".htm": Html(r, path); return;
            case ".xml": Xml(r, path); return;
            case ".tsv" or ".txt": Delimited(r, path, '\t'); return;
            default: Delimited(r, path, ','); return;
        }
    }

    private static IEnumerable<int> Cols(ResultSetViewModel r) => Enumerable.Range(0, r.ColumnCount);

    private static void Delimited(ResultSetViewModel r, string path, char sep)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(true));
        string Q(string s) => s.IndexOfAny([sep, '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        w.WriteLine(string.Join(sep, Cols(r).Select(c => Q(r.ColumnHeader(c)))));
        for (var i = 0; i < r.RowCount; i++)
            w.WriteLine(string.Join(sep, Cols(r).Select(c => r.GetValue(i, c) is { } v ? Q(ValueFormatter.FormatFull(v)) : "NULL")));
    }

    private static void Json(ResultSetViewModel r, string path)
    {
        using var fs = File.Create(path);
        using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
        w.WriteStartArray();
        for (var i = 0; i < r.RowCount; i++)
        {
            w.WriteStartObject();
            foreach (var c in Cols(r))
            {
                w.WritePropertyName(r.ColumnHeader(c));
                switch (r.GetValue(i, c))
                {
                    case null: w.WriteNullValue(); break;
                    case bool b: w.WriteBooleanValue(b); break;
                    case int or long or short or sbyte or byte or uint or ulong or ushort or decimal or double or float:
                        w.WriteRawValue(ValueFormatter.Format(r.GetValue(i, c)));
                        break;
                    case var v: w.WriteStringValue(ValueFormatter.FormatFull(v)); break;
                }
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void Sql(ResultSetViewModel r, string path)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false));
        var table = SqlQuote.Identifier(r.Data.Table ?? "result");
        var cols = string.Join(", ", Cols(r).Select(c => SqlQuote.Identifier(r.ColumnHeader(c))));
        for (var i = 0; i < r.RowCount; i++)
            w.WriteLine($"INSERT INTO {table} ({cols}) VALUES ({string.Join(", ", Cols(r).Select(c => SqlQuote.Literal(r.GetValue(i, c))))});");
    }

    private static void Html(ResultSetViewModel r, string path)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false));
        w.WriteLine("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><style>table{border-collapse:collapse;font-family:sans-serif;font-size:13px}td,th{border:1px solid #ccc;padding:3px 6px}th{background:#eee}</style></head><body><table><tr>");
        foreach (var c in Cols(r)) w.Write($"<th>{WebUtility.HtmlEncode(r.ColumnHeader(c))}</th>");
        w.WriteLine("</tr>");
        for (var i = 0; i < r.RowCount; i++)
        {
            w.Write("<tr>");
            foreach (var c in Cols(r)) w.Write($"<td>{WebUtility.HtmlEncode(r.GetValue(i, c) is { } v ? ValueFormatter.FormatFull(v) : "NULL")}</td>");
            w.WriteLine("</tr>");
        }
        w.WriteLine("</table></body></html>");
    }

    private static void Xml(ResultSetViewModel r, string path)
    {
        using var w = XmlWriter.Create(path, new XmlWriterSettings { Indent = true });
        w.WriteStartElement("rows");
        for (var i = 0; i < r.RowCount; i++)
        {
            w.WriteStartElement("row");
            foreach (var c in Cols(r))
            {
                w.WriteStartElement("field");
                w.WriteAttributeString("name", r.ColumnHeader(c));
                if (r.GetValue(i, c) is { } v) w.WriteString(ValueFormatter.FormatFull(v));
                else w.WriteAttributeString("null", "true");
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    private static void Excel(ResultSetViewModel r, string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(SafeSheetName(r.Data.Table ?? "Result"));
        foreach (var c in Cols(r))
        {
            ws.Cell(1, c + 1).Value = r.ColumnHeader(c);
            ws.Cell(1, c + 1).Style.Font.Bold = true;
        }
        for (var i = 0; i < r.RowCount; i++)
        foreach (var c in Cols(r))
        {
            var cell = ws.Cell(i + 2, c + 1);
            switch (r.GetValue(i, c))
            {
                case null: break;
                case DateTime d: cell.Value = d; break;
                case bool b: cell.Value = b; break;
                case int or long or short or sbyte or byte or uint or ushort or double or float or decimal:
                    cell.Value = Convert.ToDouble(r.GetValue(i, c), CultureInfo.InvariantCulture);
                    break;
                case var v: cell.Value = ValueFormatter.FormatFull(v); break;
            }
        }
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents(1, Math.Min(r.RowCount + 1, 200));
        wb.SaveAs(path);
    }

    private static string SafeSheetName(string name)
    {
        var s = string.Concat(name.Where(ch => ch is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':')));
        return s.Length == 0 ? "Result" : s.Length > 31 ? s[..31] : s;
    }
}
