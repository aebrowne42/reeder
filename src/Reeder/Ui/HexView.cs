using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Reeder.Core;

namespace Reeder.Ui;

/// <summary>Hex view of any size of file; only the lines on screen are read from disk.</summary>
sealed class HexView : DockPanel
{
    sealed record Line(int Index, string Text) { public override string ToString() => Text; public bool Equals(Line? o) => o?.Index == Index; public override int GetHashCode() => Index; }

    sealed class Lines(FileStream f) : IList
    {
        const int Block = 64 * 1024;
        readonly Dictionary<long, byte[]> _cache = [];
        public int Count { get; } = (int)Math.Min(int.MaxValue, (f.Length + 15) / 16);
        public object? this[int i]
        {
            get
            {
                long at = (long)i * 16, block = at / Block;
                if (!_cache.TryGetValue(block, out var b))
                {
                    if (_cache.Count > 64) _cache.Clear();
                    f.Position = block * Block; b = new byte[Block]; b = b[..f.ReadAtLeast(b, Block, false)]; _cache[block] = b;
                }
                int o = (int)(at % Block); var sb = new StringBuilder();
                Decode.HexLine(sb, b.AsSpan(Math.Min(o, b.Length), Math.Clamp(b.Length - o, 0, 16)), at);
                return new Line(i, sb.ToString());
            }
            set => throw new NotSupportedException();
        }
        public int IndexOf(object? v) => v is Line l ? l.Index : -1;
        public bool Contains(object? v) => v is Line;
        public IEnumerator GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
        public bool IsFixedSize => true; public bool IsReadOnly => true; public bool IsSynchronized => false; public object SyncRoot => this;
        public int Add(object? v) => throw new NotSupportedException(); public void Clear() => throw new NotSupportedException(); public void Insert(int i, object? v) => throw new NotSupportedException();
        public void Remove(object? v) => throw new NotSupportedException(); public void RemoveAt(int i) => throw new NotSupportedException(); public void CopyTo(Array a, int i) { foreach (var x in this) a.SetValue(x, i++); }
    }

    long _found = -1; string _last = "";

    public HexView(string path)
    {
        Margin = new Thickness(0, 8, 0, 0);
        var lines = new Lines(Files.Open(path));
        var list = new ListBox { ItemsSource = lines, FontFamily = Views.Mono, FontSize = 13 };
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling); VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Item);
        var tight = new Style(typeof(ListBoxItem)); tight.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 0, 6, 0))); tight.Setters.Add(new Setter(MinHeightProperty, 0.0)); tight.Setters.Add(new Setter(MarginProperty, new Thickness(0)));
        if (Application.Current.TryFindResource(typeof(ListBoxItem)) is Style b) tight.BasedOn = b;
        list.ItemContainerStyle = tight;
        var box = new TextBox { MinWidth = 300 }; var msg = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Opacity = .75 };
        System.Windows.Automation.AutomationProperties.SetName(box, "Find in hex");
        var go = new Button { Content = "Find next", Margin = new Thickness(8, 0, 0, 0) };
        async void Find()
        {
            var q = box.Text; if (q.Length == 0) return;
            if (q.StartsWith('@')) { if (long.TryParse(q[1..].Replace("0x", ""), NumberStyles.HexNumber, null, out var at)) Jump(at); return; }
            var compact = q.Replace(" ", "");
            var needles = q.StartsWith("0x") && compact.Length % 2 == 0 && compact[2..].All(char.IsAsciiHexDigit) ? new[] { Convert.FromHexString(compact[2..]) } : [Encoding.UTF8.GetBytes(q), Encoding.Unicode.GetBytes(q)];
            if (q != _last) { _found = -1; _last = q; }
            msg.Text = "Searching…"; go.IsEnabled = false;
            var from = _found + 1; var hit = await Task.Run(() => Search(path, needles, from));
            go.IsEnabled = true; _found = hit;
            msg.Text = hit < 0 ? (from > 0 ? "No more matches" : "Not found") : $"Found at {hit:X8}";
            if (hit >= 0) Jump(hit);
        }
        void Jump(long at) { int i = (int)(at / 16); if (i < 0 || i >= lines.Count) { msg.Text = "That's past the end of the file"; return; } list.ScrollIntoView(lines[i]); list.SelectedIndex = i; }
        go.Click += (_, _) => Find(); box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Find(); };
        box.ToolTip = "Text, 0x followed by hex bytes, or @ followed by a hex position";
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), Children = { new TextBlock { Text = "Find text, 0xHEX or @position", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) }, box, go, msg } };
        SetDock(bar, Dock.Top); Children.Add(bar); Children.Add(list);
    }

    static long Search(string path, byte[][] needles, long from)
    {
        using var s = Files.Open(path);
        int keep = needles.Max(n => n.Length) - 1; var buf = new byte[1 << 20]; s.Position = from; long at = from; int have = 0;
        while (true)
        {
            int n = s.Read(buf, have, buf.Length - have); if (n == 0) return -1;
            have += n;
            var hits = needles.Select(x => buf.AsSpan(0, have).IndexOf(x)).Where(i => i >= 0).ToList();
            if (hits.Count > 0) return at + hits.Min();
            int k = Math.Min(keep, have); buf.AsSpan(have - k, k).CopyTo(buf); at += have - k; have = k;
        }
    }
}
