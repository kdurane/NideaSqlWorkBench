namespace NideaSqlWorkbench.Core.Sql;

/// <summary>
/// Splits SQL text into tokens, MariaDB's way: backslash escapes and doubled quotes in strings, '#' and '-- ' comments,
/// "x" as a string (the server default, not ANSI_QUOTES), executable /*! */ comments.
/// It never fails: anything it doesn't know is an <see cref="SqlTokenKind.Unknown"/> token. It can start in the middle
/// of an unclosed comment or string (<see cref="SqlLexState"/>), so a highlighter can lex one line at a time.
/// </summary>
public static class SqlLexer
{
    public static List<SqlToken> Tokenize(string text) => Tokenize(text, 0, text.Length, SqlLexState.Normal, out _);

    public static List<SqlToken> Tokenize(string text, int start, int end, SqlLexState startState, out SqlLexState endState)
    {
        var tokens = new List<SqlToken>();
        endState = Lex(text, start, end, startState, tokens.Add);
        return tokens;
    }

    /// <summary>Lexes [start, end) of <paramref name="text"/>, calling <paramref name="emit"/> for each token; returns the state at the end.</summary>
    public static SqlLexState Lex(string text, int start, int end, SqlLexState state, Action<SqlToken> emit)
    {
        var i = start;
        // Finish whatever the previous chunk left open.
        if (state != SqlLexState.Normal)
        {
            var kind = state switch
            {
                SqlLexState.BlockComment => SqlTokenKind.BlockComment,
                SqlLexState.VersionComment => SqlTokenKind.VersionComment,
                SqlLexState.Backtick => SqlTokenKind.QuotedIdentifier,
                _ => SqlTokenKind.String,
            };
            var (stop, closed) = state switch
            {
                SqlLexState.BlockComment or SqlLexState.VersionComment => ScanBlockCommentEnd(text, i, end),
                SqlLexState.SingleQuote => ScanQuoted(text, i, end, '\''),
                SqlLexState.DoubleQuote => ScanQuoted(text, i, end, '"'),
                _ => ScanQuoted(text, i, end, '`'),
            };
            if (stop > i)
                emit(new SqlToken(kind, i, stop - i));
            if (!closed)
                return state;
            i = stop;
        }

        while (i < end)
        {
            var c = text[i];
            var tokenStart = i;

            if (char.IsWhiteSpace(c))
            {
                while (i < end && char.IsWhiteSpace(text[i])) i++;
                emit(new SqlToken(SqlTokenKind.Whitespace, tokenStart, i - tokenStart));
                continue;
            }

            if (c == '#' || (c == '-' && Peek(text, i + 1, end) == '-' && IsDashCommentFollower(Peek(text, i + 2, end))))
            {
                while (i < end && text[i] != '\n' && text[i] != '\r') i++;
                emit(new SqlToken(SqlTokenKind.LineComment, tokenStart, i - tokenStart));
                continue;
            }

            if (c == '/' && Peek(text, i + 1, end) == '*')
            {
                var version = Peek(text, i + 2, end) == '!' ||
                              (Peek(text, i + 2, end) == 'M' && Peek(text, i + 3, end) == '!');
                var (stop, closed) = ScanBlockCommentEnd(text, i + 2, end);
                emit(new SqlToken(version ? SqlTokenKind.VersionComment : SqlTokenKind.BlockComment, tokenStart, stop - tokenStart));
                if (!closed)
                    return version ? SqlLexState.VersionComment : SqlLexState.BlockComment;
                i = stop;
                continue;
            }

            if (c is '\'' or '"' or '`')
            {
                var (stop, closed) = ScanQuoted(text, i + 1, end, c);
                emit(new SqlToken(c == '`' ? SqlTokenKind.QuotedIdentifier : SqlTokenKind.String, tokenStart, stop - tokenStart));
                if (!closed)
                    return c switch { '\'' => SqlLexState.SingleQuote, '"' => SqlLexState.DoubleQuote, _ => SqlLexState.Backtick };
                i = stop;
                continue;
            }

            // x'..', b'..', N'..', _utf8mb4'..'
            if ((c is 'x' or 'X' or 'b' or 'B') && Peek(text, i + 1, end) == '\'')
            {
                var (stop, _) = ScanQuoted(text, i + 2, end, '\'');
                emit(new SqlToken(SqlTokenKind.HexOrBit, tokenStart, stop - tokenStart));
                i = stop;
                continue;
            }
            if ((c is 'n' or 'N') && Peek(text, i + 1, end) == '\'')
            {
                var (stop, closed) = ScanQuoted(text, i + 2, end, '\'');
                emit(new SqlToken(SqlTokenKind.String, tokenStart, stop - tokenStart));
                if (!closed) return SqlLexState.SingleQuote;
                i = stop;
                continue;
            }

            if (c == '0' && (Peek(text, i + 1, end) is 'x' or 'b') && IsWordStartOrDigit(Peek(text, i + 2, end)))
            {
                i += 2;
                while (i < end && char.IsAsciiHexDigit(text[i])) i++;
                if (i < end && IsWordChar(text[i]))
                {
                    // 0xyz is a name, not a number
                    while (i < end && IsWordChar(text[i])) i++;
                    emit(new SqlToken(SqlTokenKind.Word, tokenStart, i - tokenStart));
                }
                else
                    emit(new SqlToken(SqlTokenKind.HexOrBit, tokenStart, i - tokenStart));
                continue;
            }

            if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(Peek(text, i + 1, end))))
            {
                while (i < end && char.IsAsciiDigit(text[i])) i++;
                if (i < end && text[i] == '.')
                {
                    i++;
                    while (i < end && char.IsAsciiDigit(text[i])) i++;
                }
                if (i < end && text[i] is 'e' or 'E' &&
                    (char.IsAsciiDigit(Peek(text, i + 1, end)) ||
                     (Peek(text, i + 1, end) is '+' or '-' && char.IsAsciiDigit(Peek(text, i + 2, end)))))
                {
                    i += 2;
                    while (i < end && char.IsAsciiDigit(text[i])) i++;
                }
                // 1abc is a valid unquoted name in MariaDB
                if (i < end && IsWordChar(text[i]))
                {
                    while (i < end && IsWordChar(text[i])) i++;
                    emit(new SqlToken(SqlTokenKind.Word, tokenStart, i - tokenStart));
                }
                else
                    emit(new SqlToken(SqlTokenKind.Number, tokenStart, i - tokenStart));
                continue;
            }

            if (IsWordChar(c))
            {
                while (i < end && IsWordChar(text[i])) i++;
                emit(new SqlToken(SqlTokenKind.Word, tokenStart, i - tokenStart));
                continue;
            }

            if (c == '@')
            {
                i++;
                if (Peek(text, i, end) == '@') i++;
                if (i < end && text[i] is '`' or '\'' or '"')
                {
                    var (stop, _) = ScanQuoted(text, i + 1, end, text[i]);
                    i = stop;
                }
                else
                    while (i < end && (IsWordChar(text[i]) || text[i] == '.')) i++;
                emit(new SqlToken(SqlTokenKind.Variable, tokenStart, i - tokenStart));
                continue;
            }

            switch (c)
            {
                case ',': emit(new SqlToken(SqlTokenKind.Comma, i++, 1)); continue;
                case ';': emit(new SqlToken(SqlTokenKind.Semicolon, i++, 1)); continue;
                case '(': emit(new SqlToken(SqlTokenKind.OpenParen, i++, 1)); continue;
                case ')': emit(new SqlToken(SqlTokenKind.CloseParen, i++, 1)); continue;
                case '.': emit(new SqlToken(SqlTokenKind.Dot, i++, 1)); continue;
                case '?': emit(new SqlToken(SqlTokenKind.Placeholder, i++, 1)); continue;
            }

            if (IsOperatorChar(c))
            {
                i++;
                // two/three char operators: <= >= <> != <=> := || && << >> ->  ->>
                while (i < end && i - tokenStart < 3 && IsOperatorChar(text[i]) && IsKnownOperator(text.AsSpan(tokenStart, i - tokenStart + 1)))
                    i++;
                emit(new SqlToken(SqlTokenKind.Operator, tokenStart, i - tokenStart));
                continue;
            }

            emit(new SqlToken(SqlTokenKind.Unknown, i++, 1));
        }
        return SqlLexState.Normal;
    }

    private static char Peek(string text, int i, int end) => i < end ? text[i] : '\0';

    // "--" starts a comment only when followed by whitespace or a control character (or the end).
    private static bool IsDashCommentFollower(char c) => c == '\0' || char.IsWhiteSpace(c) || char.IsControl(c);

    public static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '$' || c > 0x7F;

    private static bool IsWordStartOrDigit(char c) => IsWordChar(c);

    private static bool IsOperatorChar(char c) => c is '=' or '<' or '>' or '!' or '|' or '&' or '+' or '-' or '*' or '/' or '%' or '^' or '~' or ':';

    private static bool IsKnownOperator(ReadOnlySpan<char> op) => op switch
    {
        "<=" or ">=" or "<>" or "!=" or "<=>" or ":=" or "||" or "&&" or "<<" or ">>" or "->" or "->>" => true,
        _ => false,
    };

    private static (int Stop, bool Closed) ScanBlockCommentEnd(string text, int i, int end)
    {
        while (i < end - 1)
        {
            if (text[i] == '*' && text[i + 1] == '/')
                return (i + 2, true);
            i++;
        }
        return (end, false);
    }

    /// <summary>From just after the opening quote: past the closing quote, honouring doubled quotes and (not for `) backslashes.</summary>
    private static (int Stop, bool Closed) ScanQuoted(string text, int i, int end, char quote)
    {
        while (i < end)
        {
            var c = text[i];
            if (c == '\\' && quote != '`')
            {
                i += 2;
                continue;
            }
            if (c == quote)
            {
                if (i + 1 < end && text[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }
                return (i + 1, true);
            }
            i++;
        }
        return (Math.Min(i, end), false);
    }
}
