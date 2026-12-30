using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using NideaSqlWorkbench.Controls;
using NideaSqlWorkbench.Core.Db;
using Geometry = NideaSqlWorkbench.Core.Db.Geometry;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.Views;

/// <summary>
/// Shows a value in full: as text, as bytes, and as what it holds (JSON laid out, a picture, a shape). The text or the
/// bytes can be edited when the result can, or loaded from a file.
/// </summary>
public sealed class ValueViewerWindow : Window
{
    /// <summary>Bytes the hex page shows and edits; more would take minutes to lay out.</summary>
    private const int MaxHexBytes = 256 * 1024;

    private static readonly FontFamily Mono = new("JetBrains Mono, Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");
    private readonly TextBox _text;
    private readonly TextBox _hex;
    private readonly CheckBox _null;
    private readonly TextBlock _info = new() { Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = new() { Classes = { "error" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TabControl _tabs = new() { Classes = { "results" } };
    private readonly bool _binary;
    private readonly bool _editable;
    private byte[]? _bytes;             // the value when it's bytes: as given or loaded
    private string _shownText = "", _shownHex = "";
    private readonly bool _wasNull;
    private bool _loaded;

    /// <param name="binary">The column holds bytes (BLOB, BINARY, GEOMETRY): what's loaded or edited as hex goes in as bytes.</param>
    public ValueViewerWindow(string column, object? value, bool editable, bool binary = false)
    {
        Title = $"Value: {column}";
        Width = 720;
        Height = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _binary = binary || value is byte[];
        _editable = editable;
        _wasNull = value is null;

        TextBox Box(TextWrapping wrap) => new()
        {
            AcceptsReturn = true, AcceptsTab = true, TextWrapping = wrap, IsReadOnly = !editable,
            FontFamily = Mono, VerticalContentAlignment = VerticalAlignment.Top, BorderThickness = default,
        };
        _text = Box(TextWrapping.Wrap);
        _hex = Box(TextWrapping.Wrap);
        _null = new CheckBox { Content = "NULL", IsChecked = value is null, IsEnabled = editable };
        _text.TextChanged += (_, _) => { if (_text.Text != _shownText) _null.IsChecked = false; };
        _hex.TextChanged += (_, _) => { if (_hex.Text != _shownHex) _null.IsChecked = false; };
        ShowValue(value);

        var ok = new Button { Content = editable ? "Apply" : "Close", IsDefault = !editable, Classes = { "dialog", "accent" } };
        ok.Click += (_, _) => { if (!editable) Close(false); else if (TryRead()) Close(true); };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "dialog" }, IsVisible = editable };
        cancel.Click += (_, _) => Close(false);
        var load = new Button { Content = "Load…", IsVisible = editable, Classes = { "dialog" } };
        load.Click += async (_, _) =>
        {
            if (await ResultSetView.LoadValueAsync(_binary) is not { } v) return;
            ShowValue(v);
            _loaded = true;
            _null.IsChecked = false;
        };
        var save = new Button { Content = "Save…", Classes = { "dialog" } };
        save.Click += async (_, _) =>
        {
            if (_null.IsChecked != true && TryRead()) await ResultSetView.SaveValueAsync(Bytes ?? (_binary && !Changed ? _bytes ?? [] : (object)Text), column);
        };

        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _null, load, save, ok, cancel } };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        DockPanel.SetDock(_info, Avalonia.Controls.Dock.Left);
        bottom.Children.Add(buttons);
        bottom.Children.Add(_info);
        bottom.Children.Add(_error);
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, Avalonia.Controls.Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(_tabs);
        Content = root;
        WindowTitleBar.Apply(this, captionButtons: true);
    }

    private void ShowValue(object? value)
    {
        _bytes = value as byte[];
        _text.Text = _shownText = value is null ? "" : ValueFormatter.FormatFull(value);
        // a TextBox may tidy what it's given (line ends): compare with what it really holds
        _shownText = _text.Text ?? "";
        _info.Text = value switch
        {
            null => "NULL",
            byte[] b => $"{b.Length:N0} bytes",
            string s => $"{s.Length:N0} characters",
            _ => value.GetType().Name,
        };
        var pages = new List<TabItem>();
        void Page(string title, Control content) => pages.Add(new TabItem { Header = title, Content = content });
        if (_bytes is { } bytes && Geometry.Parse(bytes) is { } shape)
        {
            var map = new GeometryMap { MinHeight = 150 };
            map[!GeometryMap.ShapeBrushProperty] = map.GetResourceObservable("AppAccentBrush").ToBinding();
            map[!GeometryMap.SelectedBrushProperty] = map.GetResourceObservable("AppWarningBrush").ToBinding();
            map[!GeometryMap.TextBrushProperty] = map.GetResourceObservable("AppMutedForegroundBrush").ToBinding();
            map.Show([(0, shape.Kind.ToString(), shape)]);
            var wkt = new TextBox { Text = shape.ToWkt() + $"\nSRID {shape.Srid}", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = Mono, MaxHeight = 160 };
            DockPanel.SetDock(wkt, Avalonia.Controls.Dock.Bottom);
            Page("Shape", new DockPanel { Children = { wkt, map } });
        }
        if (_bytes is { } picture && ResultSetView.ImageKind(picture) is not null)
        {
            try { Page("Picture", new ScrollViewer { Content = new Image { Source = new Bitmap(new MemoryStream(picture)), Stretch = Stretch.None } }); }
            catch (Exception) { /* damaged, or a kind that can't be shown */ }
        }
        Page("Text", _text);
        if (_shownText.AsSpan().TrimStart() is ['{' or '[', ..] && Laid(_shownText) is { } json)
            Page("JSON", new TextBox { Text = json, IsReadOnly = true, AcceptsReturn = true, FontFamily = Mono, VerticalContentAlignment = VerticalAlignment.Top, BorderThickness = default });
        if (_binary)
        {
            _hex.Text = _shownHex = _bytes is null ? "" : Hex(_bytes.AsSpan(0, Math.Min(_bytes.Length, MaxHexBytes)));
            _shownHex = _hex.Text ?? "";
            _hex.IsReadOnly = !_editable || _bytes is { Length: > MaxHexBytes };
            Page(_bytes is { Length: > MaxHexBytes } ? "Bytes (the first 256 KiB)" : "Bytes", _hex);
        }
        foreach (var old in _tabs.Items.OfType<TabItem>()) old.Content = null;   // the boxes move to the new pages
        _tabs.Items.Clear();
        foreach (var p in pages) _tabs.Items.Add(p);
        _tabs.SelectedIndex = 0;
    }

    private static string? Laid(string text)
    {
        if (text.Length > 5_000_000) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException) { return null; }
    }

    private static string Hex(ReadOnlySpan<byte> bytes)
    {
        var sb = new System.Text.StringBuilder(bytes.Length * 3);
        for (var i = 0; i < bytes.Length; i++)
            sb.Append(bytes[i].ToString("X2")).Append(i % 32 == 31 ? '\n' : i % 8 == 7 ? "  " : " ");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Takes in what was edited. False: the bytes aren't valid hex (said in the window).</summary>
    private bool TryRead()
    {
        _error.Text = "";
        Bytes = null;
        if (IsNull) { Changed = !_wasNull; return true; }
        var text = _text.Text ?? "";
        var hexEdited = _binary && (_hex.Text ?? "") != _shownHex;
        var textEdited = text != _shownText;
        if (hexEdited && textEdited) { _error.Text = "Both the text and the bytes were edited: undo one of them."; return false; }
        if (hexEdited)
        {
            var digits = string.Concat((_hex.Text ?? "").Where(ch => !char.IsWhiteSpace(ch)));
            if (digits.Length % 2 != 0 || !digits.All(char.IsAsciiHexDigit)) { _error.Text = "The bytes have to be pairs of hex digits."; return false; }
            Bytes = Convert.FromHexString(digits);
        }
        else if (!textEdited && _loaded && _bytes is not null) Bytes = _bytes;
        Text = text;
        Changed = hexEdited || textEdited || _loaded || _wasNull;
        return true;
    }

    /// <summary>Something was edited or loaded: the cell should get <see cref="Bytes"/>, else <see cref="Text"/> (or NULL).</summary>
    public bool Changed { get; private set; }
    public byte[]? Bytes { get; private set; }
    public string Text { get; private set; } = "";
    public bool IsNull => _null.IsChecked == true;
}
