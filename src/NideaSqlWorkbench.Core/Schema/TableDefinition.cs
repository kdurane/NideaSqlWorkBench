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
    /// <summary>The column's own character set and collation, when they differ from the table's (empty: the table's).</summary>
    public string Charset { get; init; } = "";
    public string Collation { get; init; } = "";
    public string GeneratedExpression { get; init; } = "";
    public bool GeneratedStored { get; init; }
    /// <summary>MariaDB INVISIBLE (left out of SELECT *).</summary>
    public bool Invisible { get; init; }
    /// <summary>The column's CHECK expression (MariaDB drops it on a MODIFY that leaves it out).</summary>
    public string Check { get; init; } = "";

    /// <summary>
    /// The full column definition. Everything the server keeps per column has to be here: MODIFY/CHANGE replace the
    /// whole definition, so a missing character set converts the data, a missing CHECK or INVISIBLE is dropped.
    /// </summary>
    public string Definition()
    {
        var sb = new StringBuilder();
        sb.Append(SqlQuote.Identifier(Name)).Append(' ').Append(Type.Trim());
        if (IsText(Type))
        {
            if (Charset.Length > 0) sb.Append(" CHARACTER SET ").Append(Charset);
            if (Collation.Length > 0) sb.Append(" COLLATE ").Append(Collation);
        }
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
        if (Invisible) sb.Append(" INVISIBLE");
        if (Comment.Length > 0) sb.Append(" COMMENT ").Append(SqlQuote.String(Comment));
        if (Check.Length > 0) sb.Append(" CHECK (").Append(Check).Append(')');
        return sb.ToString();
    }

    /// <summary>Types that take a character set (a charset on another type is an error, e.g. after changing varchar to int).</summary>
    public static bool IsText(string type)
    {
        var t = type.TrimStart().ToLowerInvariant();
        return t.StartsWith("char") || t.StartsWith("varchar") || t.StartsWith("tinytext") || t.StartsWith("text") || t.StartsWith("mediumtext") ||
               t.StartsWith("longtext") || t.StartsWith("enum") || t.StartsWith("set") || t.StartsWith("national") || t.StartsWith("nchar") || t.StartsWith("nvarchar");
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

    /// <summary>name, name(10), name DESC, name(10) DESC → quoted name with the rest as is.</summary>
    private static string QuoteColumn(string c)
    {
        var (name, rest) = SplitColumn(c);
        return SqlQuote.Identifier(name) + rest;
    }

    /// <summary>An index column's name and what follows it (prefix length, DESC).</summary>
    public static (string Name, string Suffix) SplitColumn(string c)
    {
        c = c.Trim();
        var suffix = "";
        foreach (var dir in new[] { " DESC", " ASC" })
            if (c.EndsWith(dir, StringComparison.OrdinalIgnoreCase))
            {
                suffix = dir.ToUpperInvariant();
                c = c[..^dir.Length].TrimEnd();
            }
        var paren = c.IndexOf('(');
        return paren > 0 ? (c[..paren].Trim(), c[paren..] + suffix) : (c, suffix);
    }

    /// <summary>The index with its columns renamed (a CHANGE COLUMN renames them in the server's indexes too).</summary>
    public IndexDef WithRenames(IReadOnlyDictionary<string, string> renames) => renames.Count == 0 ? this : this with
    {
        Columns = [.. Columns.Select(c =>
        {
            var (name, rest) = SplitColumn(c);
            return renames.TryGetValue(name, out var to) ? to + rest : c.Trim();
        })],
    };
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
    /// <param name="checks">Column-level CHECK expressions by column name.</param>
    public static TableDef From(TableInfo t, IEnumerable<IndexInfo> indexes, IEnumerable<ForeignKeyInfo> fks,
        IReadOnlyDictionary<string, string>? checks = null) => new()
        {
            Schema = t.Schema,
            Name = t.Name,
            Engine = t.Engine,
            Collation = t.Collation,
            Comment = t.Comment,
            RowFormat = "",
            Columns = [.. t.Columns.Select(c => new ColumnDef
            {
                Name = c.Name,
                OriginalName = c.Name,
                Type = c.ColumnType,
                Nullable = c.Nullable,
                Default = c.Default,
                AutoIncrement = c.IsAutoIncrement,
                OnUpdate = OnUpdateOf(c.Extra),
                Comment = c.Comment,
                // only a collation that differs from the table's: the rest follow the table
                Charset = c.Collation is { Length: > 0 } && !c.Collation.Equals(t.Collation, StringComparison.OrdinalIgnoreCase) ? c.CharacterSet ?? "" : "",
                Collation = c.Collation is { Length: > 0 } && !c.Collation.Equals(t.Collation, StringComparison.OrdinalIgnoreCase) ? c.Collation : "",
                Invisible = c.Extra.Contains("INVISIBLE", StringComparison.OrdinalIgnoreCase),
                Check = checks?.GetValueOrDefault(c.Name) ?? "",
                GeneratedExpression = c.GenerationExpression ?? "",
                GeneratedStored = c.Extra.Contains("STORED", StringComparison.OrdinalIgnoreCase) || c.Extra.Contains("PERSISTENT", StringComparison.OrdinalIgnoreCase),
            })],
            Indexes = [.. indexes.Select(i => new IndexDef
            {
                Name = i.Name,
                Kind = i.IsPrimary ? IndexKind.Primary : i.Type == "FULLTEXT" ? IndexKind.Fulltext : i.Type == "SPATIAL" ? IndexKind.Spatial : i.Unique ? IndexKind.Unique : IndexKind.Index,
                Columns = i.Columns,
                Comment = i.Comment,
            })],
            ForeignKeys = [.. fks.Select(f => new ForeignKeyDef
            {
                Name = f.Name,
                Columns = f.Columns,
                RefSchema = f.RefSchema,
                RefTable = f.RefTable,
                RefColumns = f.RefColumns,
                OnUpdate = f.OnUpdate,
                OnDelete = f.OnDelete,
            })],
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

    /// <summary>The names in the longest subsequence the two orders share (the columns that needn't move).</summary>
    private static HashSet<string> LongestCommonOrder(List<string> a, List<string> b)
    {
        var len = new int[a.Count + 1, b.Count + 1];
        for (var i = a.Count - 1; i >= 0; i--)
            for (var j = b.Count - 1; j >= 0; j--)
                len[i, j] = a[i].Equals(b[j], StringComparison.OrdinalIgnoreCase) ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            if (a[i].Equals(b[j], StringComparison.OrdinalIgnoreCase)) { keep.Add(a[i]); i++; j++; }
            else if (len[i + 1, j] > len[i, j + 1]) i++;
            else j++;   // a tie keeps the earlier column in place: the one moved up past it is the one that moves
        }
        return keep;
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
        // the server renames a column in its indexes as part of CHANGE COLUMN: compare against the renamed form
        var oldIdx = old.Indexes.Select(i => i.WithRenames(Renames(now))).ToList();
        foreach (var i in oldIdx)
            if (!newIdx.Any(n => SameIndex(n, i)))
                parts.Add(i.Kind == IndexKind.Primary ? "DROP PRIMARY KEY" : $"DROP INDEX {SqlQuote.Identifier(i.Name)}");

        // columns
        var keptOriginals = now.Columns.Where(c => c.OriginalName is not null).Select(c => c.OriginalName!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var c in old.Columns.Where(c => !keptOriginals.Contains(c.Name)))
            parts.Add($"DROP COLUMN {SqlQuote.Identifier(c.Name)}");

        var oldByName = old.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var oldOrder = old.Columns.Where(c => keptOriginals.Contains(c.Name)).Select(c => c.Name).ToList();
        var newOrderOfKept = now.Columns.Where(c => c.OriginalName is not null).Select(c => c.OriginalName!).ToList();
        // only the columns that moved get a position: the longest run kept in the same relative order stays put,
        // the others go AFTER their new neighbour (one column moved → one AFTER, not a MODIFY of every column)
        var stay = LongestCommonOrder(oldOrder, newOrderOfKept);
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
                var moved = !stay.Contains(c.OriginalName);
                if (changed || moved)
                {
                    var pos = moved ? position : "";
                    parts.Add(c.Name.Equals(c.OriginalName, StringComparison.Ordinal)
                        ? $"MODIFY COLUMN {c.Definition()}{pos}"
                        : $"CHANGE COLUMN {SqlQuote.Identifier(c.OriginalName)} {c.Definition()}{pos}");
                }
            }
            previous = c.Name;
        }

        foreach (var i in newIdx)
            if (!oldIdx.Any(o => SameIndex(o, i)))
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

    /// <summary>Renamed columns: original name → new name.</summary>
    public static Dictionary<string, string> Renames(TableDef now) =>
        now.Columns.Where(c => c.OriginalName is not null && !c.OriginalName.Equals(c.Name, StringComparison.Ordinal))
            .ToDictionary(c => c.OriginalName!, c => c.Name, StringComparer.OrdinalIgnoreCase);

    private static bool SameForeignKey(ForeignKeyDef a, ForeignKeyDef b) =>
        a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) && a.RefTable.Equals(b.RefTable, StringComparison.OrdinalIgnoreCase) &&
        a.RefSchema.Equals(b.RefSchema, StringComparison.OrdinalIgnoreCase) && a.OnUpdate == b.OnUpdate && a.OnDelete == b.OnDelete &&
        a.Columns.SequenceEqual(b.Columns, StringComparer.OrdinalIgnoreCase) && a.RefColumns.SequenceEqual(b.RefColumns, StringComparer.OrdinalIgnoreCase);

    private static bool SameIndex(IndexDef a, IndexDef b) =>
        a.Kind == b.Kind && a.Comment == b.Comment && a.Columns.SequenceEqual(b.Columns, StringComparer.OrdinalIgnoreCase) &&
        (a.Kind == IndexKind.Primary || a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase));
}
