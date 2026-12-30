namespace NideaSqlWorkbench.Core.Sql;

/// <summary>
/// An SQL expression as a grid cell's new value (typed as "\func NOW()", as in Workbench): sent as it is, not as text.
/// Shown the way it was typed.
/// </summary>
public sealed record SqlExpression(string Text)
{
    public const string Prefix = @"\func ";

    public override string ToString() => Prefix + Text;

    /// <summary>
    /// Whether typed text is an expression. It has to be one whole expression: a ';', a comment or an unclosed quote or
    /// bracket could change the rest of the statement it goes into, so those are turned down (<paramref name="error"/>).
    /// </summary>
    public static bool TryParse(string typed, out SqlExpression? expression, out string? error)
    {
        expression = null;
        error = null;
        if (!typed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var text = typed[Prefix.Length..].Trim();
        if (text.Length == 0) error = @"\func needs an expression after it, like \func NOW()";
        else
        {
            var tokens = SqlLexer.Tokenize(text, 0, text.Length, SqlLexState.Normal, out var end);
            var depth = 0;
            foreach (var t in tokens)
            {
                if (t.Kind == SqlTokenKind.OpenParen) depth++;
                else if (t.Kind == SqlTokenKind.CloseParen && --depth < 0) break;
                else if (t.Kind == SqlTokenKind.Comma && depth == 0) error = "One expression only: there's a comma outside brackets.";
                else if (t.Kind is SqlTokenKind.Semicolon or SqlTokenKind.LineComment or SqlTokenKind.BlockComment or SqlTokenKind.VersionComment or SqlTokenKind.Unknown)
                    error = "One expression only: no ';' or comments.";
            }
            if (depth != 0) error = "The brackets don't match.";
            else if (end != SqlLexState.Normal) error = "A quote isn't closed.";
        }
        if (error is not null) return false;
        expression = new SqlExpression(text);
        return true;
    }
}
