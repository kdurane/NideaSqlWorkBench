using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Views;

/// <summary>
/// Run on a stored procedure or function: a value for each parameter. Shown even when there are none, since a
/// procedure can change data and the button is one click away from the others on its row.
/// </summary>
public sealed class RoutineRunWindow : Window
{
    private readonly IReadOnlyList<RoutineParameter> _parameters;
    private readonly List<(TextBox Value, CheckBox Null)?> _inputs = [];
    private readonly TextBlock _error = new() { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    public RoutineRunWindow(string schema, string name, bool isFunction, IReadOnlyList<RoutineParameter> parameters)
    {
        _parameters = parameters;
        Title = isFunction ? "Run Function" : "Run Stored Procedure";
        Width = 680;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var form = new Grid { Classes = { "form" }, ColumnDefinitions = ColumnDefinitions.Parse("Auto,Auto,*,Auto") };
        void Add(Control c, int row, int column)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            form.Children.Add(c);
        }
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            form.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Add(new TextBlock { Text = p.Name, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, [ToolTip.TipProperty] = p.Name }, i, 0);
            var type = p.Mode == "INOUT" ? "in/out, " + p.Type : p.Type;
            Add(new TextBlock { Text = type, Classes = { "muted" }, MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis, [ToolTip.TipProperty] = type }, i, 1);
            if (!p.TakesValue)
            {
                Add(new TextBlock { Text = "Output, shown in the results", Classes = { "muted" }, [Grid.ColumnSpanProperty] = 2 }, i, 2);
                _inputs.Add(null);
                continue;
            }
            var value = new TextBox();
            var isNull = new CheckBox { Content = "NULL", IsChecked = true, Margin = new Thickness(10, 0, 0, 0) };
            value.TextChanged += (_, _) =>
            {
                // emptied: NULL again, except for text, where nothing is a value too
                if (!string.IsNullOrEmpty(value.Text)) isNull.IsChecked = false;
                else if (!p.IsText) isNull.IsChecked = true;
            };
            Add(value, i, 2);
            Add(isNull, i, 3);
            _inputs.Add((value, isNull));
        }

        var ok = new Button { Content = "Run", IsDefault = true, Classes = { "dialog", "accent" } };
        ok.Click += (_, _) => { if (TryAccept()) Close(true); };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "dialog" } };
        cancel.Click += (_, _) => Close(false);

        var takesValues = parameters.Any(p => p.TakesValue);
        Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 10,
            Children =
            {
                new TextBlock { Text = $"{schema}.{name}", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new ScrollViewer { MaxHeight = 420, Content = form, IsVisible = parameters.Count > 0 },
                new TextBlock
                {
                    Classes = { "muted" }, TextWrapping = TextWrapping.Wrap,
                    Text = takesValues ? @"Type values without quotes. For an expression, start with \func, like \func NOW(). For empty text, untick NULL."
                        : "It takes no values.",
                },
                _error,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { ok, cancel } },
            },
        };
        WindowTitleBar.Apply(this, captionButtons: false);
        Opened += (_, _) => ((Control?)_inputs.FirstOrDefault(i => i is not null)?.Value ?? ok).Focus();
    }

    /// <summary>The values as SQL, one per parameter, once accepted.</summary>
    public IReadOnlyList<string> Values { get; private set; } = [];

    /// <summary>Reads the values; false (saying why, and putting the cursor there) if one can't be used.</summary>
    public bool TryAccept()
    {
        var values = new List<string>();
        for (var i = 0; i < _parameters.Count; i++)
        {
            var typed = _inputs[i] is { } input && input.Null.IsChecked != true ? input.Value.Text ?? "" : null;
            if (!RoutineCall.TryValue(_parameters[i], typed, out var sql, out var error))
            {
                _error.Text = $"{_parameters[i].Name}: {error}";
                _error.IsVisible = true;
                _inputs[i]?.Value.Focus();
                return false;
            }
            values.Add(sql);
        }
        Values = values;
        return true;
    }
}
