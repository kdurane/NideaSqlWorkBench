namespace NideaSqlWorkbench.Core.Sql;

/// <summary>
/// Whether a statement leaves something behind in the session that a reconnect would lose: user variables, session
/// variables, temporary tables, an open transaction, table locks, prepared statements. Used to stay quiet about a
/// reconnect when nothing was lost.
/// </summary>
public static class SessionState
{
    /// <param name="transactions">Count statements that open a transaction (false where the server says whether one is open).</param>
    public static bool LeavesState(SqlStatement statement, bool autoCommitOff = false, bool transactions = true)
    {
        var text = statement.Text;
        var tokens = SqlLexer.Tokenize(text).Where(t => !t.IsTrivia).ToList();
        if (tokens.Count == 0) return false;
        string Word(int i) => i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word ? tokens[i].Text(text).ToUpperInvariant() : "";

        switch (statement.Verb)
        {
            case "SET":
                // SET GLOBAL / SET @@global.x / SET PASSWORD / SET DEFAULT ROLE / SET STATEMENT ... FOR don't touch this session
                if (Word(1) is "GLOBAL" or "PASSWORD" or "DEFAULT" or "STATEMENT") return false;
                if (tokens.Count > 1 && tokens[1].Kind == SqlTokenKind.Variable
                    && tokens[1].Text(text).StartsWith("@@global.", StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            case "CREATE":
                return Word(1) == "TEMPORARY" || (Word(1) == "OR" && Word(2) == "REPLACE" && Word(3) == "TEMPORARY");
            case "START" when transactions && Word(1) == "TRANSACTION":
            case "LOCK":
            case "XA":
            case "PREPARE":
                return true;
            case "BEGIN" when transactions:
                // BEGIN / BEGIN WORK start a transaction; BEGIN NOT ATOMIC is a compound statement
                return tokens.Count == 1 || (tokens.Count == 2 && Word(1) == "WORK");
            case "INSERT" or "UPDATE" or "DELETE" or "REPLACE" when autoCommitOff && transactions:
                return true;
        }

        // SELECT ... INTO @x, or @x := ... anywhere
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != SqlTokenKind.Variable || tokens[i].Text(text).StartsWith("@@", StringComparison.Ordinal)) continue;
            if (i > 0 && Word(i - 1) == "INTO") return true;
            if (i + 1 < tokens.Count && tokens[i + 1].Kind == SqlTokenKind.Operator && tokens[i + 1].Text(text) == ":=") return true;
        }
        return false;
    }
}
