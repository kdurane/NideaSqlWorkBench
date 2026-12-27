using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>Status and System Variables: SHOW GLOBAL STATUS / VARIABLES with a filter; system variables can be set.</summary>
public sealed partial class VariablesViewModel : AdminPageViewModel
{
    public VariablesViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Variables")
    {
        _ = Refresh();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStatus), nameof(ShowSystem))]
    public partial int TabIndex { get; set; } = 1;   // 0 status, 1 system

    public bool ShowStatus => TabIndex == 0;
    public bool ShowSystem => TabIndex == 1;
    [ObservableProperty]
    public partial ResultSetViewModel? Status { get; set; }

    [ObservableProperty]
    public partial ResultSetViewModel? System { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    /// <summary>The variable selected in the system grid (set by the view).</summary>
    public (string Name, string Value)? SelectedVariable { get; set; }

    partial void OnFilterChanged(string value)
    {
        if (Status is not null) Status.FilterText = value;
        if (System is not null) System.FilterText = value;
    }

    [RelayCommand]
    private async Task Refresh()
    {
        try
        {
            var st = await Conn.Meta.QueryTableAsync("SHOW GLOBAL STATUS");
            var sv = await Conn.Meta.QueryTableAsync("SHOW GLOBAL VARIABLES");
            if (st.Error is not null || sv.Error is not null) { Error = st.Error ?? sv.Error ?? ""; return; }
            Status = new ResultSetViewModel(st, 1, null, _ => Task.CompletedTask) { FilterText = Filter };
            System = new ResultSetViewModel(sv, 2, null, _ => Task.CompletedTask) { FilterText = Filter };
            Error = "";
        }
        catch (Exception e) { Error = e.Message; }
    }

    [RelayCommand]
    private async Task SetVariable()
    {
        if (SelectedVariable is not { } v) return;
        var value = await Shell.Dialogs.PromptAsync("Set global variable", $"New value for {v.Name} (SET GLOBAL; lost at restart unless also in the options file):", v.Value);
        if (value is null) return;
        // numbers and the keywords ON / OFF / TRUE / FALSE / DEFAULT as they are (quoted, DEFAULT would be a string value)
        var trimmed = value.Trim();
        var literal = double.TryParse(trimmed, global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out _) ||
                      trimmed.ToUpperInvariant() is "ON" or "OFF" or "TRUE" or "FALSE" or "DEFAULT"
            ? trimmed : SqlQuote.String(value);
        var sql = $"SET GLOBAL {v.Name} = {literal}";
        try
        {
            await Conn.Meta.ExecuteAsync(sql);
            Shell.Output.Add(Conn.Name, sql, "OK", OutputStatus.Ok);
            await Refresh();
        }
        catch (Exception e) { await Shell.Dialogs.ShowErrorAsync("Set variable", e.Message); }
    }
}
