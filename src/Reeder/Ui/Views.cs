using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Search;
using Reeder.Core;

namespace Reeder.Ui;

static class Views
{
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    public static bool Dark => Application.Current.TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush b && b.Color.R > 128;

    public static UIElement Message(string s) => new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 14, 4, 0) };

    public static UIElement Create(View v, MainWindow w, Source src) => v switch
    {
        TextView t => Text(t),
        TablesView t => new TableView(t.Tables, w),
        Core.TreeView t => Tree(t),
        EntriesView e => Entries(e, w, src),
        ImageView i => Picture(i.Path),
        PdfView p => new PdfPages(p.Path),
        MediaView m => new Player(m.Path),
        FontView f => Font(f.Path),
        _ => Message("Nothing to show."),
    };

    static UIElement Text(TextView t)
    {
        var e = new TextEditor
        {
            IsReadOnly = true, ShowLineNumbers = true, FontFamily = Mono, FontSize = 13, Background = Brushes.Transparent, Margin = new Thickness(0, 8, 0, 0),
            WordWrap = t.SyntaxExtension is null or ".txt" or ".md", HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Options = { EnableHyperlinks = false, EnableEmailHyperlinks = false },
        };
        e.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        // Colouring very long lines is slow, so skip it for minified files.
        if (t.SyntaxExtension is { } x && t.Text.Length < 5_000_000 && !t.Text.Split('\n').Any(l => l.Length > 20_000))
        {
            e.SyntaxHighlighting = HighlightingManager.Instance.GetDefinitionByExtension(x);
            if (Dark && e.SyntaxHighlighting is { } h)
                foreach (var c in h.NamedHighlightingColors)
                    if (!c.IsFrozen && c.Foreground?.GetColor(null) is { } k && k.R * .3 + k.G * .59 + k.B * .11 < 130)
                        c.Foreground = new SimpleHighlightingBrush(Color.FromRgb((byte)(k.R / 2 + 127), (byte)(k.G / 2 + 127), (byte)(k.B / 2 + 127)));
        }
        SearchPanel.Install(e); // Ctrl+F
        e.Text = t.Text;
        return e;
    }

    static UIElement Tree(Core.TreeView v)
    {
        var tree = new System.Windows.Controls.TreeView();
        VirtualizingPanel.SetIsVirtualizing(tree, true);
        var detail = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = Mono, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, Text = "Click an item to see its full value." };
        TreeViewItem Item(Node n)
        {
            var i = new TreeViewItem { Header = new TextBlock { Text = n.Display, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 900 }, Tag = n };
            if (n.HasChildren)
            {
                i.Items.Add(null); bool done = false;
                i.Expanded += (_, e) => { if (done || e.Source != i) return; done = true; Fill(i, n); };
            }
            return i;
        }
        void Fill(TreeViewItem i, Node n)
        {
            i.Items.Clear(); int k = 0;
            foreach (var c in n.Children) { if (k++ == 5000) { i.Items.Add(new TreeViewItem { Header = "… more items not shown here; use the other tabs", IsEnabled = false }); break; } i.Items.Add(Item(c)); }
        }
        tree.SelectedItemChanged += (_, _) => { if (tree.SelectedItem is TreeViewItem { Tag: Node n }) detail.Text = n.Value is null ? n.Name : Decode.Explain(n.Value); };
        var root = Item(v.Root); tree.Items.Add(root); root.IsExpanded = true;
        return Split(tree, detail);
    }

    static Grid Split(UIElement top, UIElement bottom)
    {
        var g = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        g.RowDefinitions.Add(new() { Height = new GridLength(3, GridUnitType.Star) }); g.RowDefinitions.Add(new() { Height = GridLength.Auto }); g.RowDefinitions.Add(new());
        var s = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent };
        Grid.SetRow(s, 1); Grid.SetRow(bottom, 2);
        g.Children.Add(top); g.Children.Add(s); g.Children.Add(bottom);
        return g;
    }

    sealed record EntryRow(string Name, string Size, string Modified, string Info, Entry Entry);
    static UIElement Entries(EntriesView v, MainWindow w, Source src)
    {
        var rows = v.Entries.Select(e => new EntryRow(e.Name, e.Size is { } s and >= 0 ? Decode.Size(s) : "", e.Modified is { } m ? m.ToString("yyyy-MM-dd HH:mm") : "", e.Info, e)).ToList();
        var list = new ListView { ItemsSource = rows };
        var gv = new GridView();
        foreach (var (h, p, wd) in new[] { ("Name (double-click to open)", "Name", 560.0), ("Size", "Size", 110), ("Modified", "Modified", 150), ("Type", "Info", 170) })
            gv.Columns.Add(new GridViewColumn { Header = h, DisplayMemberBinding = new System.Windows.Data.Binding(p), Width = wd });
        list.View = gv;
        void Open() { if (list.SelectedItem is EntryRow r) w.OpenEntry(r.Entry, src); }
        list.MouseDoubleClick += (_, _) => Open();
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Open(); };
        var find = new TextBox { MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(find, "Filter files");
        find.TextChanged += (_, _) => list.ItemsSource = find.Text.Length == 0 ? rows : rows.Where(r => r.Name.Contains(find.Text, StringComparison.OrdinalIgnoreCase)).ToList();
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8), Children = { new TextBlock { Text = "Filter", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) }, find } };
        var d = new DockPanel(); DockPanel.SetDock(top, Dock.Top); d.Children.Add(top); d.Children.Add(list);
        return d;
    }

    static UIElement Picture(string path)
    {
        BitmapDecoder dec;
        using (var s = Files.Open(path)) dec = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var img = new Image { StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(0, 8, 0, 8) };
        var info = new TextBlock { Opacity = .75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        int at = 0;
        // Icons hold several sizes; start on the biggest.
        for (int i = 0; i < dec.Frames.Count; i++) if (dec.Frames[i].PixelWidth > dec.Frames[at].PixelWidth) at = i;
        void Go(int i) { at = Math.Clamp(i, 0, dec.Frames.Count - 1); var f = dec.Frames[at]; img.Source = f; info.Text = $"{f.PixelWidth} × {f.PixelHeight} pixels" + (dec.Frames.Count > 1 ? $", image {at + 1} of {dec.Frames.Count}" : ""); }
        Go(at);
        return Paged(img, info, dec.Frames.Count > 1 ? () => Go(at - 1) : null, () => Go(at + 1));
    }

    public static DockPanel Paged(UIElement body, TextBlock info, Action? prev, Action next)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { info } };
        if (prev is not null)
        {
            var a = new Button { Content = "Previous", Margin = new Thickness(0, 0, 6, 0) }; a.Click += (_, _) => prev();
            var b = new Button { Content = "Next" }; b.Click += (_, _) => next();
            bar.Children.Add(a); bar.Children.Add(b);
        }
        var d = new DockPanel(); DockPanel.SetDock(bar, Dock.Top); d.Children.Add(bar); d.Children.Add(body);
        return d;
    }

    /// <summary>Loads exactly this file; WPF would otherwise offer every font in the same folder.</summary>
    internal static FontFamily LoadFont(string path)
    {
        var names = new GlyphTypeface(new Uri(path)).Win32FamilyNames;
        var name = names.TryGetValue(System.Globalization.CultureInfo.GetCultureInfo("en-US"), out var en) ? en : names.Values.First();
        return new FontFamily(new Uri(Path.GetDirectoryName(path) + "\\"), $"./{Uri.EscapeDataString(Path.GetFileName(path))}#{name}");
    }

    static UIElement Font(string path)
    {
        var p = new StackPanel { Margin = new Thickness(4, 12, 4, 0) };
        var face = LoadFont(path);
        p.Children.Add(new TextBlock { Text = face.Source[(face.Source.IndexOf('#') + 1)..], FontSize = 16, Margin = new Thickness(0, 0, 0, 14) });
        foreach (var size in new[] { 16, 24, 40, 64 }) p.Children.Add(new TextBlock { FontFamily = face, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), Text = "The quick brown fox jumps over the lazy dog 0123456789" });
        return new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}

/// <summary>PDF pages drawn by Windows' built-in renderer.</summary>
sealed class PdfPages : ContentControl
{
    readonly Image _img = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both };
    readonly TextBlock _info = new() { Opacity = .75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Text = "Loading…" };
    Windows.Data.Pdf.PdfDocument? _doc; uint _at;

    public PdfPages(string path)
    {
        var scroll = new ScrollViewer { Content = new Border { Background = Brushes.White, Child = _img, MaxWidth = 900, Margin = new Thickness(0, 8, 0, 8) }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void Go(int d) { if (_doc is not null && _at + d >= 0 && _at + d < _doc.PageCount) { _at = (uint)(_at + d); scroll.ScrollToTop(); _ = Render(); } }
        Content = Views.Paged(scroll, _info, () => Go(-1), () => Go(1));
        _ = Open(path);
    }
    async Task Open(string path)
    {
        try
        {
            var bytes = await Task.Run(() => Files.ReadAll(path));
            _doc = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(new MemoryStream(bytes).AsRandomAccessStream());
            await Render();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _info.Text = "Windows couldn't draw this PDF: " + e.Message.Trim(); }
    }
    async Task Render()
    {
        uint n = _at; _info.Text = $"Page {n + 1} of {_doc!.PageCount}";
        using var page = _doc.GetPage(n);
        using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(ms, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = 1600 });
        if (n != _at) return;
        var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = ms.AsStreamForRead(); b.EndInit();
        _img.Source = b;
    }
}

sealed class Player : DockPanel
{
    public Player(string path)
    {
        Margin = new Thickness(0, 8, 0, 0);
        var media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true, Volume = .7 };
        var play = new Button { Content = "Play", MinWidth = 76 };
        var time = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), Text = "0:00" };
        var seek = new Slider { VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
        System.Windows.Automation.AutomationProperties.SetName(seek, "Position");
        var bar = new DockPanel { Margin = new Thickness(0, 8, 0, 4) }; SetDock(bar, Dock.Bottom); SetDock(time, Dock.Right);
        bar.Children.Add(play); bar.Children.Add(time); bar.Children.Add(seek);
        var msg = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) }; SetDock(msg, Dock.Top);
        Children.Add(msg); Children.Add(bar); Children.Add(media);
        bool playing = false, self = false;
        static string F(TimeSpan t) => t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
        void Set(bool on) { playing = on; play.Content = on ? "Pause" : "Play"; if (on) media.Play(); else media.Pause(); }
        play.Click += (_, _) => Set(!playing);
        media.MediaOpened += (_, _) => { if (media.NaturalDuration.HasTimeSpan) seek.Maximum = media.NaturalDuration.TimeSpan.TotalSeconds; if (!media.HasVideo) msg.Text = "Audio only"; };
        media.MediaEnded += (_, _) => { media.Position = TimeSpan.Zero; Set(false); };
        media.MediaFailed += (_, e) => msg.Text = "Windows doesn't have a codec for this one, or the file is damaged: " + e.ErrorException.Message;
        seek.ValueChanged += (_, _) => { if (!self) media.Position = TimeSpan.FromSeconds(seek.Value); };
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        tick.Tick += (_, _) => { self = true; seek.Value = media.Position.TotalSeconds; self = false; time.Text = F(media.Position) + (media.NaturalDuration.HasTimeSpan ? " / " + F(media.NaturalDuration.TimeSpan) : ""); };
        Loaded += (_, _) => tick.Start();
        Unloaded += (_, _) => { tick.Stop(); playing = false; play.Content = "Play"; };
        media.Source = new Uri(path); media.Pause(); // loads the first frame without starting playback
    }
}
