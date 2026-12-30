using MySqlConnector;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Db;

public enum SearchMode { Contains, Equals, Like, RegExp }

public sealed record DataSearchOptions(string Text, SearchMode Mode, IReadOnlyList<TableInfo> Tables)
{
    /// <summary>Numbers and dates too (as text), not only text columns.</summary>
    public bool AllTypes { get; init; }
    public int RowsPerTable { get; init; } = 100;
    public int MaxRows { get; init; } = 10_000;
}

/// <summary>A match: the row (<see cref="Where"/> finds it again; empty if its table has no key) and the column it's in.</summary>
public sealed record SearchHit(string Schema, string Table, string Where, string Column, string Value)
{
    public string Sql => $"SELECT * FROM {SqlQuote.Qualified(Schema, Table)}" + (Where.Length > 0 ? $"\nWHERE {Where}" : "") + ";\n";
}

public sealed record SearchProgress(int Table, int Tables, string Name, int Hits);

/// <summary>Looks for a value in the rows of many tables (Search Table Data). Only reads: its session refuses anything else.</summary>
public sealed class DataSearch(DbEndpoint endpoint)
{
    /// <returns>Tables that couldn't be searched, and why.</returns>
    public async Task<List<string>> RunAsync(DataSearchOptions o, Action<SearchHit> found, Action<SearchProgress>? progress, CancellationToken ct)
    {
        await using var session = endpoint.NewSession();
        await session.OpenAsync(ct);
        await session.ExecuteAsync("SET SESSION TRANSACTION READ ONLY", ct);
        using var stop = ct.Register(() => _ = session.KillQueryAsync());
        var problems = new List<string>();
        var rows = 0;
        var hits = 0;
        for (var i = 0; i < o.Tables.Count && rows < o.MaxRows; i++)
        {
            ct.ThrowIfCancellationRequested();
            var t = o.Tables[i];
            progress?.Invoke(new(i, o.Tables.Count, $"{t.Schema}.{t.Name}", hits));
            var columns = t.Columns.Where(c => Searched(c, o.AllTypes)).ToList();
            if (columns.Count == 0) continue;
            try
            {
                var key = await session.GetTableKeyAsync(t.Schema, t.Name, ct);
                var result = await session.QueryTableAsync(Query(t, columns, key, o, Math.Min(o.RowsPerTable, o.MaxRows - rows)), ct);
                ct.ThrowIfCancellationRequested();
                if (result.Error is not null) { problems.Add($"{t.Schema}.{t.Name}: {result.Error}"); continue; }
                foreach (var r in result.Rows)
                {
                    rows++;
                    var where = string.Join(" AND ", key.Select((k, n) => $"{SqlQuote.Identifier(k)} = {SqlQuote.Literal(r[n])}"));
                    for (var c = 0; c < columns.Count; c++)
                    {
                        if (r[key.Count + c * 2] is not { } match || Convert.ToInt64(match) == 0) continue;
                        hits++;
                        found(new(t.Schema, t.Name, where, columns[c].Name, r[key.Count + c * 2 + 1]?.ToString() ?? ""));
                    }
                }
            }
            catch (MySqlException e) when (!ct.IsCancellationRequested) { problems.Add($"{t.Schema}.{t.Name}: {e.Message}"); }
            catch (MySqlException) { throw new OperationCanceledException(ct); }
        }
        progress?.Invoke(new(o.Tables.Count, o.Tables.Count, "", hits));
        return problems;
    }

    private static bool Searched(ColumnInfo c, bool all) => c.DataType.ToLowerInvariant() switch
    {
        "char" or "varchar" or "tinytext" or "text" or "mediumtext" or "longtext" or "enum" or "set" or "json" or "uuid" or "inet4" or "inet6" => true,
        "geometry" or "point" or "linestring" or "polygon" or "multipoint" or "multilinestring" or "multipolygon" or "geometrycollection" or "vector" => false,
        _ => all,
    };

    private static string Query(TableInfo t, List<ColumnInfo> columns, IReadOnlyList<string> key, DataSearchOptions o, int limit)
    {
        // every value compared as utf8mb4 text: numbers and dates as they're shown, and no mix of collations
        string Text(ColumnInfo c) => $"CONVERT({SqlQuote.Identifier(c.Name)} USING utf8mb4)";
        var wanted = $"CONVERT({SqlQuote.Literal(o.Mode == SearchMode.Contains ? "%" + o.Text.Replace("|", "||").Replace("%", "|%").Replace("_", "|_") + "%" : o.Text)} USING utf8mb4)";
        string Match(ColumnInfo c) => o.Mode switch
        {
            SearchMode.Contains => $"{Text(c)} LIKE {wanted} ESCAPE '|'",
            SearchMode.Equals => $"{Text(c)} = {wanted}",
            SearchMode.Like => $"{Text(c)} LIKE {wanted}",
            _ => $"{Text(c)} REGEXP {wanted}",
        };
        var select = key.Select(SqlQuote.Identifier).Concat(columns.SelectMany(c => new[] { Match(c), $"LEFT({Text(c)}, 300)" }));
        return $"SELECT {string.Join(", ", select)} FROM {SqlQuote.Qualified(t.Schema, t.Name)} WHERE {string.Join(" OR ", columns.Select(Match))} LIMIT {limit}";
    }
}
