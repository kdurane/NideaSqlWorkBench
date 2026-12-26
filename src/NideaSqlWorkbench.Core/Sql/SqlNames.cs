using System.Text;

namespace NideaSqlWorkbench.Core.Sql;

public static class SqlNames
{
    /// <summary>
    /// Removes `schema`. in front of names of that schema (MariaDB's SHOW CREATE VIEW qualifies everything), so a
    /// definition reads plainly and can be loaded into a schema of another name. Only quoted names followed by a dot.
    /// </summary>
    public static string StripSchema(string sql, string schema)
    {
        var quoted = SqlQuote.Identifier(schema);
        var tokens = SqlLexer.Tokenize(sql);
        var sb = new StringBuilder(sql.Length);
        var pos = 0;
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            var t = tokens[i];
            if (t.Kind == SqlTokenKind.QuotedIdentifier && tokens[i + 1].Kind == SqlTokenKind.Dot &&
                string.Equals(t.Text(sql), quoted, StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(sql, pos, t.Start - pos);
                pos = tokens[i + 1].End;
                i++;
            }
        }
        sb.Append(sql, pos, sql.Length - pos);
        return sb.ToString();
    }
}
