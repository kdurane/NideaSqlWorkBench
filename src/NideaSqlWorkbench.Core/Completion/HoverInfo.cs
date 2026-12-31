namespace NideaSqlWorkbench.Core.Completion;

/// <summary>What the pointer is over in an SQL editor: where the name is in the text, and what it can mean (a column
/// name without a qualifier can belong to several of the statement's tables).</summary>
public sealed record HoverResult(int Start, int Length, IReadOnlyList<HoverInfo> Items);

/// <param name="Title">orders.total, shop.orders...</param>
/// <param name="Type">A column's type, or what kind of object it is.</param>
/// <param name="Details">Facts worth a line each: NOT NULL · primary key, InnoDB · about 5,000 rows.</param>
/// <param name="Columns">A table's columns, in order.</param>
public sealed record HoverInfo(string Title, string Type, IReadOnlyList<string> Details, string Comment, IReadOnlyList<HoverColumn> Columns)
{
    /// <summary>A function's: LEFT('MariaDB', 5)  →  Maria.</summary>
    public string Example { get; init; } = "";
}

public sealed record HoverColumn(string Name, string Type, bool IsPrimaryKey);
