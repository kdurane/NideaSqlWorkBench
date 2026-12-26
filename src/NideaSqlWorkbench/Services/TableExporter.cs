using MySqlConnector;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Services;

/// <summary>Table Data Export: a whole table streamed from the server straight into a file (no grid in between).</summary>
public static class TableExporter
{
    /// <summary>Writes every row of the table to <paramref name="path"/> (format from the extension); returns the row count.</summary>
    public static Task<long> ExportAsync(ServerConnection conn, string schema, string table, string path, CancellationToken ct) =>
        Task.Run(() =>
        {
            conn.Endpoint.PrepareAsync(ct).GetAwaiter().GetResult();
            var cs = conn.Endpoint.Build(schema);
            cs.AllowZeroDateTime = true;
            cs.ConvertZeroDateTime = false;
            using var c = new MySqlConnection(cs.ConnectionString);
            c.Open();
            using var cmd = new MySqlCommand($"SELECT * FROM {SqlQuote.Qualified(schema, table)}", c) { CommandTimeout = 0 };
            using var reg = ct.Register(() => { try { cmd.Cancel(); } catch (Exception) { /* already finished */ } });
            using var r = cmd.ExecuteReader();
            var headers = Enumerable.Range(0, r.FieldCount).Select(r.GetName).ToList();
            return ResultExporter.Export(new ExportData(headers, Rows(r, ct), table), path);
        }, ct);

    private static IEnumerable<object?[]> Rows(MySqlDataReader r, CancellationToken ct)
    {
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            var row = new object?[r.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                try { row[i] = r.IsDBNull(i) ? null : r.GetValue(i); }
                catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { row[i] = r.GetString(i); }
            }
            yield return row;
        }
    }
}
