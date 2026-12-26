namespace NideaSqlWorkbench.Core.Sql;

public enum SqlTokenKind : byte
{
    Whitespace,
    LineComment,      // -- x, # x
    BlockComment,     // /* x */
    VersionComment,   // /*! x */ and /*M! x */ (executed by the server; dumps are full of them)
    Word,             // a bare word: keyword or identifier (see SqlKeywords)
    QuotedIdentifier, // `x`
    String,           // 'x' or "x"
    Number,
    HexOrBit,         // 0x1F, x'1F', b'01'
    Variable,         // @x, @@x, @`x`
    Operator,
    Comma,
    Semicolon,
    OpenParen,
    CloseParen,
    Dot,
    Placeholder,      // ?
    Unknown,
}

/// <summary>One token: where it is in the text it was read from.</summary>
public readonly record struct SqlToken(SqlTokenKind Kind, int Start, int Length)
{
    public int End => Start + Length;

    public bool IsTrivia => Kind is SqlTokenKind.Whitespace or SqlTokenKind.LineComment or SqlTokenKind.BlockComment;

    public string Text(string source) => source.Substring(Start, Length);

    public ReadOnlySpan<char> Span(string source) => source.AsSpan(Start, Length);
}

/// <summary>
/// Where the lexer is at the end of a chunk of text, so the next line can carry on (highlighting works line by line):
/// inside a block comment, a quoted string or a quoted name that hasn't been closed yet.
/// </summary>
public enum SqlLexState : byte
{
    Normal,
    BlockComment,
    VersionComment,
    SingleQuote,
    DoubleQuote,
    Backtick,
}
