using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Transfer;

public sealed record SchemaCopyOptions(string Schema, string TargetSchema)
{
    /// <summary>Tables and views to copy (empty: all).</summary>
    public IReadOnlyList<string> Tables { get; init; } = [];
    public bool IncludeData { get; init; } = true;
    /// <summary>Procedures, functions and events.</summary>
    public bool IncludeRoutines { get; init; } = true;
    public bool StripDefiners { get; init; } = true;
    /// <summary>Replace tables of the same name in the target. Off: the copy stops at the first one.</summary>
    public bool Replace { get; init; }
}

/// <summary>
/// Copies a schema to another name or another server, by the same dump and restore code as Data Export and Import: a
/// temporary dump only this user can read, deleted afterwards.
/// </summary>
public static class SchemaCopier
{
    /// <returns>What isn't in the copy (the account couldn't read it).</returns>
    public static async Task<IReadOnlyList<string>> CopyAsync(DbEndpoint from, DbEndpoint to, SchemaCopyOptions o, Action<string, double> progress, CancellationToken ct)
    {
        await using (var target = to.NewSession())
        {
            await target.OpenAsync(ct);
            // the target's character set as the source's: what new tables made there later get
            await using var source = from.NewSession();
            await source.OpenAsync(ct);
            var defaults = await source.QueryAsync("SELECT DEFAULT_CHARACTER_SET_NAME, DEFAULT_COLLATION_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @s", ct, ("@s", o.Schema));
            if (defaults.Count == 0) throw new InvalidOperationException($"There's no schema {o.Schema} on the source.");
            if (await target.ScalarAsync("SELECT 1 FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @s", ct, ("@s", o.TargetSchema)) is null)
                await target.ExecuteAsync($"CREATE DATABASE {SqlQuote.Identifier(o.TargetSchema)} CHARACTER SET {defaults[0][0]} COLLATE {defaults[0][1]}", ct);
        }
        var folder = Directory.CreateTempSubdirectory("nsw-copy-");   // only this user can open it
        try
        {
            var file = Path.Combine(folder.FullName, "copy.sql.gz");
            var dump = new DumpOptions
            {
                Objects = new() { [o.Schema] = [.. o.Tables] }, IncludeData = o.IncludeData, IncludeCreateSchema = false,
                IncludeRoutines = o.IncludeRoutines, IncludeEvents = o.IncludeRoutines, StripDefiners = o.StripDefiners,
                AddDropStatements = o.Replace, Compress = true, OutputPath = file,
            };
            var missing = await new DumpWriter(from).WriteAsync(dump, new Direct<DumpProgress>(p =>
                progress($"Reading {p.Schema}.{p.Object} · {p.Rows:N0} rows", p.TotalRowsEstimate > 0 ? Math.Min(50, 50.0 * p.Rows / p.TotalRowsEstimate) : 50.0 * p.ObjectIndex / Math.Max(1, p.ObjectCount))), ct);
            await new DumpRestorer(to).RestoreAsync(new RestoreOptions { Files = [file], TargetSchema = o.TargetSchema, ForceTargetSchema = true },
                new Direct<RestoreProgress>(p => progress($"Writing to {o.TargetSchema} · {p.Statements:N0} statements", 50 + 50.0 * p.BytesRead / Math.Max(1, p.TotalBytes))), null, ct);
            return missing;
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class Direct<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
