using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Schema;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>A named partition in the table editor.</summary>
public sealed partial class PartitionRow : ObservableObject
{
    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Values { get; set; } = "";

    [ObservableProperty]
    public partial string Comment { get; set; } = "";
}

/// <summary>
/// The Partitioning tab of the table editor: how the table is split, in boxes when they can hold it, else (system
/// versioning, named subpartitions…) as the PARTITION BY text itself.
/// </summary>
public sealed partial class PartitionEditorViewModel : ObservableObject
{
    private string _loaded = "";

    public ObservableCollection<PartitionRow> Partitions { get; } = [];
    public static string[] Methods => PartitionScheme.Methods;
    public static string[] SubMethods => PartitionScheme.SubMethods;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBoxes), nameof(ShowText), nameof(ShowPartitions), nameof(ShowCount))]
    public partial bool Enabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBoxes), nameof(ShowText), nameof(ShowPartitions), nameof(ShowCount))]
    public partial bool AsText { get; set; }

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPartitions), nameof(ShowCount), nameof(ExpressionHint), nameof(ValuesHint))]
    public partial string Method { get; set; } = "RANGE";

    [ObservableProperty]
    public partial string Expression { get; set; } = "";

    [ObservableProperty]
    public partial int Count { get; set; } = 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSub))]
    public partial string SubMethod { get; set; } = "";

    [ObservableProperty]
    public partial string SubExpression { get; set; } = "";

    [ObservableProperty]
    public partial int SubCount { get; set; } = 2;

    [ObservableProperty]
    public partial PartitionRow? Selected { get; set; }

    /// <summary>Why switching to boxes wasn't possible.</summary>
    [ObservableProperty]
    public partial string Note { get; set; } = "";

    public bool ShowBoxes => Enabled && !AsText;
    public bool ShowText => Enabled && AsText;
    private bool Named => Method.StartsWith("RANGE") || Method.StartsWith("LIST");
    public bool ShowPartitions => ShowBoxes && (Named || Partitions.Count > 0);
    public bool ShowCount => ShowBoxes && !Named && Partitions.Count == 0;
    public bool HasSub => SubMethod.Length > 0;
    public string ExpressionHint => Method switch
    {
        "RANGE" or "LIST" or "HASH" or "LINEAR HASH" => "An expression giving a whole number: YEAR(created), id",
        "KEY" or "LINEAR KEY" => "Columns (empty: the primary key)",
        _ => "Columns, separated by commas",
    };
    public string ValuesHint => Method.StartsWith("RANGE") ? "Less than (MAXVALUE: everything above)" : Method.StartsWith("LIST") ? "Values, separated by commas (DEFAULT: everything else)" : "";

    /// <summary>Shows a table's clause ("" for a table that isn't partitioned).</summary>
    public void Load(string clause)
    {
        _loaded = clause;
        Note = "";
        Show(clause);
    }

    /// <summary>Shows a clause still to be applied, over the loaded one.</summary>
    public void Edit(string clause) => Show(clause);

    private void Show(string clause)
    {
        Partitions.Clear();
        Enabled = clause.Trim().Length > 0;
        Text = clause;
        var scheme = Enabled ? PartitionScheme.Parse(clause) : null;
        AsText = Enabled && scheme is null;
        if (AsText) Note = "This partitioning has parts the boxes don't cover, so it's edited as text.";
        scheme ??= new PartitionScheme { Method = "RANGE", Count = 4 };
        Method = scheme.Method;
        Expression = scheme.Expression;
        Count = Math.Max(1, scheme.Count);
        SubMethod = scheme.SubMethod;
        SubExpression = scheme.SubExpression;
        SubCount = Math.Max(1, scheme.SubCount);
        foreach (var p in scheme.Partitions) Partitions.Add(new PartitionRow { Name = p.Name, Values = p.Values, Comment = p.Comment });
        OnPropertyChanged(nameof(ShowPartitions));
        OnPropertyChanged(nameof(ShowCount));
    }

    /// <summary>The PARTITION BY clause as edited, or "".</summary>
    public string Clause
    {
        get
        {
            if (!Enabled) return "";
            if (AsText) return Text.Trim().TrimEnd(';');
            var scheme = new PartitionScheme
            {
                Method = Method, Expression = Expression.Trim(), SubMethod = SubMethod ?? "", SubExpression = SubExpression.Trim(),
                SubCount = HasSub ? SubCount : 0, Count = ShowCount ? Count : 0,
                Partitions = [.. Partitions.Where(p => p.Name.Trim().Length > 0).Select(p => new PartitionDef(p.Name.Trim(), p.Values.Trim(), p.Comment))],
            };
            var sql = scheme.ToSql();
            return PartitionScheme.Same(sql, _loaded) ? _loaded : sql;
        }
    }

    public bool IsChanged => !PartitionScheme.Same(Clause, _loaded);

    /// <summary>The partition's name as the server has it: something can be done to its rows now.</summary>
    public bool IsOnServer(PartitionRow row) => PartitionScheme.Parse(_loaded)?.Partitions.Any(p => p.Name.Equals(row.Name.Trim(), StringComparison.OrdinalIgnoreCase)) == true;

    [RelayCommand]
    private void ToggleText()
    {
        Note = "";
        if (!AsText)
        {
            Text = Clause;
            AsText = true;
            return;
        }
        if (Text.Trim().Length > 0 && PartitionScheme.Parse(Text) is null)
        {
            Note = "This has parts the boxes don't cover (or isn't complete), so it stays as text.";
            return;
        }
        var on = Enabled;
        Show(Text);
        Enabled = on;
    }

    [RelayCommand]
    private void Add()
    {
        var n = Partitions.Count;
        while (Partitions.Any(p => p.Name.Equals($"p{n}", StringComparison.OrdinalIgnoreCase))) n++;
        var row = new PartitionRow { Name = $"p{n}" };
        Partitions.Add(row);
        Selected = row;
        OnPropertyChanged(nameof(ShowPartitions));
        OnPropertyChanged(nameof(ShowCount));
    }

    [RelayCommand]
    private void Remove()
    {
        if (Selected is not { } row) return;
        Partitions.Remove(row);
        Selected = Partitions.LastOrDefault();
    }

    [RelayCommand]
    private void MoveUp() => Move(-1);

    [RelayCommand]
    private void MoveDown() => Move(1);

    private void Move(int by)
    {
        if (Selected is not { } row) return;
        var to = Partitions.IndexOf(row) + by;
        if (to < 0 || to >= Partitions.Count) return;
        Partitions.Move(to - by, to);
        Selected = row;
    }
}
