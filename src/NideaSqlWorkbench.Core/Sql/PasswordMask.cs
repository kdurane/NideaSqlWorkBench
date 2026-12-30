namespace NideaSqlWorkbench.Core.Sql;

public static class PasswordMask
{
    private static readonly System.Text.RegularExpressions.Regex PasswordLiteral = new(
        @"(IDENTIFIED\s+BY\s+(?:PASSWORD\s+)?|IDENTIFIED\s+(?:VIA|WITH)\s+\w+\s+(?:USING|AS)\s+(?:PASSWORD\s*\(\s*)?|\bPASSWORD\s*\(\s*|\bSET\s+PASSWORD\b[^=;]*=\s*|\bMASTER_PASSWORD\s*=\s*|\bSOURCE_PASSWORD\s*=\s*|\b(?:CREATE|ALTER)\b[^;]*?\bSERVER\b[^;]*?\bOPTIONS\s*\([^;]*?\bPASSWORD\s+|\bOR\s+\w+\s+(?:USING|AS)\s+(?:PASSWORD\s*\(\s*)?)" +
        @"('(?:[^'\\]|\\.|'')*'|""(?:[^""\\]|\\.|"""")*"")",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Singleline);

    /// <summary>
    /// Passwords in account statements (IDENTIFIED BY '…', PASSWORD('…'), SET PASSWORD = '…', MASTER_PASSWORD='…', a server's OPTIONS) become '********':
    /// the history files are plain text (the mysql client leaves such statements out of its history too).
    /// </summary>
    public static string Apply(string sql) =>
        sql.Contains("IDENTIFIED", StringComparison.OrdinalIgnoreCase) || sql.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase)
            ? PasswordLiteral.Replace(sql, m => m.Groups[1].Value.StartsWith("OR", StringComparison.OrdinalIgnoreCase) && !sql.Contains("IDENTIFIED", StringComparison.OrdinalIgnoreCase)
                ? m.Value : m.Groups[1].Value + "'********'")
            : sql;
}
