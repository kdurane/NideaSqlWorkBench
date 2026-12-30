using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Core.Text;
using MySqlConnector;

namespace NideaSqlWorkbench.Core.Transfer;

public sealed class RestoreOptions
{
    /// <summary>The dump files to load, in order (one file, or a dump folder's files).</summary>
    public required IReadOnlyList<string> Files { get; init; }
    /// <summary>Schema to load into when the dump doesn't say (and, if <see cref="ForceTargetSchema"/>, instead of what it says).</summary>
    public string? TargetSchema { get; init; }
    public bool ForceTargetSchema { get; init; }
    public bool ContinueOnError { get; init; }
    /// <summary>The server's name for the files' charset when they don't say (no SET NAMES in them); null: utf8mb4.</summary>
    public string? FileCharset { get; init; }
}

public sealed record RestoreProgress(string File, long BytesRead, long TotalBytes, long Statements, int Errors, string? LastError);

/// <summary>
/// Loads SQL dumps (ours, mysqldump's, Workbench's; plain or .gz) on its own connection, streaming the file and
/// sending small statements in batches to cut round trips. DELIMITER blocks (routines, triggers) are honoured.
/// With <see cref="RestoreOptions.ContinueOnError"/> statements go one at a time: after an error inside a batch the
/// server skips the rest of it, and nothing says how far it got.
/// </summary>
public sealed partial class DumpRestorer(DbEndpoint endpoint)
{
    private const int BatchBytes = 2 * 1024 * 1024;
    private const int SmallStatement = 64 * 1024;

    public async Task<RestoreProgress> RestoreAsync(RestoreOptions options, IProgress<RestoreProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        await endpoint.PrepareAsync(ct);
        var cs = endpoint.Build("");
        cs.AllowLoadLocalInfile = false;
        await using var conn = new MySqlConnection(cs.ConnectionString);
        await conn.OpenAsync(ct);
        await Exec(conn, "SET SESSION net_read_timeout = 600, SESSION net_write_timeout = 600", ct);
        if (options.TargetSchema is { Length: > 0 } target)
        {
            await Exec(conn, $"CREATE DATABASE IF NOT EXISTS {SqlQuote.Identifier(target)}", ct);
            await Exec(conn, $"USE {SqlQuote.Identifier(target)}", ct);
        }

        var total = options.Files.Sum(f => new FileInfo(f).Length);
        long done = 0, statements = 0;
        var errors = 0;
        string? lastError = null;

        // what the dump's bytes are in: follows its SET NAMES / character_set_client (a dump switches it per routine)
        var charset = "utf8mb4";
        async Task ReadCharset() => charset = await Scalar(conn, "SELECT @@SESSION.character_set_client", ct) ?? charset;

        foreach (var file in options.Files)
        {
            await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
            var counter = new CountingStream(fs);
            Stream s = IsGzip(file) ? new GZipStream(counter, CompressionMode.Decompress) : counter;
            using var reader = OpenReader(s);
            await Exec(conn, "SET NAMES " + (options.FileCharset is { Length: > 0 } fc ? fc : "utf8mb4"), ct);
            await ReadCharset();

            var batch = new StringBuilder();
            var batchCount = 0;
            var batchLine = 0;
            var batchAsUtf8 = false;   // decoded text in it, while the dump has set another client charset
            var lastReport = 0L;

            async Task Flush()
            {
                if (batch.Length == 0) return;
                try
                {
                    if (batchAsUtf8) await Exec(conn, "SET character_set_client = utf8mb4", ct);
                    await Exec(conn, batch.ToString(), ct);
                }
                catch (MySqlException e)
                {
                    errors++;
                    lastError = batchCount == 1
                        ? $"{Path.GetFileName(file)} line {batchLine}: {e.Message}"
                        : $"{Path.GetFileName(file)}, statements from line {batchLine}: {e.Message}";
                    log?.Invoke(lastError);
                    if (!options.ContinueOnError) throw new RestoreException(lastError, e);
                }
                finally
                {
                    if (batchAsUtf8) await Exec(conn, "SET character_set_client = " + charset, CancellationToken.None);
                    batchAsUtf8 = false;
                }
                statements += batchCount;
                batch.Clear();
                batchCount = 0;
            }

            foreach (var st in SqlScript.ReadStatements(reader))
            {
                ct.ThrowIfCancellationRequested();
                string text;
                try { text = DumpText.Decode(st.Text, charset); }
                catch (InvalidDataException e)
                {
                    await Flush();
                    errors++;
                    lastError = $"{Path.GetFileName(file)} line {st.Line}: {e.Message}";
                    log?.Invoke(lastError);
                    if (!options.ContinueOnError) throw new RestoreException(lastError, e);
                    continue;
                }
                if (options.ForceTargetSchema && IsSchemaStatement(text)) continue;
                // a schema-qualified trigger would go back into the dump's schema, not the one being loaded into
                if (options.ForceTargetSchema && options.TargetSchema is { Length: > 0 } loadInto && text.Contains("TRIGGER", StringComparison.OrdinalIgnoreCase))
                    text = SqlNames.RetargetTrigger(text, loadInto);

                // a statement with a ';' inside (routine bodies) can't share a batch: the server would split it
                var setsCharset = SetsCharset(text);
                var asUtf8 = !DumpText.IsUtf8(charset) && !System.Text.Ascii.IsValid(text);
                var alone = options.ContinueOnError || text.Length >= SmallStatement || text.Contains(';') || setsCharset || asUtf8;
                if (alone || batch.Length + text.Length > BatchBytes) await Flush();
                if (batch.Length == 0) batchLine = st.Line;
                batch.Append(text).Append("\n;\n");   // on its own line: a routine may end in a "-- comment"
                batchCount++;
                batchAsUtf8 = asUtf8;
                if (alone) await Flush();
                if (setsCharset) await ReadCharset();

                if (Environment.TickCount64 - lastReport > 200)
                {
                    progress?.Report(new RestoreProgress(file, done + counter.Count, total, statements, errors, lastError));
                    lastReport = Environment.TickCount64;
                }
            }
            await Flush();
            done += new FileInfo(file).Length;
            progress?.Report(new RestoreProgress(file, done, total, statements, errors, lastError));
        }
        return new RestoreProgress("", done, total, statements, errors, lastError);
    }

    /// <summary>The file's bytes undecoded; UTF-16 (a dump redirected by PowerShell) is turned into UTF-8 first.</summary>
    private static TextReader OpenReader(Stream s)
    {
        var start = new byte[3];
        var n = s.ReadAtLeast(start, 3, throwOnEndOfStream: false);
        var encoding = TextFile.Detect(start.AsSpan(0, n));
        Stream whole = new PrefixedStream(encoding is { Bom: true, Name: "utf-8" } ? [] : start[..n], s);
        if (encoding is { Bom: true } e && e.Name != "utf-8")
        {
            var from = Encoding.GetEncoding(e.Name);
            whole.ReadExactly(new byte[from.GetPreamble().Length]);
            whole = Encoding.CreateTranscodingStream(whole, from, new UTF8Encoding(false));
        }
        return new RawByteReader(whole);
    }

    /// <summary>A SET that changes the charset the server reads statements in.</summary>
    internal static bool SetsCharset(string sql)
    {
        if (sql.Length > 2000 || !sql.Contains("SET", StringComparison.OrdinalIgnoreCase)) return false;
        return CharsetSet().IsMatch(sql);
    }

    [GeneratedRegex(@"^\s*(?:/\*M?!\d*\s*)?SET\b.*?(?:\bNAMES\b|\bCHARACTER\s+SET\b|\bCHARSET\b|(?<!@)(?:@@(?:SESSION\.)?)?\bcharacter_set_client\s*:?=)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CharsetSet();

    private static async Task<string?> Scalar(MySqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        // after SET NAMES binary the server labels everything it sends as bytes
        return await cmd.ExecuteScalarAsync(ct) is var v && v is byte[] bytes ? Encoding.ASCII.GetString(bytes) : v?.ToString();
    }

    /// <summary>Gzip by its magic bytes, not the name (a compressed dump may have been saved as .sql).</summary>
    public static bool IsGzip(string file)
    {
        using var fs = File.OpenRead(file);
        return fs.ReadByte() == 0x1f && fs.ReadByte() == 0x8b;
    }

    /// <summary>
    /// USE and CREATE / DROP / ALTER DATABASE: left out with a forced target schema, as they act on the schema the dump
    /// came from (mysqldump --add-drop-database would drop the original). Usually in a version comment
    /// (/*!40000 DROP DATABASE ...*/), which the server runs, so what's inside counts.
    /// </summary>
    internal static bool IsSchemaStatement(string sql)
    {
        var head = VersionComment().Replace(sql.Length > 1024 ? sql[..1024] : sql, " ");
        var words = SqlLexer.Tokenize(head).Where(t => t.Kind == SqlTokenKind.Word).Take(4).Select(t => t.Text(head).ToUpperInvariant()).ToList();
        if (words.Count == 0) return false;
        if (words[0] == "USE") return true;
        if (words[0] is not ("CREATE" or "DROP" or "ALTER")) return false;
        var kind = words.Count > 3 && words[1] == "OR" && words[2] == "REPLACE" ? 3 : 1;
        return words.Count > kind && words[kind] is "DATABASE" or "SCHEMA";
    }

    [GeneratedRegex(@"/\*M?!\d*")]
    private static partial Regex VersionComment();

    private static async Task Exec(MySqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new MySqlCommand(sql, conn) { CommandTimeout = 0 };
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.NextResultAsync(ct)) { }
    }
}

public sealed class RestoreException(string message, Exception inner) : Exception(message, inner);


/// <summary>A few bytes already read, then the rest of the stream.</summary>
internal sealed class PrefixedStream(byte[] prefix, Stream rest) : Stream
{
    private int _pos;

    public override int Read(Span<byte> buffer)
    {
        if (_pos == prefix.Length) return rest.Read(buffer);
        var n = Math.Min(buffer.Length, prefix.Length - _pos);
        prefix.AsSpan(_pos, n).CopyTo(buffer);
        _pos += n;
        return n;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) rest.Dispose();
        base.Dispose(disposing);
    }
}
