namespace NideaSqlWorkbench.Core.Completion;

/// <summary>A table named in a statement (FROM t AS a, JOIN s.t, UPDATE t...), with its alias if it has one.</summary>
public sealed record TableReference(string? Schema, string Table, string? Alias, bool IsDerived = false)
{
    public string VisibleName => Alias ?? Table;
}
