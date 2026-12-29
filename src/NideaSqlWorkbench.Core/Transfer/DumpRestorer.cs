using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;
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

        foreach (var file in options.Files)
        {
            await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
            var counter = new CountingStream(fs);
            Stream s = IsGzip(file) ? new GZipStream(counter, CompressionMode.Decompress) : counter;
            using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 1 << 16);

            var batch = new StringBuilder();
            var batchCount = 0;
            var batchLine = 0;
            var lastReport = 0L;

            async Task Flush()
            {
                if (batch.Length == 0) return;
                try
                {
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
                statements += batchCount;
                batch.Clear();
                batchCount = 0;
            }

            foreach (var st in SqlScript.ReadStatements(reader))
            {
                ct.ThrowIfCancellationRequested();
                var text = st.Text;
                if (options.ForceTargetSchema && IsSchemaStatement(st.Text)) continue;
                // a schema-qualified trigger would go back into the dump's schema, not the one being loaded into
                if (options.ForceTargetSchema && options.TargetSchema is { Length: > 0 } loadInto && text.Contains("TRIGGER", StringComparison.OrdinalIgnoreCase))
                    text = SqlNames.RetargetTrigger(text, loadInto);

                // a statement with a ';' inside (routine bodies) can't share a batch: the server would split it
                var alone = options.ContinueOnError || text.Length >= SmallStatement || text.Contains(';');
                if (alone || batch.Length + text.Length > BatchBytes) await Flush();
                if (batch.Length == 0) batchLine = st.Line;
                batch.Append(text).Append("\n;\n");   // on its own line: a routine may end in a "-- comment"
                batchCount++;
                if (alone) await Flush();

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
