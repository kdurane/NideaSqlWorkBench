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
    /// <summary>USING BTREE / HASH, as the server reports it (empty: the engine's default). Not for FULLTEXT / SPATIAL.</summary>
    public string StorageType { get; init; } = "";
    /// <summary>MariaDB 10.6+ IGNORED: kept up to date but not used by the optimizer (not for the primary key).</summary>
    public bool Ignored { get; init; }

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
        if (StorageType.Length > 0 && Kind is not (IndexKind.Fulltext or IndexKind.Spatial)) body += " USING " + StorageType;
        if (Comment.Length > 0) body += " COMMENT " + SqlQuote.String(Comment);
        if (Ignored && Kind != IndexKind.Primary) body += " IGNORED";
        return body;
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
    /// <summary>ROW_FORMAT set on the table (empty: the engine's default).</summary>
    public string RowFormat { get; init; } = "";
    public long? AutoIncrement { get; init; }
    /// <summary>KEY_BLOCK_SIZE in KB (InnoDB: the page size of a COMPRESSED table); empty: not set.</summary>
    public string KeyBlockSize { get; init; } = "";
    /// <summary>CHECKSUM=1: a live checksum of all rows (MyISAM / Aria).</summary>
    public bool Checksum { get; init; }
    /// <summary>PACK_KEYS: empty (not set), 0, 1 or DEFAULT (MyISAM / Aria).</summary>
    public string PackKeys { get; init; } = "";
    /// <summary>DELAY_KEY_WRITE=1: index updates written when the table is closed (MyISAM / Aria).</summary>
    public bool DelayKeyWrite { get; init; }
    public IReadOnlyList<ColumnDef> Columns { get; init; } = [];
    public IReadOnlyList<IndexDef> Indexes { get; init; } = [];
    public IReadOnlyList<ForeignKeyDef> ForeignKeys { get; init; } = [];
    /// <summary>The PARTITION BY clause (empty: not partitioned). See <see cref="PartitionScheme"/>.</summary>
    public string Partitioning { get; init; } = "";

    /// <summary>Builds the definition of an existing table from the schema cache and per-table reads.</summary>
    /// <param name="checks">Column-level CHECK expressions by column name.</param>
    /// <param name="partitioning">Its PARTITION BY clause (<see cref="PartitionScheme.ClauseOf"/>).</param>
    public static TableDef From(TableInfo t, IEnumerable<IndexInfo> indexes, IEnumerable<ForeignKeyInfo> fks,
        IReadOnlyDictionary<string, string>? checks = null, string partitioning = "") => new()
        {
            Partitioning = partitioning,
            Schema = t.Schema,
            Name = t.Name,
            Engine = t.Engine,
            Collation = t.Collation,
            Comment = t.Comment,
            RowFormat = CreateOption(t.CreateOptions, "row_format")?.ToUpperInvariant() ?? "",
            KeyBlockSize = CreateOption(t.CreateOptions, "key_block_size") ?? "",
            Checksum = CreateOption(t.CreateOptions, "checksum") == "1",
            PackKeys = CreateOption(t.CreateOptions, "pack_keys")?.ToUpperInvariant() ?? "",
            DelayKeyWrite = CreateOption(t.CreateOptions, "delay_key_write") == "1",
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
                // the engine's default reads as empty: an index re-added later doesn't gain a USING it never had
                StorageType = i.Type is "BTREE" or "HASH" or "RTREE" && i.Type != DefaultIndexType(t.Engine) ? i.Type : "",
                Ignored = i.Ignored,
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

    /// <summary>The index type an engine uses when none is named: HASH for MEMORY, BTREE for the rest.</summary>
    public static string DefaultIndexType(string engine) =>
        engine.Equals("MEMORY", StringComparison.OrdinalIgnoreCase) || engine.Equals("HEAP", StringComparison.OrdinalIgnoreCase) ? "HASH" : "BTREE";

    /// <summary>One option's value from CREATE_OPTIONS ("row_format=DYNAMIC `page_compressed`=1 partitioned"), or null.</summary>
    public static string? CreateOption(string createOptions, string name)
    {
        foreach (var part in createOptions.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && part[..eq].Trim('`').Equals(name, StringComparison.OrdinalIgnoreCase)) return part[(eq + 1)..].Trim('`', '\'', '"');
        }
        return null;
    }

    private static string OnUpdateOf(string extra)
    {
        const string marker = "on update ";
        var i = extra.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return i < 0 ? "" : extra[(i + marker.Length)..].Split(',')[0].Trim();   // "on update current_timestamp(), INVISIBLE"
    }
}

public enum AlterKind { DropForeignKeys, Changes, Partitioning, Rename }

public sealed record AlterStep(AlterKind Kind, string Sql);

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
        if (t.Partitioning.Trim().Length > 0) sb.Append('\n').Append(t.Partitioning.Trim());
        return sb.ToString();
    }

    private static string TableOptions(TableDef t, TableDef? old)
    {
        var sb = new StringBuilder();
        if (t.Engine.Length > 0 && t.Engine != old?.Engine) sb.Append(" ENGINE=").Append(t.Engine);
        if (t.Collation.Length > 0 && t.Collation != old?.Collation) sb.Append(" COLLATE=").Append(t.Collation);
        // a new table names only what's set; an ALTER also puts back an option that was cleared (DEFAULT / 0)
        if (t.RowFormat != (old?.RowFormat ?? "")) sb.Append(" ROW_FORMAT=").Append(t.RowFormat.Length > 0 ? t.RowFormat : "DEFAULT");
        if (t.KeyBlockSize != (old?.KeyBlockSize ?? "")) sb.Append(" KEY_BLOCK_SIZE=").Append(t.KeyBlockSize.Length > 0 ? t.KeyBlockSize : "0");
        if (t.Checksum != (old?.Checksum ?? false)) sb.Append(" CHECKSUM=").Append(t.Checksum ? 1 : 0);
        if (t.PackKeys != (old?.PackKeys ?? "")) sb.Append(" PACK_KEYS=").Append(t.PackKeys.Length > 0 ? t.PackKeys : "DEFAULT");
        if (t.DelayKeyWrite != (old?.DelayKeyWrite ?? false)) sb.Append(" DELAY_KEY_WRITE=").Append(t.DelayKeyWrite ? 1 : 0);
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
    public static string AlterTable(TableDef old, TableDef now, string algorithm = "", string lockType = "") =>
        string.Join(";\n", AlterSteps(old, now, algorithm, lockType).Select(s => s.Sql));

    /// <summary>The statements <see cref="AlterTable"/> takes, in order, and what each does (each is final once it has run).</summary>
    /// <param name="algorithm">ALGORITHM= for the main ALTER (INSTANT, NOCOPY, INPLACE, COPY; empty: the server picks). The server refuses it if it can't.</param>
    /// <param name="lockType">LOCK= for it (NONE, SHARED, EXCLUSIVE; empty: the server picks).</param>
    public static List<AlterStep> AlterSteps(TableDef old, TableDef now, string algorithm = "", string lockType = "")
    {
        var steps = new List<AlterStep>();
        var parts = new List<string>();
        var table = SqlQuote.Qualified(old.Schema, old.Name);

        // foreign keys and indexes that went away or changed: drop first (a column drop may need it)
        // InnoDB can't drop and re-add a foreign key of the same name in one ALTER: drops go in a statement of their own
        var newFks = now.ForeignKeys.Where(f => f.Columns.Count > 0).ToList();
        var fkDrops = DroppedForeignKeys(old, now)
            .Select(f => $"DROP FOREIGN KEY {SqlQuote.Identifier(f.Name)}").ToList();
        var newIdx = now.Indexes.Where(i => i.Columns.Count > 0).ToList();
        // the server renames a column in its indexes as part of CHANGE COLUMN: compare against the renamed form
        var oldIdx = old.Indexes.Select(i => i.WithRenames(Renames(now))).ToList();
        // an index that only changed IGNORED is switched in place (ALTER INDEX, no rebuild of a big table's index)
        var flipped = newIdx.Where(n => oldIdx.Any(o => SameIndex(o with { Ignored = n.Ignored }, n) && o.Ignored != n.Ignored)).ToList();
        foreach (var i in oldIdx)
            if (!newIdx.Any(n => SameIndex(n, i)) && !flipped.Any(f => SameIndex(f with { Ignored = i.Ignored }, i)))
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
        var renames = Renames(now);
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
                    var definition = InPlace(c, o, old, now, renames).Definition();
                    parts.Add(c.Name.Equals(c.OriginalName, StringComparison.Ordinal)
                        ? $"MODIFY COLUMN {definition}{pos}"
                        : $"CHANGE COLUMN {SqlQuote.Identifier(c.OriginalName)} {definition}{pos}");
                }
            }
            previous = c.Name;
        }

        foreach (var i in newIdx)
            if (flipped.Contains(i))
                parts.Add($"ALTER INDEX {SqlQuote.Identifier(i.Name)} {(i.Ignored ? "IGNORED" : "NOT IGNORED")}");
            else if (!oldIdx.Any(o => SameIndex(o, i)))
                parts.Add("ADD " + i.Definition());
        foreach (var f in newFks)
            if (!old.ForeignKeys.Any(o => SameForeignKey(o, f)))
                parts.Add("ADD " + f.Definition(now.Schema));

        var options = TableOptions(now, old).Trim();
        if (options.Length > 0) parts.Add(options);

        if (fkDrops.Count > 0) steps.Add(new(AlterKind.DropForeignKeys, $"ALTER TABLE {table}\n  {string.Join(",\n  ", fkDrops)}"));
        // partitioning goes in statements of its own: the online options and the other changes don't mix with it
        var partitioning = PartitionScheme.Change(old.Partitioning, now.Partitioning);
        var removing = partitioning is not null && now.Partitioning.Trim().Length == 0;
        // off before the changes (a key may lose the column it needed), on after them (it may need the new key)
        if (removing) steps.Add(new(AlterKind.Partitioning, $"ALTER TABLE {table} {partitioning}"));
        if (parts.Count > 0)
        {
            if (algorithm.Length > 0) parts.Add("ALGORITHM=" + algorithm);
            if (lockType.Length > 0) parts.Add("LOCK=" + lockType);
            steps.Add(new(AlterKind.Changes, $"ALTER TABLE {table}\n  {string.Join(",\n  ", parts)}"));
        }
        if (partitioning is not null && !removing) steps.Add(new(AlterKind.Partitioning, $"ALTER TABLE {table}\n{partitioning}"));
        if (!now.Name.Equals(old.Name, StringComparison.Ordinal))
            steps.Add(new(AlterKind.Rename, $"RENAME TABLE {table} TO {SqlQuote.Qualified(old.Schema, now.Name)}"));
        return steps;
    }

    /// <summary>
    /// An existing column as its MODIFY / CHANGE has to say it. Its CHECK and generated expression name the columns as
    /// they'll be (the server renames them only in columns the ALTER doesn't mention). And if the table's collation
    /// changes too, a text column keeps the one it has: that's a new default for columns added later, and left unsaid
    /// here the server would convert just the columns that happen to be edited along with it.
    /// </summary>
    private static ColumnDef InPlace(ColumnDef c, ColumnDef original, TableDef old, TableDef now, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count > 0) c = c with { Check = RenameIn(c.Check, renames), GeneratedExpression = RenameIn(c.GeneratedExpression, renames) };
        return c.Charset.Length == 0 && c.Collation.Length == 0 && old.Collation.Length > 0 && now.Collation.Length > 0 && now.Collation != old.Collation &&
               ColumnDef.IsText(original.Type)
            ? c with { Collation = old.Collation }
            : c;
    }

    /// <summary>Quoted column names in an expression, renamed (the server always quotes them).</summary>
    private static string RenameIn(string expression, IReadOnlyDictionary<string, string> renames) =>
        string.Concat(SqlLexer.Tokenize(expression).Select(t =>
        {
            var text = t.Text(expression);
            return t.Kind == SqlTokenKind.QuotedIdentifier && text.Length > 2 && renames.TryGetValue(text[1..^1].Replace("``", "`"), out var to)
                ? SqlQuote.Identifier(to) : text;
        }));

    /// <summary>The foreign keys <see cref="AlterTable"/> drops in a statement of its own, before the rest: removed ones, and changed ones it adds again.</summary>
    public static List<ForeignKeyDef> DroppedForeignKeys(TableDef old, TableDef now) =>
        [.. old.ForeignKeys.Where(f => !now.ForeignKeys.Any(n => n.Columns.Count > 0 && SameForeignKey(n, f)))];

    /// <summary>Puts foreign keys back on a table (after the statement following their drop failed).</summary>
    public static string AddForeignKeys(TableDef t, IEnumerable<ForeignKeyDef> keys) =>
        $"ALTER TABLE {SqlQuote.Qualified(t.Schema, t.Name)}\n  " + string.Join(",\n  ", keys.Select(k => "ADD " + k.Definition(t.Schema)));

    /// <summary>Renamed columns: original name → new name.</summary>
    public static Dictionary<string, string> Renames(TableDef now) =>
        now.Columns.Where(c => c.OriginalName is not null && !c.OriginalName.Equals(c.Name, StringComparison.Ordinal))
            .ToDictionary(c => c.OriginalName!, c => c.Name, StringComparer.OrdinalIgnoreCase);

    private static bool SameForeignKey(ForeignKeyDef a, ForeignKeyDef b) =>
        a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) && a.RefTable.Equals(b.RefTable, StringComparison.OrdinalIgnoreCase) &&
        a.RefSchema.Equals(b.RefSchema, StringComparison.OrdinalIgnoreCase) && a.OnUpdate == b.OnUpdate && a.OnDelete == b.OnDelete &&
        a.Columns.SequenceEqual(b.Columns, StringComparer.OrdinalIgnoreCase) && a.RefColumns.SequenceEqual(b.RefColumns, StringComparer.OrdinalIgnoreCase);

    private static bool SameIndex(IndexDef a, IndexDef b) =>
        a.Kind == b.Kind && a.Comment == b.Comment && a.Ignored == b.Ignored &&
        a.StorageType.Equals(b.StorageType, StringComparison.OrdinalIgnoreCase) && a.Columns.SequenceEqual(b.Columns, StringComparer.OrdinalIgnoreCase) &&
        (a.Kind == IndexKind.Primary || a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase));
}
