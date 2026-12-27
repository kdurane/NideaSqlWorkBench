using System.Globalization;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;

namespace NideaSqlWorkbench.Core.Transfer;

public enum TabularFormat { Csv, Json, Excel }

public sealed class TabularOptions
{
    /// <summary>CSV field separator; '\0' = work it out from the first lines.</summary>
    public char Delimiter { get; init; }
    public char Quote { get; init; } = '"';
    /// <summary>The first row (CSV, Excel) holds the column names.</summary>
    public bool HasHeader { get; init; } = true;
    /// <summary>Excel sheet to read (null = the first).</summary>
    public string? Sheet { get; init; }
    /// <summary>CSV: an unquoted field with this text is NULL ("NULL", "\N"); quoted ("NULL") it's the text.</summary>
    public IReadOnlyList<string> NullMarkers { get; init; } = DefaultNullMarkers;
    /// <summary>CSV: an unquoted empty field is NULL (a quoted "" is always an empty string).</summary>
    public bool EmptyAsNull { get; init; } = true;

    public static readonly string[] DefaultNullMarkers = ["NULL", "\\N"];
}

/// <summary>
/// Rows of a CSV/TSV, JSON or Excel file as text (null = no value), for Table Data Import. Values keep the file's text
/// (numbers as written, Excel dates as yyyy-MM-dd[ HH:mm:ss]) and the server converts them to the column types.
/// Each format says NULL its own way, and the reader turns that into null: JSON null; an empty Excel cell; in CSV an
/// unquoted NULL or \N (and an unquoted empty field, if <see cref="TabularOptions.EmptyAsNull"/>), as LOAD DATA reads
/// them. Any other value, the text "NULL" in a JSON string or a quoted CSV field included, is text.
/// </summary>
public abstract class TabularReader : IDisposable
{
    public abstract IReadOnlyList<string> Columns { get; }

    /// <summary>Reads the rows from the start (each call starts over). Rows have <see cref="Columns"/>.Count values.</summary>
    public abstract IEnumerable<string?[]> ReadRows();

    /// <summary>How far the last <see cref="ReadRows"/> has got, 0–1 (0 if unknown).</summary>
    public double Progress { get; protected set; }

    public virtual IReadOnlyList<string> Sheets => [];
    /// <summary>The delimiter in use (CSV).</summary>
    public virtual char Delimiter => '\0';

    public static TabularFormat Detect(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".json" or ".jsonl" or ".ndjson" => TabularFormat.Json,
        ".xlsx" or ".xlsm" => TabularFormat.Excel,
        _ => TabularFormat.Csv,
    };

    public static TabularReader Open(string path, TabularOptions options) => Detect(path) switch
    {
        TabularFormat.Json => new JsonTabularReader(path),
        TabularFormat.Excel => new ExcelTabularReader(path, options),
        _ => new CsvTabularReader(path, options),
    };

    public virtual void Dispose() => GC.SuppressFinalize(this);

    /// <summary>Column names made usable: blanks named column_N, duplicates numbered.</summary>
    protected static List<string> CleanNames(IEnumerable<string?> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        var i = 0;
        foreach (var raw in names)
        {
            i++;
            var name = (raw ?? "").Trim();
            if (name.Length == 0) name = $"column_{i}";
            var candidate = name;
            for (var n = 2; !used.Add(candidate); n++) candidate = $"{name}_{n}";
            result.Add(candidate);
        }
        return result;
    }
}

internal sealed class CsvTabularReader : TabularReader
{
    private readonly string _path;
    private readonly TabularOptions _options;
    private readonly char _delimiter;
    private readonly List<string> _columns;

    public CsvTabularReader(string path, TabularOptions options)
    {
        _path = path;
        _options = options;
        _delimiter = options.Delimiter != '\0' ? options.Delimiter : DetectDelimiter(path, options.Quote);
        var first = Records(null).FirstOrDefault() ?? [];
        _columns = options.HasHeader ? CleanNames(first.Select(f => f.Text)) : CleanNames(first.Select(_ => (string?)null));
    }

    public override IReadOnlyList<string> Columns => _columns;
    public override char Delimiter => _delimiter;

    public override IEnumerable<string?[]> ReadRows()
    {
        Progress = 0;
        var skip = _options.HasHeader;
        foreach (var rec in Records(p => Progress = p))
        {
            if (skip) { skip = false; continue; }
            if (rec.Count == 1 && rec[0] is { Text.Length: 0, Quoted: false }) continue;   // blank line
            var row = new string?[_columns.Count];
            for (var i = 0; i < row.Length && i < rec.Count; i++)
            {
                var (text, quoted) = rec[i];
                row[i] = !quoted && (_options.NullMarkers.Contains(text) || (_options.EmptyAsNull && text.Length == 0)) ? null : text;
            }
            yield return row;
        }
        Progress = 1;
    }

    /// <summary>RFC 4180 records: quoted fields may hold the delimiter, doubled quotes and line breaks.</summary>
    private IEnumerable<List<(string Text, bool Quoted)>> Records(Action<double>? progress)
    {
        using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 1 << 16);
        var length = Math.Max(1, fs.Length);
        var quote = _options.Quote;
        var field = new StringBuilder();
        var record = new List<(string Text, bool Quoted)>();
        var inQuotes = false;
        var quoted = false;
        var any = false;
        var count = 0;
        int c;
        while ((c = reader.Read()) >= 0)
        {
            any = true;
            var ch = (char)c;
            if (inQuotes)
            {
                if (ch == quote)
                {
                    if (reader.Peek() == quote) { field.Append(quote); reader.Read(); }
                    else inQuotes = false;
                }
                else field.Append(ch);
                continue;
            }
            if (ch == quote && field.Length == 0) { inQuotes = quoted = true; continue; }
            if (ch == _delimiter) { record.Add((field.ToString(), quoted)); field.Clear(); quoted = false; continue; }
            if (ch is '\r' or '\n')
            {
                if (ch == '\r' && reader.Peek() == '\n') reader.Read();
                record.Add((field.ToString(), quoted));
                field.Clear();
                quoted = false;
                yield return record;
                record = [];
                any = false;
                if (progress is not null && ++count % 1000 == 0) progress((double)fs.Position / length);
                continue;
            }
            field.Append(ch);
        }
        if (any)
        {
            record.Add((field.ToString(), quoted));
            yield return record;
        }
    }

    /// <summary>The candidate that splits the first lines into the same number (&gt;1) of fields most often.</summary>
    private static char DetectDelimiter(string path, char quote)
    {
        var lines = new List<string>();
        using (var reader = new StreamReader(path, Encoding.UTF8, true))
        {
            string? line;
            while (lines.Count < 20 && (line = reader.ReadLine()) is not null)
                if (line.Length > 0) lines.Add(line);
        }
        if (Path.GetExtension(path).Equals(".tsv", StringComparison.OrdinalIgnoreCase)) return '\t';
        var best = ',';
        var bestScore = -1;
        foreach (var cand in new[] { ',', ';', '\t', '|' })
        {
            var counts = lines.Select(l => CountOutsideQuotes(l, cand, quote)).ToList();
            if (counts.Count == 0 || counts[0] == 0) continue;
            var score = counts.Count(n => n == counts[0]) * 1000 + counts[0];
            if (score > bestScore) { bestScore = score; best = cand; }
        }
        return best;
    }

    private static int CountOutsideQuotes(string line, char delimiter, char quote)
    {
        var n = 0;
        var inQuotes = false;
        foreach (var ch in line)
        {
            if (ch == quote) inQuotes = !inQuotes;
            else if (ch == delimiter && !inQuotes) n++;
        }
        return n;
    }
}

internal sealed class JsonTabularReader : TabularReader
{
    private readonly List<JsonElement> _rows = [];
    private readonly List<string> _columns;
    private readonly JsonDocument? _document;
    private readonly List<JsonDocument> _lineDocs = [];

    /// <summary>An array of objects (or an object holding one), or JSON Lines (an object per line).</summary>
    public JsonTabularReader(string path)
    {
        var text = File.ReadAllText(path);
        try
        {
            _document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = _document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
                root = root.EnumerateObject().Select(p => p.Value).FirstOrDefault(v => v.ValueKind == JsonValueKind.Array, root);
            if (root.ValueKind == JsonValueKind.Array) _rows.AddRange(root.EnumerateArray());
            else _rows.Add(root);
        }
        catch (JsonException)
        {
            // JSON Lines
            foreach (var line in text.Split('\n'))
            {
                if (line.Trim().Length == 0) continue;
                var doc = JsonDocument.Parse(line);
                _lineDocs.Add(doc);
                _rows.Add(doc.RootElement);
            }
        }
        // every key seen, in order of first appearance
        var names = new List<string>();
        var seen = new HashSet<string>();
        foreach (var row in _rows)
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            foreach (var p in row.EnumerateObject())
                if (seen.Add(p.Name)) names.Add(p.Name);
        }
        if (names.Count == 0 && _rows.Count > 0) names.Add("value");
        _columns = names;
    }

    public override IReadOnlyList<string> Columns => _columns;

    public override IEnumerable<string?[]> ReadRows()
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            var el = _rows[i];
            var row = new string?[_columns.Count];
            if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in el.EnumerateObject())
                {
                    var at = _columns.IndexOf(p.Name);
                    if (at >= 0) row[at] = Text(p.Value);
                }
            }
            else if (row.Length > 0) row[0] = Text(el);
            Progress = (double)(i + 1) / _rows.Count;
            yield return row;
        }
    }

    private static string? Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => v.GetString(),
        JsonValueKind.True => "1",
        JsonValueKind.False => "0",
        _ => v.GetRawText(),   // numbers as written; objects and arrays as JSON
    };

    public override void Dispose()
    {
        _document?.Dispose();
        foreach (var d in _lineDocs) d.Dispose();
        base.Dispose();
    }
}

internal sealed class ExcelTabularReader : TabularReader
{
    private readonly XLWorkbook _workbook;
    private readonly IXLWorksheet _sheet;
    private readonly List<string> _columns;
    private readonly bool _hasHeader;
    private readonly int _firstRow, _lastRow, _firstCol, _lastCol;

    public ExcelTabularReader(string path, TabularOptions options)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            _workbook = new XLWorkbook(fs);
        _sheet = (options.Sheet is { } name ? _workbook.Worksheets.FirstOrDefault(w => w.Name == name) : null) ?? _workbook.Worksheet(1);
        _hasHeader = options.HasHeader;
        var used = _sheet.RangeUsed();
        if (used is null)
        {
            _columns = [];
            return;
        }
        _firstRow = used.FirstRow().RowNumber();
        _lastRow = used.LastRow().RowNumber();
        _firstCol = used.FirstColumn().ColumnNumber();
        _lastCol = used.LastColumn().ColumnNumber();
        var header = Enumerable.Range(_firstCol, _lastCol - _firstCol + 1).Select(c => _hasHeader ? Text(_sheet.Cell(_firstRow, c)) : null);
        _columns = CleanNames(header);
    }

    public override IReadOnlyList<string> Columns => _columns;
    public override IReadOnlyList<string> Sheets => [.. _workbook.Worksheets.Select(w => w.Name)];

    public override IEnumerable<string?[]> ReadRows()
    {
        if (_columns.Count == 0) yield break;
        var start = _hasHeader ? _firstRow + 1 : _firstRow;
        var total = Math.Max(1, _lastRow - start + 1);
        for (var r = start; r <= _lastRow; r++)
        {
            var row = new string?[_columns.Count];
            var any = false;
            for (var c = 0; c < row.Length; c++)
            {
                row[c] = Text(_sheet.Cell(r, _firstCol + c));
                any |= row[c] is not null;
            }
            Progress = (double)(r - start + 1) / total;
            if (any) yield return row;
        }
    }

    private static string? Text(IXLCell cell)
    {
        var v = cell.Value;
        if (v.IsBlank || v.IsError) return null;
        if (v.IsBoolean) return v.GetBoolean() ? "1" : "0";
        if (v.IsNumber) return v.GetNumber().ToString("R", CultureInfo.InvariantCulture);
        if (v.IsDateTime)
        {
            var d = v.GetDateTime();
            return d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        if (v.IsTimeSpan) return Sql.SqlQuote.FormatTime(v.GetTimeSpan());
        return v.GetText();
    }

    public override void Dispose()
    {
        _workbook.Dispose();
        base.Dispose();
    }
}
