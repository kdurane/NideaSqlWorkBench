using System.Collections.ObjectModel;
using System.Text.Json;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>A step of a query plan, from MariaDB's EXPLAIN FORMAT=JSON: what it does, to which table, how costly.</summary>
public sealed class PlanNode
{
    public string Operation { get; init; } = "";
    public string? Table { get; init; }
    public string AccessType { get; init; } = "";
    public string? Key { get; init; }
    public double? Rows { get; init; }
    public double? Filtered { get; init; }
    public string? Condition { get; init; }
    public string? Extra { get; init; }
    public List<PlanNode> Children { get; } = [];

    /// <summary>full scans in red, index lookups in green, the rest in between.</summary>
    public string Severity => AccessType switch
    {
        "ALL" => "bad",
        "index" or "range" or "index_merge" => "medium",
        "" => "none",
        _ => "good",
    };

    public string RowsText => Rows is { } r ? $"{r:N0} rows" : "";
    public string Title => Table is null ? Operation : $"{Table}";
    public string Subtitle => string.Join(" · ", new[] { AccessType.Length > 0 ? AccessType switch
    {
        "ALL" => "Full Table Scan",
        "index" => "Full Index Scan",
        "range" => "Index Range Scan",
        "ref" => "Non-Unique Key Lookup",
        "eq_ref" => "Unique Key Lookup",
        "const" or "system" => "Single Row (constant)",
        "ref_or_null" => "Key Lookup + NULL",
        "index_merge" => "Index Merge",
        "fulltext" => "Fulltext Index Search",
        _ => AccessType,
    } : null, Key is null ? null : $"key: {Key}", RowsText.Length > 0 ? RowsText : null }.Where(s => s is not null));
}

/// <summary>The Execution Plan tab: the visual plan (as nested boxes, worst steps highlighted) and the EXPLAIN table.</summary>
public sealed class ExplainViewModel : WorkbenchDocument
{
    private readonly ServerConnection _connection;

    public ExplainViewModel(ServerConnection connection, string sql, string json, QueryResult table)
    {
        _connection = connection;
        Title = "Execution Plan";
        CanClose = true;
        Sql = sql;
        Json = json;
        Table = new ResultSetViewModel(table, 1, null, _ => Task.CompletedTask);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("query_block", out var qb))
                Roots.Add(Parse("Query", qb));
        }
        catch (JsonException) { }
        Cost = Roots.Count > 0 ? "" : "The plan couldn't be read; see the table below.";
    }

    public override ServerConnection Connection => _connection;
    public string Sql { get; }
    public string Json { get; }
    public string Cost { get; }
    public ResultSetViewModel Table { get; }
    public ObservableCollection<PlanNode> Roots { get; } = [];

    private static PlanNode Parse(string operation, JsonElement e)
    {
        string? Str(JsonElement x, string name) => x.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString() : null;
        double? Num(JsonElement x, string name) => x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("table", out var t) && t.ValueKind == JsonValueKind.Object)
        {
            var node = new PlanNode
            {
                Operation = "Table",
                Table = Str(t, "table_name"),
                AccessType = Str(t, "access_type") ?? "",
                Key = Str(t, "key"),
                Rows = Num(t, "rows") ?? Num(t, "r_rows"),
                Filtered = Num(t, "filtered"),
                Condition = Str(t, "attached_condition"),
            };
            AddChildren(node, t);
            return node;
        }
        var n = new PlanNode
        {
            Operation = operation,
            Extra = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("select_id", out var id) ? $"select #{id}" : null,
        };
        AddChildren(n, e);
        return n;
    }

    private static void AddChildren(PlanNode node, JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray()) AddChildren(node, item);
            return;
        }
        if (e.ValueKind != JsonValueKind.Object) return;
        foreach (var p in e.EnumerateObject())
        {
            switch (p.Name)
            {
                case "table":
                    if (p.Value.ValueKind == JsonValueKind.Object && node.Operation != "Table") node.Children.Add(Parse("Table", e));
                    break;
                case "nested_loop":
                    var loop = new PlanNode { Operation = "Nested Loop" };
                    AddChildren(loop, p.Value);
                    node.Children.Add(loop);
                    break;
                case "query_block":
                    node.Children.Add(Parse("Query Block", p.Value));
                    break;
                case "filesort" or "temporary_table" or "duplicates_removal" or "read_sorted_file" or "window_functions_computation":
                    var op = new PlanNode
                    {
                        Operation = p.Name switch
                        {
                            "filesort" => "Sort (filesort)",
                            "temporary_table" => "Temporary Table",
                            "duplicates_removal" => "Remove Duplicates",
                            "read_sorted_file" => "Read Sorted",
                            _ => "Window Functions",
                        },
                    };
                    AddChildren(op, p.Value);
                    node.Children.Add(op);
                    break;
                case "materialized" or "subqueries" or "union_result" or "query_specifications" or "derived" or "having_subqueries" or "select_list_subqueries":
                    var sub = new PlanNode { Operation = p.Name.Replace('_', ' ') };
                    AddChildren(sub, p.Value);
                    node.Children.Add(sub);
                    break;
                default:
                    if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array && p.Name != "table" && p.Name != "attached_condition")
                        AddChildren(node, p.Value);
                    break;
            }
        }
    }
}
