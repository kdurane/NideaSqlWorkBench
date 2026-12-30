using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NideaSqlWorkbench.Controls;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class NavigatorView : UserControl
{
    public NavigatorView()
    {
        InitializeComponent();
        foreach (var tree in new[] { SchemaTree, AdminTree })
        {
            tree.DoubleTapped += (_, e) => Activate(tree, e);
            tree.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) Activate(tree, e);
            };
        }
        AdminTree.Tapped += (_, e) => Activate(AdminTree, e);
        // as in Workbench: a double click on a schema makes it the default schema (the arrow still opens it)
        SchemaTree.ExpandsOnDoubleClick = n => n is not NavNode { Kind: NavKind.Schema };
        SchemaTree.ContextRequested += OnContextRequested;
    }

    private NavigatorViewModel? Vm => DataContext as NavigatorViewModel;

    private void Activate(FlatTreeView tree, RoutedEventArgs e)
    {
        if (tree.SelectedItem is NavNode node && Vm is { } vm && (node.Kind is not (NavKind.AdminSection or NavKind.Message)))
        {
            vm.ActivateCommand.Execute(node);
            e.Handled = true;
        }
    }

    /// <summary>The right-click menu, built for the kind of object clicked (as Workbench's navigator does).</summary>
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var node = vm.SelectedNode;
        var items = new List<Control>();

        MenuItem Item(string header, System.Windows.Input.ICommand command, object? parameter = null) =>
            new() { Header = header, Command = command, CommandParameter = parameter ?? node };

        switch (node?.Kind)
        {
            case NavKind.Schema:
                items.Add(Item("Set as Default Schema", vm.SetDefaultSchemaCommand));
                var create = new MenuItem { Header = "Create" };
                create.Items.Add(Item("Table…", vm.CreateTableCommand));
                create.Items.Add(Item("View…", vm.CreateNewCommand, "VIEW"));
                create.Items.Add(Item("Stored Procedure…", vm.CreateNewCommand, "PROCEDURE"));
                create.Items.Add(Item("Function…", vm.CreateNewCommand, "FUNCTION"));
                create.Items.Add(Item("Event…", vm.CreateNewCommand, "EVENT"));
                items.Add(create);
                items.Add(new Separator());
                items.Add(Item("Copy Name", vm.CopyNameCommand));
                items.Add(Item("Copy CREATE Statement", vm.CopyCreateCommand));
                items.Add(Item("Send CREATE Statement to SQL Editor", vm.SendCreateCommand));
                items.Add(new Separator());
                items.Add(Item("Table Data Import…", vm.TableDataImportCommand));
                items.Add(Item("Dump Schema…", vm.DumpSchemaCommand));
                items.Add(Item("Search Table Data…", vm.SearchSchemaCommand));
                items.Add(Item("Compare With…", vm.CompareSchemaCommand));
                items.Add(Item("Copy Schema…", vm.CopySchemaCommand));
                items.Add(new Separator());
                items.Add(Item("Alter Schema…", vm.AlterSchemaCommand));
                items.Add(Item("Drop Schema…", vm.DropCommand));
                break;
            case NavKind.Table:
                items.Add(Item("Select Rows", vm.SelectRowsCommand));
                items.Add(Item("Table Inspector", vm.InspectTableCommand));
                items.Add(Item("Alter Table…", vm.AlterTableCommand));
                items.Add(new Separator());
                items.Add(Item("Copy Name", vm.CopyNameCommand));
                items.Add(Item("Copy CREATE Statement", vm.CopyCreateCommand));
                var send = new MenuItem { Header = "Send to SQL Editor" };
                send.Items.Add(Item("SELECT All Statement", vm.SendSelectCommand));
                send.Items.Add(Item("INSERT Statement", vm.SendInsertCommand));
                send.Items.Add(Item("UPDATE Statement", vm.SendUpdateCommand));
                send.Items.Add(Item("CREATE Statement", vm.SendCreateCommand));
                items.Add(send);
                items.Add(new Separator());
                items.Add(Item("Table Data Import…", vm.TableDataImportCommand));
                items.Add(Item("Table Data Export…", vm.TableDataExportCommand));
                items.Add(new Separator());
                items.Add(Item("Create Table…", vm.CreateTableCommand));
                items.Add(Item("Create Trigger…", vm.CreateObjectCommand));
                items.Add(Item("Truncate Table…", vm.TruncateCommand));
                items.Add(Item("Drop Table…", vm.DropCommand));
                break;
            case NavKind.View:
                items.Add(Item("Select Rows", vm.SelectRowsCommand));
                items.Add(Item("Alter View…", vm.EditObjectCommand));
                items.Add(Item("Table Inspector", vm.InspectTableCommand));
                items.Add(new Separator());
                items.Add(Item("Copy Name", vm.CopyNameCommand));
                items.Add(Item("Copy CREATE Statement", vm.CopyCreateCommand));
                items.Add(Item("Send CREATE Statement to SQL Editor", vm.SendCreateCommand));
                items.Add(Item("Table Data Export…", vm.TableDataExportCommand));
                items.Add(new Separator());
                items.Add(Item("Drop View…", vm.DropCommand));
                break;
            case NavKind.Procedure or NavKind.Function or NavKind.Trigger or NavKind.Event or NavKind.Sequence:
                if (node.Kind != NavKind.Sequence) items.Add(Item("Alter…", vm.EditObjectCommand));
                items.Add(Item("Copy Name", vm.CopyNameCommand));
                items.Add(Item("Copy CREATE Statement", vm.CopyCreateCommand));
                items.Add(Item("Send CREATE Statement to SQL Editor", vm.SendCreateCommand));
                if (node.Kind == NavKind.Sequence) items.Add(Item("Select Rows", vm.SelectRowsCommand));
                items.Add(new Separator());
                items.Add(Item("Drop…", vm.DropCommand));
                break;
            case NavKind.TablesFolder:
                items.Add(Item("Create Table…", vm.CreateTableCommand));
                items.Add(Item("Table Data Import…", vm.TableDataImportCommand));
                break;
            case NavKind.ViewsFolder:
                items.Add(Item("Create View…", vm.CreateObjectCommand));
                break;
            case NavKind.ProceduresFolder:
                items.Add(Item("Create Stored Procedure…", vm.CreateObjectCommand));
                break;
            case NavKind.FunctionsFolder:
                items.Add(Item("Create Function…", vm.CreateObjectCommand));
                break;
            case NavKind.EventsFolder:
                items.Add(Item("Create Event…", vm.CreateObjectCommand));
                break;
            case NavKind.TriggersFolder:
                items.Add(Item("Create Trigger…", vm.CreateObjectCommand));
                break;
        }
        if (items.Count > 0) items.Add(new Separator());
        items.Add(Item("Refresh All", vm.RefreshCommand));
        items.Add(Item("Create Schema…", vm.CreateSchemaCommand));

        var menu = new ContextMenu { ItemsSource = items };
        menu.Open(SchemaTree);
        e.Handled = true;
    }
}
