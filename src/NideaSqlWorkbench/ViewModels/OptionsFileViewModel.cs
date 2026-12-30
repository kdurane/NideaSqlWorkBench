using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Server;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>An option in the file, and what the server runs with now.</summary>
public sealed record OptionRow(string Name, string? Value, string Running, string Note)
{
    public string ShownValue => Value ?? "(set, no value)";
}

/// <summary>
/// Options File: reads and changes the server's my.cnf files on its computer. Only the lines changed are touched, the
/// old file is kept beside it, and the change is shown before it's written. It takes effect at the next restart.
/// </summary>
public sealed partial class OptionsFileViewModel : ServerMachinePage
{
    private string _onDisk = "";
    private Dictionary<string, (string Value, string Comment)> _known = [with(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Options the server takes that aren't variables.</summary>
    private static readonly HashSet<string> NotVariables = [with(StringComparer.OrdinalIgnoreCase),
        "user", "log_bin", "plugin_load", "plugin_load_add", "symbolic_links", "character_set_client_handshake", "ssl", "console", "chroot", "init_rpl_role",
        "log_isam", "memlock", "transaction_isolation", "transaction_read_only", "tc_heuristic_recover", "gdb", "language", "wsrep_new_cluster", "log_warnings", "includedir"];

    public OptionsFileViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Options File") => _ = Load();

    public ObservableCollection<string> Files { get; } = [];
    public ObservableCollection<string> Sections { get; } = [];
    public ObservableCollection<OptionRow> Options { get; } = [];

    /// <summary>Names to complete when adding one.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> KnownNames { get; set; } = [];

    [ObservableProperty]
    public partial string? File { get; set; }

    [ObservableProperty]
    public partial string? Section { get; set; }

    [ObservableProperty]
    public partial OptionRow? Selected { get; set; }

    [ObservableProperty]
    public partial string EditName { get; set; } = "";

    [ObservableProperty]
    public partial string EditValue { get; set; } = "";

    [ObservableProperty]
    public partial string Description { get; set; } = "";

    /// <summary>The whole file, as edited (either way: here or with the boxes).</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = "";

    public bool HasChanges => Text.ReplaceLineEndings("\n") != _onDisk.ReplaceLineEndings("\n");

    partial void OnTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasChanges));
        ShowOptions();
    }

    partial void OnSectionChanged(string? value) => ShowOptions();

    partial void OnSelectedChanged(OptionRow? value)
    {
        if (value is null) return;
        EditName = value.Name;
        EditValue = value.Value ?? "";
    }

    partial void OnEditNameChanged(string value) =>
        Description = _known.TryGetValue(Plain(value), out var k) ? $"{k.Comment}\nRunning now: {k.Value}" : "";

    private static string Plain(string name) => name.Trim().Replace('-', '_');

    private string _shownFile = "";

    partial void OnFileChanged(string? value)
    {
        if (value is not null && value != _shownFile && !_loading) _ = SwitchFileAsync(value);
    }

    private bool _loading;

    private async Task SwitchFileAsync(string file)
    {
        if (HasChanges && !await Shell.Dialogs.ConfirmAsync("Options File", $"{_shownFile} has changes that aren't saved. Lose them?", "Lose changes"))
        {
            _loading = true;
            File = _shownFile;
            _loading = false;
            return;
        }
        await WorkAsync($"Reading {file}…", () => ReadAsync(file));
    }

    [RelayCommand]
    private async Task Load()
    {
        if (HasChanges && !await Shell.Dialogs.ConfirmAsync("Options File", "Read the file again and lose the changes that aren't saved?", "Reload")) return;
        await WorkAsync("Looking for the server's options files…", async () =>
        {
            await LoadVariablesAsync();
            var machine = await MachineAsync();
            var files = await machine.OptionFilesAsync(ClosedToken);
            if (files.Count == 0) throw new InvalidOperationException($"No options files were found on {machine.Name} in the usual places.");
            var keep = File;
            _loading = true;
            Files.Clear();
            foreach (var f in files) Files.Add(f);
            // the file with the server's own section, unless one was open
            string? first = keep is not null && files.Contains(keep) ? keep : null;
            foreach (var f in files)
            {
                if (first is not null) break;
                if (OptionFile.Parse(await machine.ReadAsync(f, ClosedToken)).Sections.Any(s => IsServerSection(s) && s != "server")) first = f;
            }
            File = first ?? files[0];
            _loading = false;
            await ReadAsync(File);
        });
        _loading = false;
    }

    private async Task LoadVariablesAsync()
    {
        try
        {
            var rows = await Conn.Meta.QueryAsync("SELECT VARIABLE_NAME, GLOBAL_VALUE, VARIABLE_COMMENT FROM information_schema.SYSTEM_VARIABLES WHERE VARIABLE_SCOPE <> 'SESSION ONLY'");
            _known = rows.ToDictionary(r => ((string)r[0]!).ToLowerInvariant(), r => (r[1]?.ToString() ?? "NULL", r[2]?.ToString() ?? ""), StringComparer.OrdinalIgnoreCase);
        }
        catch (MySqlConnector.MySqlException)
        {
            // MySQL has no such table
            var rows = await Conn.Meta.QueryAsync("SHOW GLOBAL VARIABLES");
            _known = rows.ToDictionary(r => ((string)r[0]!).ToLowerInvariant(), r => (r[1]?.ToString() ?? "", ""), StringComparer.OrdinalIgnoreCase);
        }
        KnownNames = [.. _known.Keys.Order()];
    }

    private async Task ReadAsync(string file)
    {
        var machine = await MachineAsync();
        var text = await machine.ReadAsync(file, ClosedToken);
        _shownFile = file;
        _onDisk = text;
        Text = text;
        OnPropertyChanged(nameof(HasChanges));
        var sections = OptionFile.Parse(text).Sections;
        Sections.Clear();
        foreach (var s in sections.Union(["mysqld"])) Sections.Add(s);
        Section = Sections.FirstOrDefault(s => IsServerSection(s) && OptionFile.Parse(text).Options(s).Count > 0) ?? "mysqld";
        ShowOptions();
        Status = $"{file} on {machine.Name}";
    }

    /// <summary>Sections the server itself reads (the others are for clients and tools).</summary>
    public static bool IsServerSection(string s) => s is "mysqld" or "server" or "mariadbd" or "mariadb" or "galera" || s.StartsWith("mysqld-", StringComparison.Ordinal) || s.StartsWith("mariadb-", StringComparison.Ordinal) || s.StartsWith("mariadbd-", StringComparison.Ordinal);

    private void ShowOptions()
    {
        var name = Selected?.Name;
        Options.Clear();
        if (Section is not { } section) return;
        var server = IsServerSection(section);
        foreach (var (option, value) in OptionFile.Parse(Text).Options(section))
        {
            var key = Plain(option);
            var known = _known.TryGetValue(key, out var k);
            Options.Add(new(option, value, server && known ? k.Value : "", server && !known ? Unknown(key) : ""));
        }
        Selected = Options.FirstOrDefault(o => o.Name == name);
    }

    private string Unknown(string key)
    {
        if (_known.Count == 0 || NotVariables.Contains(key)) return "";
        foreach (var prefix in new[] { "skip_", "loose_", "enable_", "disable_", "maximum_" })
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "";
        // the server takes a shortened name if it's the start of only one
        if (_known.Keys.Count(n => n.StartsWith(key, StringComparison.OrdinalIgnoreCase)) == 1) return "";
        return "Not an option this server is known to have. A wrong name stops it from starting.";
    }

    [RelayCommand]
    private void SetOption()
    {
        if (Section is not { } section || EditName.Trim().Length == 0) return;
        Error = "";
        try
        {
            var f = OptionFile.Parse(Text);
            // the name as the file has it, if it's there
            var name = f.Options(section).Select(o => o.Name).LastOrDefault(n => Plain(n).Equals(Plain(EditName), StringComparison.OrdinalIgnoreCase)) ?? EditName.Trim();
            f.Set(section, name, EditValue.Trim().Length == 0 && Plain(name).StartsWith("skip_", StringComparison.OrdinalIgnoreCase) ? null : EditValue);
            Text = f.ToString();
            Selected = Options.LastOrDefault(o => o.Name == name);
        }
        catch (ArgumentException e) { Error = e.Message; }
    }

    [RelayCommand]
    private void RemoveOption()
    {
        if (Section is not { } section || Selected is not { } row) return;
        var f = OptionFile.Parse(Text);
        f.Remove(section, row.Name);
        Text = f.ToString();
    }

    /// <summary>The lines that go and come, for the confirmation.</summary>
    public static string Changes(string old, string now)
    {
        var a = old.ReplaceLineEndings("\n").Split('\n');
        var b = now.ReplaceLineEndings("\n").Split('\n');
        // longest common run of lines; options files are short
        var len = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                len[i, j] = a[i] == b[j] ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);
        var lines = new List<string>();
        for (int i = 0, j = 0; i < a.Length || j < b.Length;)
        {
            if (i < a.Length && j < b.Length && a[i] == b[j]) { i++; j++; }
            else if (j == b.Length || (i < a.Length && len[i + 1, j] >= len[i, j + 1])) lines.Add("- " + a[i++]);
            else lines.Add("+ " + b[j++]);
        }
        return string.Join('\n', lines);
    }

    [RelayCommand]
    private async Task Save()
    {
        if (IsBusy || !HasChanges) return;
        // the editor writes \n: a file with \r\n keeps them
        var text = _onDisk.Contains("\r\n") ? Text.ReplaceLineEndings("\r\n") : Text.ReplaceLineEndings("\n");
        var doubtful = Sections.Where(IsServerSection).SelectMany(s => OptionFile.Parse(text).Options(s)).Select(o => o.Name).Where(n => Unknown(Plain(n)).Length > 0).Distinct().ToList();
        var warn = doubtful.Count == 0 ? "" : $"\n\nCHECK THE SPELLING of {string.Join(", ", doubtful)}: this server isn't known to have {(doubtful.Count == 1 ? "it" : "them")}, and a wrong name stops it from starting.";
        if (!await Shell.Dialogs.ConfirmAsync("Save Options File",
                $"Write these changes to {_shownFile} on the computer of {Conn.Where}? The old file is kept beside it. They take effect when the server is restarted.{warn}", "Save", Changes(_onDisk, text)))
            return;
        await WorkAsync("Saving…", async () =>
        {
            var machine = await MachineAsync();
            var backup = await machine.WriteAsync(_shownFile, text, _onDisk, ClosedToken);
            _onDisk = text;
            Text = text;
            OnPropertyChanged(nameof(HasChanges));
            Status = $"Saved. The old file is {backup}. Restart the server for it to take effect.";
            Shell.Output.Add(Conn.Name, $"Save {_shownFile}", $"Saved on {machine.Name}; the old file is {backup}", OutputStatus.Ok);
        });
    }

    protected override string? RunningWork => IsBusy ? "Work on the options file" : null;

    public override async Task<bool> ConfirmCloseAsync() =>
        await base.ConfirmCloseAsync() && (!HasChanges || await Shell.Dialogs.ConfirmAsync("Unsaved changes", $"{_shownFile} has changes that aren't saved. Close and lose them?", "Close"));
}
