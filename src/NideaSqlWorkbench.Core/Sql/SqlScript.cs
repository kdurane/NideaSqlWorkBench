using System.Text;

namespace NideaSqlWorkbench.Core.Sql;

/// <summary>One statement found in a script: its text (without the delimiter), where it sits, and its first line (1-based).</summary>
public sealed record SqlStatement(string Text, int Start, int End, int Line)
{
    /// <summary>The first word, upper case ("SELECT", "CREATE"...), or "" if it doesn't start with a word.</summary>
    public string Verb { get; } = FirstWord(Text);

    private static string FirstWord(string text)
    {
        var tokens = SqlLexer.Tokenize(text);
        foreach (var token in tokens)
        {
            if (token.IsTrivia || token.Kind == SqlTokenKind.OpenParen) continue;
            return token.Kind == SqlTokenKind.Word ? token.Text(text).ToUpperInvariant() : "";
        }
        return "";
    }
}

/// <summary>
/// Splits a script into statements on ';' (or the current DELIMITER), ignoring delimiters inside strings, quoted names
/// and comments. "DELIMITER x" lines are a client command, as in the mysql client: they change the delimiter and aren't
/// statements. One pass, line by line, so it also streams (<see cref="ReadStatements"/>) for restoring big dump files.
/// </summary>
/// <c>backslashEscapes</c> false is for a session with NO_BACKSLASH_ESCAPES, where '\' is an ordinary character in
/// strings ('C:\' is a whole string): read the default way, the string would run on and swallow the next statements.
public static class SqlScript
{
    public static List<SqlStatement> Split(string script, bool backslashEscapes = true)
    {
        var result = new List<SqlStatement>();
        var splitter = new Splitter(result.Add, backslashEscapes);
        var pos = 0;
        while (pos < script.Length)
        {
            var nl = script.IndexOf('\n', pos);
            var lineEnd = nl < 0 ? script.Length : nl + 1;
            splitter.FeedLine(script.AsSpan(pos, lineEnd - pos), pos);
            pos = lineEnd;
        }
        splitter.Finish();
        return result;
    }

    /// <summary>Streams statements from a reader (offsets count characters read).</summary>
    public static IEnumerable<SqlStatement> ReadStatements(TextReader reader, bool backslashEscapes = true)
    {
        var pending = new Queue<SqlStatement>();
        var splitter = new Splitter(pending.Enqueue, backslashEscapes);
        var pos = 0;
        var line = new StringBuilder();
        while (true)
        {
            line.Clear();
            int c;
            while ((c = reader.Read()) >= 0)
            {
                line.Append((char)c);
                if (c == '\n') break;
            }
            if (line.Length == 0) break;
            var text = line.ToString();
            splitter.FeedLine(text, pos);
            pos += text.Length;
            while (pending.Count > 0) yield return pending.Dequeue();
        }
        splitter.Finish();
        while (pending.Count > 0) yield return pending.Dequeue();
    }

    /// <summary>The statement the caret is in, or the one just before it when it's between statements.</summary>
    public static SqlStatement? StatementAt(string script, int offset, bool backslashEscapes = true)
    {
        SqlStatement? before = null;
        foreach (var s in Split(script, backslashEscapes))
        {
            if (offset >= s.Start && offset <= s.End + 1) return s;   // +1: just after the ';'
            if (s.Start > offset) return before ?? s;
            before = s;
        }
        return before;
    }

    private sealed class Splitter(Action<SqlStatement> emit, bool backslashEscapes)
    {
        private enum State { Normal, Single, Double, Backtick, BlockComment }

        private readonly StringBuilder _text = new();
        private string _delimiter = ";";
        private State _state;
        private int _start = -1;       // offset of the statement's first non-blank character
        private int _startLine;
        private int _line;             // 0-based line being fed
        private bool _hasContent;      // anything but blanks/comments so far

        public void FeedLine(ReadOnlySpan<char> line, int offset)
        {
            _line++;
            if (_state == State.Normal && !_hasContent && TryDelimiterCommand(line, out var newDelimiter))
            {
                Flush();   // drops pure comments before it
                _delimiter = newDelimiter;
                return;
            }

            var segStart = 0;
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                switch (_state)
                {
                    case State.Single or State.Double:
                        if (c == '\\' && backslashEscapes) { i++; continue; }
                        if (c == (_state == State.Single ? '\'' : '"'))
                        {
                            if (i + 1 < line.Length && line[i + 1] == c) { i++; continue; }
                            _state = State.Normal;
                        }
                        continue;
                    case State.Backtick:
                        if (c == '`')
                        {
                            if (i + 1 < line.Length && line[i + 1] == '`') { i++; continue; }
                            _state = State.Normal;
                        }
                        continue;
                    case State.BlockComment:
                        if (c == '*' && i + 1 < line.Length && line[i + 1] == '/') { i++; _state = State.Normal; }
                        continue;
                }

                // Normal
                if (Matches(line, i, _delimiter))
                {
                    Append(line[segStart..i], offset + segStart);
                    Flush();
                    i += _delimiter.Length - 1;
                    segStart = i + 1;
                    continue;
                }
                switch (c)
                {
                    case '\'': _state = State.Single; Mark(offset + i); break;
                    case '"': _state = State.Double; Mark(offset + i); break;
                    case '`': _state = State.Backtick; Mark(offset + i); break;
                    case '#':
                        i = line.Length;   // rest of line is a comment
                        continue;
                    case '-' when i + 1 < line.Length && line[i + 1] == '-' && (i + 2 >= line.Length || char.IsWhiteSpace(line[i + 2]) || char.IsControl(line[i + 2])):
                        i = line.Length;
                        continue;
                    case '/' when i + 1 < line.Length && line[i + 1] == '*':
                        var executable = i + 2 < line.Length && (line[i + 2] == '!' || (line[i + 2] == 'M' && i + 3 < line.Length && line[i + 3] == '!'));
                        if (executable) Mark(offset + i);
                        _state = State.BlockComment;
                        i++;
                        break;
                    default:
                        if (!char.IsWhiteSpace(c)) Mark(offset + i);
                        break;
                }
            }
            Append(line[segStart..], offset + segStart);
        }

        public void Finish() => Flush();

        private void Mark(int offset)
        {
            if (_hasContent) return;
            _hasContent = true;
            _start = offset;
            _startLine = _line;
        }

        private int _textStart = -1;   // offset of _text[0]

        private void Append(ReadOnlySpan<char> segment, int offset)
        {
            if (segment.IsEmpty) return;
            if (_text.Length == 0) _textStart = offset;
            _text.Append(segment);
        }

        private void Flush()
        {
            if (_hasContent && _start >= _textStart && _textStart >= 0)
            {
                var text = _text.ToString(_start - _textStart, _text.Length - (_start - _textStart)).TrimEnd();
                emit(new SqlStatement(text, _start, _start + text.Length, _startLine));
            }
            _text.Clear();
            _textStart = -1;
            _hasContent = false;
            _start = -1;
        }

        private static bool Matches(ReadOnlySpan<char> line, int i, string delimiter) =>
            i + delimiter.Length <= line.Length && line.Slice(i, delimiter.Length).SequenceEqual(delimiter);

        private static bool TryDelimiterCommand(ReadOnlySpan<char> line, out string delimiter)
        {
            delimiter = "";
            var s = line.TrimStart();
            if (s.Length < 11 || !s[..9].Equals("DELIMITER", StringComparison.OrdinalIgnoreCase) || (s[9] != ' ' && s[9] != '\t'))
                return false;
            var rest = s[10..].Trim();
            var space = rest.IndexOfAny(' ', '\t');
            if (space >= 0) rest = rest[..space];
            if (rest.IsEmpty) return false;
            delimiter = rest.ToString();
            return true;
        }
    }
}
