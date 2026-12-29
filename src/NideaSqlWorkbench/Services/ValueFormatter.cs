using System.Globalization;
using NideaSqlWorkbench.Core.Sql;
using MySqlConnector;

namespace NideaSqlWorkbench.Services;

/// <summary>How values read from the server are shown as text (grid cells, copy, exports).</summary>
public static class ValueFormatter
{
    public static string Format(object? value) => value switch
    {
        null => "NULL",
        string s => s,
        byte[] b => ShowsContent(b) ? "0x" + Convert.ToHexString(b) : $"BLOB {FormatSize(b.Length)}",
        DateTime d => d.TimeOfDay == TimeSpan.Zero && d.Kind == DateTimeKind.Unspecified
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == "0001-01-01" ? "0000-00-00" : SqlQuote.FormatDateTime(d)
            : SqlQuote.FormatDateTime(d),
        MySqlDateTime md => SqlQuote.FormatDateTime(md),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeSpan t => SqlQuote.FormatTime(t),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        bool b => b ? "1" : "0",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    /// <summary>Whether <see cref="Format"/> gives the bytes themselves (hex), not just their size.</summary>
    public static bool ShowsContent(byte[] b) => b.Length is > 0 and <= 32;

    /// <summary>The full value as text for viewers and exports (blobs as text when they're valid UTF-8, else hex).</summary>
    public static string FormatFull(object? value)
    {
        if (value is byte[] b)
        {
            try { return new System.Text.UTF8Encoding(false, true).GetString(b); }
            catch (System.Text.DecoderFallbackException) { return "0x" + Convert.ToHexString(b); }
        }
        return Format(value);
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0.#} MiB",
        _ => $"{bytes / 1073741824.0:0.##} GiB",
    };

    public static string FormatDuration(TimeSpan t) =>
        t.TotalSeconds < 1 ? $"{t.TotalSeconds:0.000} sec" : t.TotalMinutes < 1 ? $"{t.TotalSeconds:0.00} sec" : t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
}
