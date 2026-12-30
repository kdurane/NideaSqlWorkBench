using System.Globalization;
using System.Text;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Core.Text;

namespace NideaSqlWorkbench.Core.Transfer;

/// <summary>
/// Reads bytes as characters without decoding them: ASCII as itself, any other byte as a private-use character. A dump
/// can hold several charsets and raw BLOB bytes, so what a byte means is only known per statement (<see cref="DumpText"/>).
/// </summary>
internal sealed class RawByteReader(Stream stream) : TextReader
{
    internal const char Base = '\uE000';
    private readonly byte[] _buffer = new byte[1 << 16];
    private int _pos, _length;

    internal static bool IsRaw(char c) => c is >= '\uE080' and <= '\uE0FF';

    public override int Peek()
    {
        if (_pos == _length)
        {
            _length = stream.Read(_buffer);
            _pos = 0;
            if (_length == 0) return -1;
        }
        var b = _buffer[_pos];
        return b < 0x80 ? b : Base + b;
    }

    public override int Read()
    {
        var c = Peek();
        if (c >= 0) _pos++;
        return c;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) stream.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Turns a statement read as raw bytes into text that stores exactly those bytes when sent as UTF-8 (all the driver can
/// send). Text is decoded with the charset the dump has set; string literals that text can't carry (BLOBs dumped as
/// _binary '…', values in another charset) become hex literals with a charset introducer.
/// </summary>
internal static class DumpText
{
    // a trailing byte of these can be '\' or a quote: strings can't be told apart byte by byte
    private static readonly HashSet<string> Unsafe = new(["sjis", "cp932", "gbk", "gb18030", "big5"], StringComparer.OrdinalIgnoreCase);

    public static bool IsUtf8(string charset) => charset.StartsWith("utf8", StringComparison.OrdinalIgnoreCase);

    /// <summary>The statement as text. Throws <see cref="InvalidDataException"/> when it can't be carried over exactly.</summary>
    public static string Decode(string raw, string charset)
    {
        if (!raw.Any(RawByteReader.IsRaw)) return raw;
        if (Unsafe.Contains(charset))
            throw new InvalidDataException($"This dump holds text in {charset}, which can't be loaded reliably. Make the dump again with --default-character-set=utf8mb4.");
        var encoding = EncodingOf(charset);
        // the same bytes go over the wire: nothing to convert
        if (IsUtf8(charset) && TryDecode(raw, encoding) is { } whole) return whole;
        var sb = new StringBuilder(raw.Length * 2);
        var insert = new SqlStatement(raw, 0, raw.Length, 1).Verb is "INSERT" or "REPLACE";
        Append(sb, raw, charset, encoding, insert);
        return sb.ToString();
    }

    private static void Append(StringBuilder sb, string raw, string charset, Encoding? encoding, bool insert)
    {
        var introduced = false;   // just after _binary, _latin1...
        foreach (var t in SqlLexer.Tokenize(raw))
        {
            var text = t.Text(raw);
            if (t.Kind == SqlTokenKind.VersionComment && text.EndsWith("*/", StringComparison.Ordinal))
            {
                var start = text[2] == 'M' ? 4 : 3;
                while (start < text.Length && char.IsAsciiDigit(text[start])) start++;
                sb.Append(text, 0, start);
                Append(sb, text[start..^2], charset, encoding, insert);
                sb.Append("*/");
            }
            else if (!text.Any(RawByteReader.IsRaw)) sb.Append(text);
            else if (t.Kind == SqlTokenKind.String && text.Length > 1 && text[0] is '\'' or '"' && text[^1] == text[0])
            {
                if (introduced) sb.Append(Hex(text));   // its bytes as they are, whatever the client charset
                else if (insert && !IsUtf8(charset)) sb.Append(' ').Append('_').Append(charset).Append(' ').Append(Hex(text));
                else if (TryDecode(text, encoding) is { } s) sb.Append(s);
                else sb.Append(" _binary ").Append(Hex(text));   // BLOB bytes from a dump that didn't mark them
            }
            else if (t.Kind is SqlTokenKind.LineComment or SqlTokenKind.BlockComment)
                sb.Append(TryDecode(text, encoding) ?? new string([.. text.Select(c => RawByteReader.IsRaw(c) ? '?' : c)]));
            else
                sb.Append(TryDecode(text, encoding) ?? throw new InvalidDataException(
                    $"A name in the dump isn't valid {charset}. If the file is in another character set, choose it before importing."));
            if (!t.IsTrivia) introduced = t.Kind == SqlTokenKind.Word && text.Length > 1 && text[0] == '_';
        }
    }

    private static string? TryDecode(string raw, Encoding? encoding)
    {
        if (encoding is null) return null;
        try { return encoding.GetString(Bytes(raw)); }
        catch (DecoderFallbackException) { return null; }
    }

    private static byte[] Bytes(string raw)
    {
        var bytes = new byte[raw.Length];
        for (var i = 0; i < raw.Length; i++) bytes[i] = (byte)raw[i];   // private-use E0xx: the low byte is the byte
        return bytes;
    }

    /// <summary>A quoted literal's value (escapes undone, as the server would) as 0x….</summary>
    private static string Hex(string literal)
    {
        var quote = literal[0];
        var value = new List<byte>(literal.Length);
        for (var i = 1; i < literal.Length - 1; i++)
        {
            var c = literal[i];
            if (c == quote) i++;   // doubled
            else if (c == '\\' && i + 1 < literal.Length - 1)
            {
                c = literal[++i];
                if (c is '%' or '_') value.Add((byte)'\\');
                c = c switch { '0' => '\0', 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'Z' => '\x1a', _ => c };
            }
            value.Add((byte)c);
        }
        return "0x" + Convert.ToHexString([.. value]);
    }

    private static Encoding? EncodingOf(string charset)
    {
        var name = charset.ToLowerInvariant() switch
        {
            "utf8" or "utf8mb3" or "utf8mb4" => "utf-8",
            "latin1" => "windows-1252",
            "latin2" => "iso-8859-2",
            "latin5" => "iso-8859-9",
            "latin7" => "iso-8859-13",
            "greek" => "iso-8859-7",
            "hebrew" => "iso-8859-8",
            "koi8r" => "koi8-r",
            "koi8u" => "koi8-u",
            "ujis" or "eucjpms" => "euc-jp",
            "euckr" => "euc-kr",
            "gb2312" => "gb2312",
            "macroman" => "macintosh",
            var c when c.StartsWith("cp125", StringComparison.Ordinal) => "windows-" + c[2..],
            var c when c.StartsWith("cp8", StringComparison.Ordinal) && int.TryParse(c[2..], CultureInfo.InvariantCulture, out _) => c == "cp850" ? "ibm850" : c,
            _ => null,   // binary, ascii...: bytes only
        };
        return name is null ? null : new FileEncoding(name, false).Strict();
    }
}
