using System.Text;
using OpenMcdf;
using Reeder.Core;

namespace Reeder.Readers;

/// <summary>The old Office container, also used by .msi, .msg, jump lists and Thumbs.db.</summary>
static class Ole
{
    public static void Read(Report r)
    {
        var path = r.Source.Path;
        var list = new List<(string[] Path, EntryInfo Info)>();
        using (var root = RootStorage.Open(Files.Open(path)))
        {
            void Walk(Storage s, string[] at)
            {
                foreach (var e in s.EnumerateEntries())
                    if (e.Type == EntryType.Storage) { if (at.Length < 50) Walk(s.OpenStorage(e.Name), [.. at, e.Name]); }
                    else list.Add(([.. at, e.Name], e));
            }
            Walk(root, []);
        }
        bool Has(string n) => list.Any(e => e.Path.Length == 1 && e.Path[0] == n);
        var ext = r.Source.Extension;
        if (Has("Workbook") || Has("Book")) Containers.Excel(r);
        else if (Has("WordDocument")) { r.Kind = "Word 97-2003 document"; r.Notes.Add("Old .doc format: Reeder doesn't rebuild the page text. See the Strings tab for the readable text."); }
        else if (Has("PowerPoint Document")) { r.Kind = "PowerPoint 97-2003 presentation"; r.Notes.Add("Old .ppt format: see the Strings tab for the readable text."); }
        else if (Has("__properties_version1.0")) Message(r, path, list);
        else if (Has("DestList") || ext == ".automaticdestinations-ms") JumpList(r, path, list);
        else if (ext is ".msi" or ".msp" || list.Any(e => e.Path[0].Any(c => c is >= '\u3800' and <= '\u4840'))) Installer(r);

        r.Add(new EntriesView("Streams inside", list.ConvertAll(e => new Entry(
            string.Join("/", e.Path.Select(Clean)), e.Info.Length, null, "", () =>
                With(path, e.Path, s => Temp.Write(Name(e.Path[^1], s), s))))));
        if (r.Summary.Length == 0) r.Summary = $"{list.Count} streams inside";
    }

    static void JumpList(Report r, string path, List<(string[] Path, EntryInfo Info)> list)
    {
        r.Kind = "Windows jump list (recent files)";
        var links = new List<string>();
        using (var root = RootStorage.Open(Files.Open(path)))
            foreach (var (p, _) in list.Where(e => e.Path.Length == 1 && e.Path[0] != "DestList").OrderByDescending(e => long.TryParse(e.Path[0], System.Globalization.NumberStyles.HexNumber, null, out var n) ? n : 0))
            { using var s = root.OpenStream(p[0]); links.Add(Temp.Write(p[0] + ".lnk", s)); }
        var rows = Shell.Targets(links);
        r.Summary = $"{rows.Count} recently opened items";
        r.Add(new TablesView("Recent items", [Table.FromRows("Recent items", ["Opened", "With arguments"], rows)]));
    }

    // Jump-list streams are shortcuts with bare numbers for names; Windows needs the .lnk ending to read them.
    static string Name(string n, Stream s)
    {
        Span<byte> h = stackalloc byte[4]; int got = s.Read(h); s.Position = 0;
        return Clean(n) + (got == 4 && BitConverter.ToInt32(h) == 0x4C ? ".lnk" : "");
    }

    /// <summary>Runs f on one stream. The stream must be closed before the file that holds it.</summary>
    static T With<T>(string path, string[] at, Func<Stream, T> f)
    {
        using var root = RootStorage.Open(Files.Open(path));
        Storage folder = root;
        foreach (var p in at[..^1]) folder = folder.OpenStorage(p);
        using var s = folder.OpenStream(at[^1]);
        return f(s);
    }

    /// <summary>MSI packs two characters into one for stream names; control characters mark system streams.</summary>
    static string Clean(string n)
    {
        const string Set = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._";
        var sb = new StringBuilder();
        foreach (var c in n)
            if (c is >= '\u3800' and < '\u4800') { int v = c - 0x3800; sb.Append(Set[v & 63]).Append(Set[(v >> 6) & 63]); }
            else if (c is >= '\u4800' and < '\u4840') sb.Append(Set[c - 0x4800]);
            else if (c == '\u4840') sb.Append('!');
            else if (c >= 32) sb.Append(c);
        return sb.Length == 0 ? "stream" : sb.ToString();
    }

    static void Message(Report r, string path, List<(string[] Path, EntryInfo Info)> list)
    {
        r.Kind = "Outlook message";
        string? Get(string tag)
        {
            foreach (var (suffix, enc) in new[] { ("001F", Encoding.Unicode), ("001E", Encoding.Latin1) })
            {
                var n = $"__substg1.0_{tag}{suffix}";
                if (!list.Any(e => e.Path.Length == 1 && e.Path[0] == n)) continue;
                return With(path, [n], s => { var m = new MemoryStream(); s.CopyTo(m); return enc.GetString(m.ToArray()).TrimEnd('\0'); });
            }
            return null;
        }
        r.Summary = Get("0037") ?? "(no subject)";
        r.Add(new TextView("Message", $"Subject: {Get("0037")}\nFrom: {Get("0C1A")} <{Get("5D01") ?? Get("0C1F")}>\nTo: {Get("0E04")}\nCc: {Get("0E03")}\n\n{Get("1000")}"));
    }

    static void Installer(Report r)
    {
        r.Kind = "Windows Installer package";
        var type = Type.GetTypeFromProgID("WindowsInstaller.Installer") ?? throw new NotSupportedException("Windows Installer isn't available.");
        dynamic installer = Activator.CreateInstance(type)!;
        dynamic db = installer.OpenDatabase(r.Source.Path, r.Source.Extension == ".msp" ? 32 : 0); // read-only
        List<string?[]> Query(string sql)
        {
            dynamic v = db.OpenView(sql); v.Execute(null);
            var rows = new List<string?[]>();
            for (dynamic rec = v.Fetch(); rec is not null; rec = v.Fetch())
            {
                var row = new string?[(int)rec.FieldCount];
                for (int i = 0; i < row.Length; i++) try { row[i] = rec.StringData(i + 1); } catch (System.Runtime.InteropServices.COMException) { row[i] = "(binary)"; }
                rows.Add(row);
            }
            v.Close(); return rows;
        }
        var tables = new List<Table>();
        foreach (var name in Query("SELECT `Name` FROM `_Tables`").Select(x => x[0]!).Order())
        {
            var cols = Query($"SELECT `Number`,`Name` FROM `_Columns` WHERE `Table`='{name}'").OrderBy(c => int.Parse(c[0]!)).Select(c => c[1]!).ToArray();
            tables.Add(Table.FromRows(name, cols, Query($"SELECT * FROM `{name}`").ConvertAll(x => x.Cast<object?>().ToArray())));
        }
        var props = tables.Find(t => t.Name == "Property")?.Rows().ToDictionary(x => (string)x[0]!, x => x[1] as string);
        if (props is not null) r.Summary = $"{props.GetValueOrDefault("ProductName")} {props.GetValueOrDefault("ProductVersion")}, by {props.GetValueOrDefault("Manufacturer")}";
        r.Add(new TablesView("Installer tables", [.. tables.OrderBy(t => t.Name != "Property").ThenBy(t => t.Name)]));
    }
}
