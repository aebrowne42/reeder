using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Reeder.Core;

namespace Reeder.Ui;

public partial class MainWindow : Window
{
    readonly Stack<Source> _back = new();
    Source? _current;
    Report? _report;
    int _load; // the newest open wins if the user opens another file before the last one finishes

    public MainWindow() : this(null) { }
    public MainWindow(string? path)
    {
        InitializeComponent();
        ShowWelcome();
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f) _ = Navigate(Source.FromPath(f[0])); };
        PreviewDragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { Open_Click(this, e); e.Handled = true; }
            if (e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) { GoBack(); e.Handled = true; }
        };
        if (path is not null) Loaded += async (_, _) => await Navigate(Source.FromPath(path));
    }

    public async Task Navigate(Source src, bool remember = true)
    {
        int id = ++_load;
        Status.Text = $"Reading {src.Name}…"; Mouse.OverrideCursor = Cursors.AppStarting;
        Report r;
        try { r = await Task.Run(() => Analyzer.Analyze(src)); }
        finally { if (id == _load) Mouse.OverrideCursor = null; }
        if (id != _load) return;
        if (remember && _current is not null) _back.Push(_current);
        _current = src; Show(r);
    }

    void Show(Report r)
    {
        _report = r;
        BackButton.IsEnabled = _back.Count > 0;
        SaveButton.IsEnabled = r.Problem is null && !r.IsFolder;
        Title = r.Source.Name + " - Reeder";
        PathBox.Text = Outermost(_current!).Path;
        Header.Visibility = Visibility.Visible;
        KindText.Text = r.Kind; SummaryText.Text = r.Summary; TrailText.Text = _current!.Trail; TrailText.ToolTip = _current.Trail;
        SummaryText.Visibility = r.Summary.Length > 0 && r.Problem is null ? Visibility.Visible : Visibility.Collapsed;
        NotesText.Text = string.Join("\n", r.Notes.Select(n => "• " + n)); NotesText.Visibility = r.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = "";
        if (r.Problem is { } p) { Body.Content = ProblemPanel(p); return; }

        var tabs = new TabControl();
        void Tab(string title, Func<UIElement> make)
        {
            var t = new TabItem { Header = title };
            tabs.Items.Add(t);
            // Tabs build themselves on first view, so opening a file stays quick.
            t.Tag = make;
        }
        foreach (var v in r.Views) Tab(v.Title, () => Views.Create(v, this, r.Source));
        if (!r.IsFolder)
        {
            var path = r.Source.Path;
            Tab("Properties", () => new TableView([Readers.Shell.Properties(r.Source with { })], this));
            Tab("Strings", () => new TableView([new Table("Strings", ["Position", "Kind", "Text"], null, () => Decode.Strings(path))], this));
            Tab("Hex", () => new HexView(path));
        }
        void Build() { if (tabs.SelectedItem is TabItem { Tag: Func<UIElement> make } t) { t.Tag = null; try { t.Content = make(); } catch (Exception e) { t.Content = Views.Message("This view couldn't be shown: " + e.Message); } } }
        tabs.SelectionChanged += (_, e) => { if (e.Source == tabs) Build(); };
        tabs.SelectedIndex = 0; Build();
        Body.Content = tabs;
    }

    static Source Outermost(Source s) => s.Parent is null ? s : Outermost(s.Parent);

    public async void OpenEntry(Entry e, Source parent)
    {
        if (e.Extract is null) return;
        Status.Text = $"Opening {e.Name}…";
        try
        {
            var path = await Task.Run(e.Extract);
            await Navigate(_report?.IsFolder == true ? Source.FromPath(path) : new Source(path, Path.GetFileName(path), _current));
        }
        catch (Exception x) when (x is not OutOfMemoryException) { Status.Text = $"Couldn't open {e.Name}: {x.Message}"; }
    }

    public async void OpenBytes(byte[] data, string name) => await Navigate(new Source(Temp.Write(name, data), name, _current));
    public void SetStatus(string s) => Status.Text = s;

    void ShowWelcome()
    {
        Body.Content = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Drop any file here", FontSize = 26, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "or paste its path above. Reeder works out what it is and shows what's inside.\nYour files are only read, never changed.", TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 0), Opacity = .75 },
            },
        };
    }

    StackPanel ProblemPanel(AccessProblem p)
    {
        var s = new StackPanel { MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 6, 0, 0) };
        s.Children.Add(new TextBlock { Text = p.Message, TextWrapping = TextWrapping.Wrap, FontSize = 15 });
        if (p.AdminMayHelp)
        {
            s.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 14), Opacity = .8,
                Text = p.Kind == ProblemKind.Locked ? "Reeder can read it as administrator by taking a temporary snapshot, without closing the other program." : "Reeder can try again as administrator. Windows will ask you to confirm.",
            });
            var b = new Button { Content = "Try as administrator", HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => Elevate();
            s.Children.Add(b);
        }
        return s;
    }

    void Elevate()
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        if (_current is not null) psi.ArgumentList.Add(Outermost(_current).Path);
        try { Process.Start(psi); Close(); }
        catch (System.ComponentModel.Win32Exception) { Status.Text = "Administrator access wasn't granted."; }
    }

    void Open_Click(object s, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Open any file", Filter = "All files|*.*", DereferenceLinks = false };
        if (d.ShowDialog(this) == true) _ = Navigate(Source.FromPath(d.FileName));
    }
    void Back_Click(object s, RoutedEventArgs e) => GoBack();
    void GoBack() { if (_back.TryPop(out var p)) _ = Navigate(p, false); }

    void Path_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var t = Environment.ExpandEnvironmentVariables(PathBox.Text.Trim().Trim('"'));
        if (t.Length == 0) return;
        try { _ = Navigate(Source.FromPath(t)); } catch (Exception x) when (x is ArgumentException or IOException or NotSupportedException) { Status.Text = "That isn't a valid path."; }
    }

    async void Save_Click(object s, RoutedEventArgs e)
    {
        if (_report is not { } r) return;
        var d = new SaveFileDialog { FileName = r.Source.Name, Filter = "All files|*.*", Title = "Save a copy" };
        if (d.ShowDialog(this) != true) return;
        if (string.Equals(Path.GetFullPath(d.FileName), Path.GetFullPath(r.Source.Path), StringComparison.OrdinalIgnoreCase)) { Status.Text = "That's the file itself. Pick another name."; return; }
        try { await Task.Run(() => { using var i = Files.Open(r.Source.Path); using var o = File.Create(d.FileName); i.CopyTo(o); }); Status.Text = "Saved " + d.FileName; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Status.Text = "Couldn't save: " + x.Message; }
    }

    void Menu_Click(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = MenuButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Item(string text, Action act, bool check = false, bool enabled = true) { var i = new MenuItem { Header = text, IsChecked = check, IsEnabled = enabled }; i.Click += (_, _) => act(); m.Items.Add(i); }
        bool on = Integration.Installed;
        Item("Right-click menu and Start menu entry", () => { if (on) Integration.Remove(); else Integration.Install(); Status.Text = on ? "Removed from the right-click and Start menus." : "Added. Right-click any file and choose “Open with Reeder” (on Windows 11 it's under “Show more options”)."; }, on);
        Item(Files.IsAdmin ? "Running as administrator" : "Restart as administrator", Elevate, Files.IsAdmin, !Files.IsAdmin);
        m.IsOpen = true;
    }

    /// <summary>Renders the window off-screen to a PNG so the layout can be checked without a person.</summary>
    public static void Shot(string file, string png, int tab)
    {
        var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
        w.Show();
        w.Dispatcher.InvokeAsync(async () =>
        {
            if (file != "-") await w.Navigate(Source.FromPath(file));
            if (w.Body.Content is TabControl t) t.SelectedIndex = Math.Min(tab, t.Items.Count - 1);
            await Task.Delay(1500);
            if (Find<DataGrid>(w) is { Items.Count: > 0 } g) { g.CurrentCell = new DataGridCellInfo(g.Items[0], g.Columns[^1]); await Task.Delay(300); }
            var rt = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var bg = new DrawingVisual(); using (var c = bg.RenderOpen()) c.DrawRectangle(Views.Dark ? new SolidColorBrush(Color.FromRgb(32, 32, 32)) : Brushes.White, null, new Rect(0, 0, w.ActualWidth, w.ActualHeight));
            rt.Render(bg); rt.Render(w.RootGrid);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rt));
            using (var f = File.Create(png)) enc.Save(f);
            Application.Current.Shutdown();
        });
    }
    static T? Find<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) { var c = VisualTreeHelper.GetChild(d, i); if (c is T t) return t; if (Find<T>(c) is { } x) return x; }
        return null;
    }
}
