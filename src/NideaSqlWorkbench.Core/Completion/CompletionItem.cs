namespace NideaSqlWorkbench.Core.Completion;

public enum CompletionKind { Keyword, Schema, Table, View, Column, Function, Procedure, Alias, Variable, DataType, Engine, Charset, Collation, Snippet, Trigger, Event }

/// <summary>One suggestion: what to show, what to insert, and how it ranks (lower first).</summary>
public sealed record CompletionItem(string Label, CompletionKind Kind, string InsertText, string Detail, int Priority);

/// <summary>The suggestions and the span of text they replace (the word being typed).</summary>
public sealed record CompletionResult(IReadOnlyList<CompletionItem> Items, int ReplaceStart, int ReplaceLength, string Prefix);
