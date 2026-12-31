using System.Text.RegularExpressions;

namespace NideaSqlWorkbench.Core.Sql;

/// <summary>A routine's parameter as information_schema has it: its full type, and IN, OUT or INOUT.</summary>
public sealed record RoutineParameter(string Name, string Type, string Mode)
{
    public bool TakesValue => Mode != "OUT";
    public bool ReturnsValue => Mode is "OUT" or "INOUT";
    public bool IsText => TypeWord is "char" or "varchar" or "tinytext" or "text" or "mediumtext" or "longtext" or "enum" or "set"
        or "binary" or "varbinary" or "tinyblob" or "blob" or "mediumblob" or "longblob";

    internal bool IsNumber => TypeWord is "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or "decimal" or "numeric"
        or "float" or "double" or "real" or "bit" or "year";

    private string TypeWord => Type.Split('(', ' ')[0].ToLowerInvariant();
}

/// <summary>The script that runs a stored procedure or function with the values given for its parameters.</summary>
public static partial class RoutineCall
{
    /// <summary>
    /// What was typed for a parameter, as SQL. Null is NULL, and so is nothing typed for anything but text;
    /// "\func NOW()" is an expression, as in the grid. A number is written bare, the rest as a string.
    /// </summary>
    public static bool TryValue(RoutineParameter parameter, string? typed, out string sql, out string? error)
    {
        sql = "NULL";
        error = null;
        if (typed is null || (!parameter.IsText && string.IsNullOrWhiteSpace(typed))) return true;
        if (SqlExpression.TryParse(typed, out var expression, out error))
        {
            sql = expression!.Text;
            return true;
        }
        if (error is not null) return false;
        var trimmed = typed.Trim();
        sql = parameter.IsNumber && (Number().IsMatch(trimmed) || trimmed.ToLowerInvariant() is "true" or "false") ? trimmed : SqlQuote.Literal(typed);
        return true;
    }

    /// <summary>
    /// CALL / SELECT with the values (SQL, one per parameter; an OUT one's isn't used). OUT and INOUT parameters go
    /// through user variables, shown by a SELECT at the end.
    /// </summary>
    public static string Script(string schema, string name, bool isFunction, IReadOnlyList<RoutineParameter> parameters, IReadOnlyList<string> values)
    {
        var call = SqlQuote.Qualified(schema, name) + "(" + string.Join(", ", parameters.Select((p, i) => p.ReturnsValue ? Variable(p.Name) : values[i])) + ")";
        var returned = parameters.Where(p => p.ReturnsValue).Select(p => p.Name).ToList();
        if (returned.Count == 0) return (isFunction ? "SELECT " : "CALL ") + call + ";\n";

        var set = string.Concat(parameters.Select((p, i) => p.Mode == "INOUT" ? $"SET {Variable(p.Name)} = {values[i]};\n" : ""));
        // a function with OUT parameters can only be called from SET
        if (isFunction) returned.Insert(0, Result);
        return set + (isFunction ? $"SET {Variable(Result)} = {call};\n" : $"CALL {call};\n")
            + "SELECT " + string.Join(", ", returned.Select(r => $"{Variable(r)} AS {SqlQuote.Identifier(r)}")) + ";\n";
    }

    private const string Result = "(result)";

    private static string Variable(string name) => "@" + SqlQuote.Identifier(name);

    [GeneratedRegex(@"\A[+-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)([eE][+-]?[0-9]+)?\z")]
    private static partial Regex Number();
}
