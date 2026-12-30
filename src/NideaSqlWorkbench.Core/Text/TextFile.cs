using System.Text;

namespace NideaSqlWorkbench.Core.Text;

/// <summary>How a text file is encoded, so it's written back the way it was read.</summary>
public sealed record FileEncoding(string Name, bool Bom)
{
    public static readonly FileEncoding Utf8 = new("utf-8", false);

    static FileEncoding() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The encodings offered for a file that isn't Unicode (its bytes can't say which it is).</summary>
    public static IReadOnlyList<(string Name, string Label)> Choices { get; } =
    [
        ("windows-1252", "Western European (Windows-1252 / Latin-1)"), ("windows-1250", "Central European (Windows-1250)"),
        ("iso-8859-2", "Central European (ISO 8859-2)"), ("windows-1251", "Cyrillic (Windows-1251)"), ("koi8-r", "Cyrillic (KOI8-R)"),
        ("windows-1253", "Greek (Windows-1253)"), ("windows-1254", "Turkish (Windows-1254)"), ("windows-1255", "Hebrew (Windows-1255)"),
        ("windows-1256", "Arabic (Windows-1256)"), ("windows-1257", "Baltic (Windows-1257)"), ("ibm850", "DOS Western (CP850)"),
        ("shift_jis", "Japanese (Shift-JIS)"), ("euc-jp", "Japanese (EUC-JP)"), ("gb18030", "Chinese (GB18030 / GBK)"),
        ("big5", "Chinese (Big5)"), ("euc-kr", "Korean (EUC-KR)"),
    ];

    /// <summary>The encoding, throwing on anything it can't represent instead of writing '?' or U+FFFD.</summary>
    public Encoding Strict() => Encoding.GetEncoding(Name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    public bool CanEncode(string text)
    {
        try { Strict().GetByteCount(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    public string DisplayName => Name.ToUpperInvariant() + (Bom && Name == "utf-8" ? " with BOM" : "");
}

/// <summary>Reading and writing text files without damaging what isn't UTF-8.</summary>
public static class TextFile
{
    /// <summary>The encoding a file says or shows it has: a byte order mark, or bytes that are valid UTF-8; null if neither.</summary>
    public static FileEncoding? Detect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return new FileEncoding("utf-8", true);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0, 0])) return new FileEncoding("utf-32", true);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return new FileEncoding("utf-16", true);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return new FileEncoding("utf-16BE", true);
        return System.Text.Unicode.Utf8.IsValid(bytes) ? FileEncoding.Utf8 : null;
    }

    public static string Decode(byte[] bytes, FileEncoding encoding)
    {
        var e = Encoding.GetEncoding(encoding.Name);
        var skip = encoding.Bom ? e.GetPreamble().Length : 0;
        return e.GetString(bytes, skip, bytes.Length - skip);
    }

    /// <summary>Writes a file whole or not at all: the earlier one stays if the disk fills up or the text can't be encoded.</summary>
    public static void Write(string path, string text, FileEncoding encoding)
    {
        var bytes = encoding.Strict().GetBytes(text);
        // a link keeps pointing at its file: that's what is replaced
        var target = File.Exists(path) ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path : path;
        var tmp = target + ".partial";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                if (encoding.Bom) fs.Write(Encoding.GetEncoding(encoding.Name).GetPreamble());
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            if (!OperatingSystem.IsWindows() && File.Exists(target)) File.SetUnixFileMode(tmp, File.GetUnixFileMode(target));
            File.Move(tmp, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }
}
