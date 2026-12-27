namespace NideaSqlWorkbench.Core.Schema;

public enum TableKind { Table, View, SystemView, Sequence }

public sealed record ColumnInfo(
    string Name, int Ordinal, string ColumnType, string DataType, bool Nullable, string? Default, string Key,
    string Extra, string Comment, string? CharacterSet, string? Collation, string? GenerationExpression)
{
    public bool IsPrimaryKey => Key == "PRI";
    public bool IsAutoIncrement => Extra.Contains("auto_increment", StringComparison.OrdinalIgnoreCase);
}

/// <param name="Ignored">MariaDB 10.6+ IGNORED (the optimizer doesn't use it; it's still kept up to date).</param>
public sealed record IndexInfo(string Name, bool Unique, string Type, IReadOnlyList<string> Columns, string Comment, bool Ignored = false)
{
    public bool IsPrimary => Name == "PRIMARY";
}

public sealed record ForeignKeyInfo(string Name, IReadOnlyList<string> Columns, string RefSchema, string RefTable,
    IReadOnlyList<string> RefColumns, string OnUpdate, string OnDelete);

public sealed record TriggerInfo(string Name, string Timing, string Event, string Table, string Statement);

public sealed record RoutineInfo(string Name, bool IsFunction, string Returns, string Comment);

public sealed class TableInfo(string schema, string name, TableKind kind)
{
    public string Schema { get; } = schema;
    public string Name { get; } = name;
    public TableKind Kind { get; } = kind;
    public string Engine { get; init; } = "";
    public long? Rows { get; init; }
    public long? DataLength { get; init; }
    public long? IndexLength { get; init; }
    public long? AutoIncrement { get; init; }
    public string Collation { get; init; } = "";
    public string Comment { get; init; } = "";
    public DateTime? Created { get; init; }
    public DateTime? Updated { get; init; }
    public string RowFormat { get; init; } = "";
    /// <summary>The options the table was created or altered with, as information_schema.TABLES.CREATE_OPTIONS lists them
    /// (row_format=DYNAMIC checksum=1 ...): only those set explicitly.</summary>
    public string CreateOptions { get; init; } = "";
    /// <summary>Filled by <see cref="SchemaCache.LoadSchemaAsync"/> (all columns of a schema in one query).</summary>
    public List<ColumnInfo> Columns { get; } = [];
}

/// <summary>Everything the navigator and completion know about one schema.</summary>
public sealed class SchemaInfo(string name)
{
    public string Name { get; } = name;
    public bool Loaded { get; internal set; }
    public List<TableInfo> Tables { get; } = [];
    public List<RoutineInfo> Routines { get; } = [];
    public List<string> Events { get; } = [];
    public List<TriggerInfo> Triggers { get; } = [];

    public IEnumerable<TableInfo> BaseTables => Tables.Where(t => t.Kind == TableKind.Table);
    public IEnumerable<TableInfo> Views => Tables.Where(t => t.Kind is TableKind.View or TableKind.SystemView);
    public IEnumerable<TableInfo> Sequences => Tables.Where(t => t.Kind == TableKind.Sequence);

    public TableInfo? FindTable(string name) =>
        Tables.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
