using System.Collections;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Reeder.Core;

namespace Reeder.Ui;

/// <summary>Any number of tables: list on the left, rows in the middle, the selected value explained below.</summary>
sealed class TableView : Grid
{
    const int Page = 2000, All = 500_000;

    public sealed class Row(object?[] v, string?[] clocks)
    {
        public object?[] V => v;
        public string this[int i] => i >= v.Length ? "" : (clocks[i] is { } c ? Decode.DateFor(v[i], c) : null) ?? Decode.Cell(v[i]);
    }

    readonly MainWindow _w;
    readonly DataGrid _grid = new()
    {
        IsReadOnly = true, AutoGenerateColumns = false, SelectionUnit = DataGridSelectionUnit.CellOrRowHeader, HeadersVisibility = DataGridHeadersVisibility.Column, EnableRowVirtualization = true, EnableColumnVirtualization = true,
        ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, CanUserReorderColumns = true,
    };
    readonly TextBox _detail = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Views.Mono, VerticalContentAlignment = VerticalAlignment.Top };
    readonly TextBox _filter = new() { MinWidth = 240, ToolTip = "Show only rows containing this text" };
    readonly CheckBox _dates = new() { Content = "Readable dates", IsChecked = true, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, ToolTip = "Show timestamp numbers as dates (UTC)" };
    readonly Button _more = new() { Content = "Load all rows", Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly Button _open = new() { Content = "Open this value as a file", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Opacity = .75 };
    readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(300) };
    CancellationTokenSource _cts = new();
    Table _table = null!;
    List<object?[]> _rows = [];
    object? _value;

    public TableView(IReadOnlyList<Table> tables, MainWindow w)
    {
        _w = w; Margin = new Thickness(0, 8, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(_filter, "Filter rows");
        if (tables.Count == 0) { Children.Add(Views.Message("There are no tables in here.")); return; }
        if (tables.Count > 1)
        {
            ColumnDefinitions.Add(new() { Width = new GridLength(230), MinWidth = 90 }); ColumnDefinitions.Add(new() { Width = GridLength.Auto }); ColumnDefinitions.Add(new());
            var list = new ListBox();
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            foreach (var t in tables)
            {
                var d = new DockPanel { ToolTip = t.Name, Opacity = t.Count == 0 ? .5 : 1 };
                var n = new TextBlock { Text = t.Count?.ToString("N0") ?? "", Opacity = .6, Margin = new Thickness(8, 0, 0, 0) }; DockPanel.SetDock(n, Dock.Right);
                d.Children.Add(n); d.Children.Add(new TextBlock { Text = t.Name, TextTrimming = TextTrimming.CharacterEllipsis });
                list.Items.Add(new ListBoxItem { Content = d, HorizontalContentAlignment = HorizontalAlignment.Stretch, Tag = t, MinHeight = 0, Padding = new Thickness(10, 5, 10, 5) });
            }
            list.SelectionChanged += (_, _) => { if (list.SelectedItem is ListBoxItem { Tag: Table t }) { _filter.Text = ""; _typing.Stop(); Pick(t); } };
            Children.Add(list);
            var sp = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Center, Background = System.Windows.Media.Brushes.Transparent }; SetColumn(sp, 1); Children.Add(sp);
            var right = Right(); SetColumn(right, 2); Children.Add(right);
            list.SelectedIndex = 0;
        }
        else { Children.Add(Right()); Pick(tables[0]); }
        Unloaded += (_, _) => { if (!IsLoaded && Parent is null) _cts.Cancel(); };
    }

    Grid Right()
    {
        var g = new Grid();
        g.RowDefinitions.Add(new() { Height = GridLength.Auto }); g.RowDefinitions.Add(new() { Height = new GridLength(3, GridUnitType.Star) }); g.RowDefinitions.Add(new() { Height = GridLength.Auto }); g.RowDefinitions.Add(new() { Height = new GridLength(1.6, GridUnitType.Star) });
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        var export = new Button { Content = "Export CSV…" }; DockPanel.SetDock(export, Dock.Right); export.Click += Export;
        bar.Children.Add(new TextBlock { Text = "Filter", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) });
        foreach (var c in new UIElement[] { _filter, _dates, _count, _more, export }) bar.Children.Add(c);
        g.Children.Add(bar);
        SetRow(_grid, 1); g.Children.Add(_grid);
        var sp = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, Background = System.Windows.Media.Brushes.Transparent }; SetRow(sp, 2); g.Children.Add(sp);
        var bottom = new DockPanel(); DockPanel.SetDock(_open, Dock.Bottom); bottom.Children.Add(_open); bottom.Children.Add(_detail); SetRow(bottom, 3); g.Children.Add(bottom);

        _detail.Text = "Click any value to see it in full and decoded.";
        _grid.CurrentCellChanged += (_, _) => Inspect();
        _grid.Sorting += Sort;
        _filter.TextChanged += (_, _) => { _typing.Stop(); _typing.Start(); };
        _typing.Tick += (_, _) => { _typing.Stop(); Load(Page); };
        _more.Click += (_, _) => Load(All);
        _dates.Click += (_, _) => Fill();
        _open.Click += (_, _) => { if (_value is byte[] b) _w.OpenBytes(b, "value.bin"); else if (_value is string s) _w.OpenBytes(Encoding.UTF8.GetBytes(s), "value.txt"); };
        return g;
    }

    void Pick(Table t)
    {
        _table = t;
        _grid.ItemsSource = null; _grid.Columns.Clear();
        for (int i = 0; i < t.Columns.Length; i++)
        {
            var cell = new Style(typeof(TextBlock)); cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis)); cell.Setters.Add(new Setter(MarginProperty, new Thickness(6, 3, 12, 3)));
            _grid.Columns.Add(new DataGridTextColumn { Header = new TextBlock { Text = t.Columns[i] }, Binding = new Binding($"[{i}]") { Mode = BindingMode.OneTime }, SortMemberPath = i.ToString(), MaxWidth = 460, ElementStyle = cell });
        }
        Load(Page);
    }

    async void Load(int limit)
    {
        _cts.Cancel(); var cts = _cts = new();
        var t = _table; var find = _filter.Text.Trim();
        _count.Text = "Reading…"; _more.Visibility = Visibility.Collapsed;
        string? error = null; var rows = new List<object?[]>(); bool more = false;
        await Task.Run(() =>
        {
            try
            {
                foreach (var r in t.Rows())
                {
                    if (cts.IsCancellationRequested) return;
                    if (find.Length > 0 && !Array.Exists(r, c => Matches(c, find))) continue;
                    if (rows.Count == limit) { more = true; break; }
                    rows.Add(r);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { error = e.Message; }
        });
        if (cts.IsCancellationRequested) return;
        _rows = rows;
        _count.Text = (more ? $"First {rows.Count:N0} rows" : $"{rows.Count:N0} {(rows.Count == 1 ? "row" : "rows")}") + (find.Length > 0 ? " matching" : "") + (more && t.Count is { } n && find.Length == 0 ? $" of {n:N0}" : "") + (error is null ? "" : $" (stopped: {error})");
        _more.Visibility = more && limit < All ? Visibility.Visible : Visibility.Collapsed;
        Fill();
    }

    static bool Matches(object? c, string find) => c is string s ? s.Contains(find, StringComparison.OrdinalIgnoreCase) : c is not null && Decode.Cell(c).Contains(find, StringComparison.OrdinalIgnoreCase);

    void Fill()
    {
        var clocks = _table.Columns.Select((c, i) => Decode.DateColumn(c, _rows.Take(300).Select(r => i < r.Length ? r[i] : null))).ToArray();
        _dates.Visibility = clocks.Any(c => c is not null) ? Visibility.Visible : Visibility.Collapsed;
        if (_dates.IsChecked != true) Array.Clear(clocks);
        _grid.ItemsSource = _rows.ConvertAll(r => new Row(r, clocks));
    }

    void Inspect()
    {
        _open.Visibility = Visibility.Collapsed;
        if (_grid.CurrentCell is not { Item: Row r, Column: { } col }) return;
        int i = int.Parse(col.SortMemberPath);
        _value = i < r.V.Length ? r.V[i] : null;
        var text = Decode.Explain(_value);
        _detail.Text = text.Length > 200_000 ? text[..200_000] + "\n… (cut short here; use the button below to see all of it)" : text;
        _detail.ScrollToHome();
        if (_value is byte[] { Length: > 16 } or string { Length: > 200 }) _open.Visibility = Visibility.Visible;
    }

    void Sort(object s, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        int i = int.Parse(e.Column.SortMemberPath);
        var dir = e.Column.SortDirection == System.ComponentModel.ListSortDirection.Ascending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
        foreach (var c in _grid.Columns) c.SortDirection = null;
        e.Column.SortDirection = dir;
        var by = Comparer<object?[]>.Create((a, b) => Compare(i < a.Length ? a[i] : null, i < b.Length ? b[i] : null));
        _rows = dir == System.ComponentModel.ListSortDirection.Ascending ? [.. _rows.Order(by)] : [.. _rows.OrderDescending(by)];
        Fill();
    }
    static int Compare(object? a, object? b)
    {
        if (a is null || b is null) return (a is null ? 0 : 1) - (b is null ? 0 : 1);
        if (a.GetType() == b.GetType() && a is IComparable c and not string) return c.CompareTo(b);
        string x = Decode.Cell(a), y = Decode.Cell(b);
        return double.TryParse(x, out var p) && double.TryParse(y, out var q) ? p.CompareTo(q) : string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase);
    }

    async void Export(object s, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = string.Concat(_table.Name.Split(Path.GetInvalidFileNameChars())) + ".csv" };
        if (d.ShowDialog() != true) return;
        var t = _table; var find = _filter.Text.Trim(); long n = 0;
        try
        {
            await Task.Run(() =>
            {
                using var o = new StreamWriter(d.FileName, false, new UTF8Encoding(true));
                static string Q(string x) => x.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + x.Replace("\"", "\"\"") + "\"" : x;
                o.WriteLine(string.Join(",", t.Columns.Select(Q)));
                foreach (var r in t.Rows())
                    if (find.Length == 0 || Array.Exists(r, c => Matches(c, find))) { o.WriteLine(string.Join(",", r.Select(c => Q(c as string ?? (c is byte[] b ? Convert.ToHexString(b) : Decode.Cell(c)))))); n++; }
            });
            _w.SetStatus($"Exported {n:N0} rows to {d.FileName}");
        }
        catch (Exception x) when (x is not OutOfMemoryException) { _w.SetStatus("Export stopped: " + x.Message); }
    }
}
