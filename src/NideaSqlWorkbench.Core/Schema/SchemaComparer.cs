using System.Text;
using System.Text.RegularExpressions;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Schema;

/// <summary>Everything in a schema as it is now: tables with their full definitions, the rest as their CREATE statements.</summary>
public sealed partial class SchemaSnapshot
{
    public sealed record Table(TableDef Def, string Create, IReadOnlyDictionary<string, string> Checks);

    public string Schema { get; private init; } = "";
    public Dictionary<string, Table> Tables { get; } = [with(StringComparer.Ordinal)];
    /// <summary>VIEW, PROCEDURE, FUNCTION, TRIGGER, EVENT, SEQUENCE → name → CREATE statement (without definer).</summary>
    public Dictionary<string, Dictionary<string, string>> Objects { get; } = ObjectTypes.ToDictionary(t => t, _ => new Dictionary<string, string>(StringComparer.Ordinal));
    /// <summary>"TYPE name" → the sql_mode a routine, trigger or event was made with: it changes what they do, so a script sets it.</summary>
    public Dictionary<string, string> SqlModes { get; } = [];
    /// <summary>What this account couldn't read: not compared.</summary>
    public List<string> Unreadable { get; } = [];

    public static readonly string[] ObjectTypes = ["SEQUENCE", "FUNCTION", "PROCEDURE", "VIEW", "TRIGGER", "EVENT"];

    /// <param name="cache">On a session of its own: this runs several queries per table.</param>
    public static async Task<SchemaSnapshot> LoadAsync(SchemaCache cache, string schema, Action<string>? progress, CancellationToken ct)
    {
        var s = new SchemaSnapshot { Schema = schema };
        cache.Invalidate(schema);
        var info = await cache.GetSchemaAsync(schema, ct);
        foreach (var t in info.BaseTables)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke($"{schema}.{t.Name}");
            var create = await cache.GetCreateStatementAsync(schema, t.Name, "TABLE", ct);
            var def = TableDef.From(t, await cache.GetIndexesAsync(schema, t.Name, ct), await cache.GetForeignKeysAsync(schema, t.Name, ct),
                await cache.GetColumnChecksAsync(schema, t.Name, ct), PartitionScheme.ClauseOf(create));
            s.Tables[t.Name] = new(def, NextId().Replace(create, ""), await cache.GetTableChecksAsync(schema, t.Name, ct));
        }
        foreach (var r in await cache.Session.QueryAsync(
                     "SELECT ROUTINE_TYPE, ROUTINE_NAME, SQL_MODE FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @s " +
                     "UNION ALL SELECT 'TRIGGER', TRIGGER_NAME, SQL_MODE FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @s " +
                     "UNION ALL SELECT 'EVENT', EVENT_NAME, SQL_MODE FROM information_schema.EVENTS WHERE EVENT_SCHEMA = @s", ct, ("@s", schema)))
            s.SqlModes[$"{r[0]} {r[1]}"] = r[2] as string ?? "";
        foreach (var (type, name) in info.Views.Select(v => ("VIEW", v.Name)).Concat(info.Sequences.Select(q => ("SEQUENCE", q.Name)))
                     .Concat(info.Routines.Select(r => (r.IsFunction ? "FUNCTION" : "PROCEDURE", r.Name)))
                     .Concat(info.Triggers.Select(t => ("TRIGGER", t.Name))).Concat(info.Events.Select(e => ("EVENT", e))))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke($"{schema}.{name}");
            string create;
            try { create = await cache.GetCreateStatementAsync(schema, name, type, ct); }
            catch (MySqlConnector.MySqlException e) { s.Unreadable.Add($"{type.ToLowerInvariant()} {schema}.{name}: {e.Message}"); continue; }
            if (create.Length == 0) { s.Unreadable.Add($"{type.ToLowerInvariant()} {schema}.{name}: this account may not see its definition"); continue; }
            create = SqlNames.StripDefiner(create);
            s.Objects[type][name] = type switch
            {
                "SEQUENCE" => SqlNames.StripSchema(create, schema),
                "TRIGGER" => ObjectScript.ForDisplay(SqlNames.RetargetTrigger(create, schema), type, schema),
                _ => ObjectScript.ForDisplay(create, type, schema),
            };
        }
        return s;
    }

    [GeneratedRegex(@"(?<=\n\)[^\n]*) AUTO_INCREMENT=\d+")]
    private static partial Regex NextId();
}

public enum DifferenceKind { OnlyInSource, OnlyInTarget, Different }

/// <summary>One object that differs, and the statements that make the target's like the source's.</summary>
/// <param name="Sql">Empty if it can't be scripted (<paramref name="Note"/> says why).</param>
/// <param name="LosesData">Running it deletes something that can't be made again: a table, a column.</param>
public sealed record SchemaDifference(string Type, string Name, DifferenceKind Kind, string Source, string Target, IReadOnlyList<string> Sql, string Note, bool LosesData)
{
    /// <summary>The sql_mode to run it under (null: any).</summary>
    public string? SqlMode { get; init; }
}

/// <summary>Finds what to change in a target schema to make it like a source schema (rows aren't looked at).</summary>
public static class SchemaComparer
{
    public static List<SchemaDifference> Compare(SchemaSnapshot source, SchemaSnapshot target, bool mariaDb = true)
    {
        var list = new List<SchemaDifference>();
        foreach (var name in source.Tables.Keys.Union(target.Tables.Keys).Order(StringComparer.OrdinalIgnoreCase))
        {
            var s = source.Tables.GetValueOrDefault(name);
            var t = target.Tables.GetValueOrDefault(name);
            if (s is null) list.Add(new("TABLE", name, DifferenceKind.OnlyInTarget, "", t!.Create, [$"DROP TABLE {SqlQuote.Identifier(name)}"], "Deletes the table and all its rows.", true));
            else if (t is null) list.Add(new("TABLE", name, DifferenceKind.OnlyInSource, s.Create, "", [Retarget(s.Create, source.Schema, target.Schema)], "Makes the table without its rows.", false));
            else if (CompareTable(name, s, t, source.Schema, target.Schema) is { } d) list.Add(d);
        }
        foreach (var type in SchemaSnapshot.ObjectTypes)
            foreach (var name in source.Objects[type].Keys.Union(target.Objects[type].Keys).Order(StringComparer.OrdinalIgnoreCase))
            {
                var s = source.Objects[type].GetValueOrDefault(name);
                var t = target.Objects[type].GetValueOrDefault(name);
                var drop = $"DROP {type} {SqlQuote.Identifier(name)}";
                if (s is null) list.Add(new(type, name, DifferenceKind.OnlyInTarget, "", t!, [drop], "", false));
                else
                {
                    var wanted = type == "TRIGGER" ? SqlNames.RetargetTrigger(s, target.Schema) : s;
                    if (t is not null && Same(wanted, t)) continue;
                    var note = Mentions(s, source.Schema) && source.Schema != target.Schema ? $"Its text names {source.Schema} itself: check that's still what it should use." : "";
                    // a sequence's place would be lost by making it again
                    if (t is not null && type == "SEQUENCE") list.Add(new(type, name, DifferenceKind.Different, s, t, [], "Change it with ALTER SEQUENCE: making it again would lose the number it has reached.", false));
                    else list.Add(new(type, name, t is null ? DifferenceKind.OnlyInSource : DifferenceKind.Different, s, t ?? "", ObjectScript.ForApply(wanted, type, t is null ? null : name, mariaDb), note, false) { SqlMode = source.SqlModes.GetValueOrDefault($"{type} {name}") });
                }
            }
        return list;
    }

    private static SchemaDifference? CompareTable(string name, SchemaSnapshot.Table s, SchemaSnapshot.Table t, string sourceSchema, string targetSchema)
    {
        var existing = t.Def.Columns.ToDictionary(c => c.Name, c => c.Name, StringComparer.OrdinalIgnoreCase);
        var now = s.Def with
        {
            Schema = targetSchema,
            Name = t.Def.Name,
            Columns = [.. s.Def.Columns.Select(c => c with { OriginalName = existing.GetValueOrDefault(c.Name) })],
            ForeignKeys = [.. s.Def.ForeignKeys.Select(f => f with { RefSchema = f.RefSchema.Equals(sourceSchema, StringComparison.OrdinalIgnoreCase) ? targetSchema : f.RefSchema })],
        };
        var sql = new List<string>();
        var table = SqlQuote.Qualified(targetSchema, t.Def.Name);
        // a CHECK on the whole table may name a column that goes: off first, on last
        var gone = t.Checks.Where(c => !s.Checks.TryGetValue(c.Key, out var x) || x != c.Value).ToList();
        if (gone.Count > 0) sql.Add($"ALTER TABLE {table}\n  " + string.Join(",\n  ", gone.Select(c => $"DROP CONSTRAINT {SqlQuote.Identifier(c.Key)}")));
        sql.AddRange(DdlGenerator.AlterSteps(t.Def, now).Select(x => x.Sql));
        var added = s.Checks.Where(c => !t.Checks.TryGetValue(c.Key, out var x) || x != c.Value).ToList();
        if (added.Count > 0) sql.Add($"ALTER TABLE {table}\n  " + string.Join(",\n  ", added.Select(c => $"ADD CONSTRAINT {SqlQuote.Identifier(c.Key)} CHECK ({c.Value})")));

        if (sql.Count == 0)
            return Same(Retarget(s.Create, sourceSchema, targetSchema), t.Create) ? null
                : new("TABLE", name, DifferenceKind.Different, s.Create, t.Create, [], "They differ in an option this can't script: compare the two definitions.", false);
        var kept = now.Columns.Select(c => c.OriginalName).OfType<string>().ToHashSet();
        var lost = t.Def.Columns.Where(c => !kept.Contains(c.Name)).Select(c => c.Name).ToList();
        return new("TABLE", name, DifferenceKind.Different, s.Create, t.Create, sql,
            lost.Count > 0 ? $"Drops column {string.Join(", ", lost)} and what's in it (a renamed column counts as one dropped and one added)." : "", lost.Count > 0);
    }

    /// <summary>A foreign key's `source`.`table` as the target's (the server qualifies one only when it's in another schema).</summary>
    private static string Retarget(string create, string source, string target) => source == target ? create : SqlNames.StripSchema(create, target);

    private static bool Mentions(string sql, string schema)
    {
        var tokens = SqlLexer.Tokenize(sql).Where(t => !t.IsTrivia).ToList();
        return Enumerable.Range(0, Math.Max(0, tokens.Count - 1)).Any(i => tokens[i + 1].Kind == SqlTokenKind.Dot && tokens[i].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier &&
            tokens[i].Text(sql).Trim('`').Equals(schema, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Same(string a, string b) => a.Replace("\r\n", "\n").Trim() == b.Replace("\r\n", "\n").Trim();

    /// <summary>One script for the differences picked, to review and run in an SQL tab: dependants dropped first, then tables, then the rest.</summary>
    public static string Script(IEnumerable<SchemaDifference> picked, string targetSchema, string about)
    {
        var all = picked.Where(d => d.Sql.Count > 0).ToList();
        var sb = new StringBuilder($"-- {about.ReplaceLineEndings(" ")}\n-- Review it before running it: DDL can't be rolled back.\n\nUSE {SqlQuote.Identifier(targetSchema)};\nSET @old_fk_checks = @@SESSION.foreign_key_checks, SESSION foreign_key_checks = 0, @old_sql_mode = @@SESSION.sql_mode;\n");
        string? current = null;
        int Order(SchemaDifference d) => d.Type switch
        {
            "TRIGGER" or "EVENT" or "VIEW" when d.Kind == DifferenceKind.OnlyInTarget => 0,
            "SEQUENCE" when d.Kind != DifferenceKind.OnlyInTarget => 1,
            "TABLE" => d.Kind == DifferenceKind.OnlyInTarget ? 2 : 3,
            "SEQUENCE" => 4,
            "FUNCTION" => 5,
            "PROCEDURE" => 6,
            "VIEW" => 7,
            _ => 8,
        };
        foreach (var d in all.OrderBy(Order))
        {
            sb.Append($"\n-- {d.Type.ToLowerInvariant()} {d.Name.ReplaceLineEndings(" ")}{(d.LosesData ? ": LOSES DATA. " + d.Note : "")}\n");
            if (d.SqlMode is { } mode && mode != current) sb.Append($"SET SESSION sql_mode = {SqlQuote.String(current = mode)};\n");
            foreach (var s in d.Sql) sb.Append(s.Contains(';') ? $"DELIMITER $$\n{s}$$\nDELIMITER ;\n" : s + ";\n");
        }
        return sb.Append("\nSET SESSION foreign_key_checks = @old_fk_checks, SESSION sql_mode = @old_sql_mode;\n").ToString();
    }
}
