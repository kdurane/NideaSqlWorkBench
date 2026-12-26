using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

public sealed record InfoLine(string Label, string Value);

/// <summary>The Information panel under the navigator: facts about the selected object.</summary>
public sealed partial class InformationViewModel : ObservableObject
{
    public InformationViewModel(NavigatorViewModel navigator)
    {
        navigator.SelectionChanged += (node, conn) => _ = ShowAsync(node, conn);
    }

    [ObservableProperty]
    public partial string Heading { get; set; } = "No object selected";

    [ObservableProperty]
    public partial string Kind { get; set; } = "";
    public ObservableCollection<InfoLine> Lines { get; } = [];

    private async Task ShowAsync(NavNode? node, ServerConnection? conn)
    {
        Lines.Clear();
        if (node is null || conn is null)
        {
            Heading = "No object selected";
            Kind = "";
            return;
        }
        Heading = node.Text;
        Kind = node.Kind.ToString();
        try
        {
            switch (node.Kind)
            {
                case NavKind.Schema:
                    {
                        Kind = "Schema";
                        var s = await conn.Schemas.GetSchemaAsync(node.Schema);
                        Lines.Add(new("Tables", s.BaseTables.Count().ToString()));
                        Lines.Add(new("Views", s.Views.Count().ToString()));
                        Lines.Add(new("Procedures", s.Routines.Count(r => !r.IsFunction).ToString()));
                        Lines.Add(new("Functions", s.Routines.Count(r => r.IsFunction).ToString()));
                        var size = s.Tables.Sum(t => (t.DataLength ?? 0) + (t.IndexLength ?? 0));
                        Lines.Add(new("Size (approx.)", ValueFormatter.FormatSize(size)));
                        break;
                    }
                case NavKind.Table or NavKind.View or NavKind.Sequence:
                    {
                        Kind = node.Kind == NavKind.View ? "View" : node.Kind == NavKind.Sequence ? "Sequence" : "Table";
                        var s = await conn.Schemas.GetSchemaAsync(node.Schema);
                        if (s.FindTable(node.Table!) is not { } t) break;
                        if (t.Engine.Length > 0) Lines.Add(new("Engine", t.Engine));
                        if (t.Rows is { } rows) Lines.Add(new("Rows (approx.)", rows.ToString("N0")));
                        if (t.DataLength is { } dl) Lines.Add(new("Data", ValueFormatter.FormatSize(dl)));
                        if (t.IndexLength is { } il) Lines.Add(new("Indexes", ValueFormatter.FormatSize(il)));
                        if (t.AutoIncrement is { } ai) Lines.Add(new("Auto increment", ai.ToString()));
                        if (t.Collation.Length > 0) Lines.Add(new("Collation", t.Collation));
                        if (t.RowFormat.Length > 0) Lines.Add(new("Row format", t.RowFormat));
                        if (t.Created is { } c) Lines.Add(new("Created", c.ToString("yyyy-MM-dd HH:mm:ss")));
                        if (t.Updated is { } u) Lines.Add(new("Updated", u.ToString("yyyy-MM-dd HH:mm:ss")));
                        if (t.Comment.Length > 0) Lines.Add(new("Comment", t.Comment));
                        Lines.Add(new("Columns", ""));
                        foreach (var col in t.Columns)
                            Lines.Add(new("  " + col.Name, col.ColumnType + (col.IsPrimaryKey ? " PK" : "") + (col.Nullable ? "" : " NN")));
                        break;
                    }
                case NavKind.Column:
                    {
                        Kind = "Column";
                        Lines.Add(new("Type", node.Detail));
                        if (node.IsKey) Lines.Add(new("Key", "Primary key"));
                        if (node.ToolTip.Length > 0) Lines.Add(new("Comment", node.ToolTip));
                        break;
                    }
                case NavKind.Procedure or NavKind.Function:
                    {
                        Kind = node.Kind == NavKind.Function ? "Function" : "Stored procedure";
                        if (node.Detail.Length > 0) Lines.Add(new("Returns", node.Detail));
                        if (node.ToolTip.Length > 0) Lines.Add(new("Comment", node.ToolTip));
                        break;
                    }
                case NavKind.Index or NavKind.ForeignKey or NavKind.Trigger:
                    Lines.Add(new("Definition", node.Detail));
                    break;
                default:
                    Kind = "";
                    break;
            }
        }
        catch (Exception e)
        {
            Lines.Add(new("Error", e.Message));
        }
    }
}
