using System.Text;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Schema;

/// <summary>A column as the table editor edits it. <see cref="Default"/> is SQL as the server reports it ('abc', NULL, current_timestamp()).</summary>
public sealed record ColumnDef
{
    public string Name { get; init; } = "";
    /// <summary>The name it had when loaded (null for a new column), to tell a rename from drop + add.</summary>
    public string? OriginalName { get; init; }
    public string Type { get; init; } = "int(11)";
    public bool Nullable { get; init; } = true;
    public string? Default { get; init; }
    public bool AutoIncrement { get; init; }
    public string OnUpdate { get; init; } = "";
    public string Comment { get; init; } = "";
    public string Collation { get; init; } = "";
    public string GeneratedExpression { get; init; } = "";
    public bool GeneratedStored { get; init; }

    public string Definition()
    {
        var sb = new StringBuilder();
        sb.Append(SqlQuote.Identifier(Name)).Append(' ').Append(Type.Trim());
        if (Collation.Length > 0) sb.Append(" COLLATE ").Append(Collation);
        if (GeneratedExpression.Length > 0)
        {
            sb.Append(" GENERATED ALWAYS AS (").Append(GeneratedExpression).Append(GeneratedStored ? ") STORED" : ") VIRTUAL");
        }
        else
        {
            sb.Append(Nullable ? " NULL" : " NOT NULL");
            if (Default is { Length: > 0 } d && !(d == "NULL" && !Nullable)) sb.Append(" DEFAULT ").Append(d);
            if (OnUpdate.Length > 0) sb.Append(" ON UPDATE ").Append(OnUpdate);
            if (AutoIncrement) sb.Append(" AUTO_INCREMENT");
        }
        if (Comment.Length > 0) sb.Append(" COMMENT ").Append(SqlQuote.String(Comment));
        return sb.ToString();
    }
}

public enum IndexKind { Primary, Unique, Index, Fulltext, Spatial }

public sealed record IndexDef
{
    public string Name { get; init; } = "";
    public IndexKind Kind { get; init; } = IndexKind.Index;
    /// <summary>Column names, each optionally with a prefix length: name or name(10).</summary>
    public IReadOnlyList<string> Columns { get; init; } = [];
    public string Comment { get; init; } = "";

    public string Definition()
    {
        var cols = string.Join(", ", Columns.Select(QuoteColumn));
        var body = Kind switch
        {
            IndexKind.Primary => $"PRIMARY KEY ({cols})",
            IndexKind.Unique => $"UNIQUE KEY {SqlQuote.Identifier(Name)} ({cols})",
            IndexKind.Fulltext => $"FULLTEXT KEY {SqlQuote.Identifier(Name)} ({cols})",
            IndexKind.Spatial => $"SPATIAL KEY {SqlQuote.Identifier(Name)} ({cols})",
            _ => $"KEY {SqlQuote.Identifier(Name)} ({cols})",
        };
        return Comment.Length > 0 ? body + " COMMENT " + SqlQuote.String(Comment) : body;
    }

    private static string QuoteColumn(string c)
    {
        var paren = c.IndexOf('(');
        return paren > 0 ? SqlQuote.Identifier(c[..paren].Trim()) + c[paren..] : SqlQuote.Identifier(c.Trim());
    }
}

public sealed record ForeignKeyDef
{
    public string Name { get; init; } = "";
    public IReadOnlyList<string> Columns { get; init; } = [];
    public string RefSchema { get; init; } = "";
    public string RefTable { get; init; } = "";
    public IReadOnlyList<string> RefColumns { get; init; } = [];
    public string OnUpdate { get; init; } = "RESTRICT";
    public string OnDelete { get; init; } = "RESTRICT";

    public string Definition(string tableSchema) =>
        $"CONSTRAINT {SqlQuote.Identifier(Name)} FOREIGN KEY ({string.Join(", ", Columns.Select(SqlQuote.Identifier))}) " +
        $"REFERENCES {(RefSchema.Length > 0 && RefSchema != tableSchema ? SqlQuote.Qualified(RefSchema, RefTable) : SqlQuote.Identifier(RefTable))} " +
        $"({string.Join(", ", RefColumns.Select(SqlQuote.Identifier))}) ON DELETE {OnDelete} ON UPDATE {OnUpdate}";
}

/// <summary>A whole table as the table editor edits it.</summary>
public sealed record TableDef
{
    public string Schema { get; init; } = "";
    public string Name { get; init; } = "";
    public string Engine { get; init; } = "InnoDB";
    public string Collation { get; init; } = "";
    public string Comment { get; init; } = "";
    public string RowFormat { get; init; } = "";
    public long? AutoIncrement { get; init; }
    public IReadOnlyList<ColumnDef> Columns { get; init; } = [];
    public IReadOnlyList<IndexDef> Indexes { get; init; } = [];
    public IReadOnlyList<ForeignKeyDef> ForeignKeys { get; init; } = [];

    /// <summary>Builds the definition of an existing table from the schema cache and per-table reads.</summary>
    public static TableDef From(TableInfo t, IEnumerable<IndexInfo> indexes, IEnumerable<ForeignKeyInfo> fks) => new()
    {
        Schema = t.Schema,
        Name = t.Name,
        Engine = t.Engine,
        Collation = t.Collation,
        Comment = t.Comment,
        RowFormat = "",
        Columns = t.Columns.Select(c => new ColumnDef
        {
            Name = c.Name,
            OriginalName = c.Name,
            Type = c.ColumnType,
            Nullable = c.Nullable,
            Default = c.Default,
            AutoIncrement = c.IsAutoIncrement,
            OnUpdate = OnUpdateOf(c.Extra),
            Comment = c.Comment,
            Collation = "",
            GeneratedExpression = c.GenerationExpression ?? "",
            GeneratedStored = c.Extra.Contains("STORED", StringComparison.OrdinalIgnoreCase) || c.Extra.Contains("PERSISTENT", StringComparison.OrdinalIgnoreCase),
        }).ToList(),
        Indexes = indexes.Select(i => new IndexDef
        {
            Name = i.Name,
            Kind = i.IsPrimary ? IndexKind.Primary : i.Type == "FULLTEXT" ? IndexKind.Fulltext : i.Type == "SPATIAL" ? IndexKind.Spatial : i.Unique ? IndexKind.Unique : IndexKind.Index,
            Columns = i.Columns,
            Comment = i.Comment,
        }).ToList(),
        ForeignKeys = fks.Select(f => new ForeignKeyDef
        {
            Name = f.Name, Columns = f.Columns, RefSchema = f.RefSchema, RefTable = f.RefTable, RefColumns = f.RefColumns,
            OnUpdate = f.OnUpdate, OnDelete = f.OnDelete,
        }).ToList(),
    };

    private static string OnUpdateOf(string extra)
    {
        const string marker = "on update ";
        var i = extra.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return i < 0 ? "" : extra[(i + marker.Length)..].Trim();
    }
}

/// <summary>CREATE TABLE for a new table, ALTER TABLE for the differences between two definitions.</summary>
public static class DdlGenerator
{
    public static string CreateTable(TableDef t)
    {
        var lines = new List<string>();
        lines.AddRange(t.Columns.Select(c => c.Definition()));
        lines.AddRange(t.Indexes.Where(i => i.Columns.Count > 0).Select(i => i.Definition()));
        lines.AddRange(t.ForeignKeys.Where(f => f.Columns.Count > 0).Select(f => f.Definition(t.Schema)));
        var sb = new StringBuilder();
        sb.Append("CREATE TABLE ").Append(SqlQuote.Qualified(t.Schema, t.Name)).Append(" (\n  ");
        sb.Append(string.Join(",\n  ", lines));
        sb.Append("\n)");
        sb.Append(TableOptions(t, null));
        return sb.ToString();
    }

    private static string TableOptions(TableDef t, TableDef? old)
    {
        var sb = new StringBuilder();
        if (t.Engine.Length > 0 && t.Engine != old?.Engine) sb.Append(" ENGINE=").Append(t.Engine);
        if (t.Collation.Length > 0 && t.Collation != old?.Collation) sb.Append(" COLLATE=").Append(t.Collation);
        if (t.RowFormat.Length > 0 && t.RowFormat != old?.RowFormat) sb.Append(" ROW_FORMAT=").Append(t.RowFormat);
        if (t.AutoIncrement is { } ai && ai != old?.AutoIncrement) sb.Append(" AUTO_INCREMENT=").Append(ai);
        if (t.Comment != (old?.Comment ?? "")) sb.Append(" COMMENT=").Append(SqlQuote.String(t.Comment));
        return sb.ToString();
    }

    /// <summary>The ALTER TABLE (and RENAME) turning <paramref name="old"/> into <paramref name="now"/>; empty if they're the same.</summary>
    public static string AlterTable(TableDef old, TableDef now)
    {
        var parts = new List<string>();
        var table = SqlQuote.Qualified(old.Schema, old.Name);

        // foreign keys and indexes that went away or changed: drop first (a column drop may need it)
        // InnoDB can't drop and re-add a foreign key of the same name in one ALTER: drops go in a statement of their own
        var newFks = now.ForeignKeys.Where(f => f.Columns.Count > 0).ToList();
        var fkDrops = old.ForeignKeys.Where(f => !newFks.Any(n => SameForeignKey(n, f)))
            .Select(f => $"DROP FOREIGN KEY {SqlQuote.Identifier(f.Name)}").ToList();
        var newIdx = now.Indexes.Where(i => i.Columns.Count > 0).ToList();
        foreach (var i in old.Indexes)
            if (!newIdx.Any(n => SameIndex(n, i)))
                parts.Add(i.Kind == IndexKind.Primary ? "DROP PRIMARY KEY" : $"DROP INDEX {SqlQuote.Identifier(i.Name)}");

        // columns
        var keptOriginals = now.Columns.Where(c => c.OriginalName is not null).Select(c => c.OriginalName!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var c in old.Columns.Where(c => !keptOriginals.Contains(c.Name)))
            parts.Add($"DROP COLUMN {SqlQuote.Identifier(c.Name)}");

        var oldByName = old.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var oldOrder = old.Columns.Where(c => keptOriginals.Contains(c.Name)).Select(c => c.Name).ToList();
        var newOrderOfKept = now.Columns.Where(c => c.OriginalName is not null).Select(c => c.OriginalName!).ToList();
        var orderChanged = !oldOrder.SequenceEqual(newOrderOfKept, StringComparer.OrdinalIgnoreCase);
        string? previous = null;
        foreach (var c in now.Columns)
        {
            var position = previous is null ? " FIRST" : $" AFTER {SqlQuote.Identifier(previous)}";
            if (c.OriginalName is null)
                parts.Add($"ADD COLUMN {c.Definition()}{position}");
            else
            {
                var o = oldByName[c.OriginalName];
                var changed = o with { OriginalName = c.OriginalName } != c;
                if (changed || orderChanged)
                {
                    var pos = orderChanged ? position : "";
                    parts.Add(c.Name.Equals(c.OriginalName, StringComparison.Ordinal)
                        ? $"MODIFY COLUMN {c.Definition()}{pos}"
                        : $"CHANGE COLUMN {SqlQuote.Identifier(c.OriginalName)} {c.Definition()}{pos}");
                }
            }
            previous = c.Name;
        }

        foreach (var i in newIdx)
            if (!old.Indexes.Any(o => SameIndex(o, i)))
                parts.Add("ADD " + i.Definition());
        foreach (var f in newFks)
            if (!old.ForeignKeys.Any(o => SameForeignKey(o, f)))
                parts.Add("ADD " + f.Definition(now.Schema));

        var options = TableOptions(now, old).Trim();
        if (options.Length > 0) parts.Add(options);

        var sb = new StringBuilder();
        if (fkDrops.Count > 0)
        {
            sb.Append("ALTER TABLE ").Append(table).Append("\n  ").Append(string.Join(",\n  ", fkDrops));
            if (parts.Count > 0) sb.Append(";\n");
        }
        if (parts.Count > 0)
            sb.Append("ALTER TABLE ").Append(table).Append("\n  ").Append(string.Join(",\n  ", parts));
        if (!now.Name.Equals(old.Name, StringComparison.Ordinal))
        {
            if (sb.Length > 0) sb.Append(";\n");
            sb.Append("RENAME TABLE ").Append(table).Append(" TO ").Append(SqlQuote.Qualified(old.Schema, now.Name));
        }
        return sb.ToString();
    }

    private static bool SameForeignKey(ForeignKeyDef a, ForeignKeyDef b) =>
        a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) && a.RefTable.Equals(b.RefTable, StringComparison.OrdinalIgnoreCase) &&
        a.RefSchema.Equals(b.RefSchema, StringComparison.OrdinalIgnoreCase) && a.OnUpdate == b.OnUpdate && a.OnDelete == b.OnDelete &&
        a.Columns.SequenceEqual(b.Columns, StringComparer.OrdinalIgnoreCase) && a.RefColumns.SequenceEqual(b.RefColumns, StringComparer.OrdinalIgnoreCase);

    private static bool SameIndex(IndexDef a, IndexDef b) =>
        a.Kind == b.Kind && a.Comment == b.Comment && a.Columns.SequenceEqual(b.Columns, StringComparer.OrdinalIgnoreCase) &&
        (a.Kind == IndexKind.Primary || a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase));
}
