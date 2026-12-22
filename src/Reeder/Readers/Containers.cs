using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExcelDataReader;
using Reeder.Core;
using SharpCompress.Archives;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.Readers;
using ZipArchive = System.IO.Compression.ZipArchive;
using ReaderOptions = SharpCompress.Readers.ReaderOptions;

namespace Reeder.Readers;

static class Containers
{
    public static void Folder(Report r)
    {
        r.Kind = "Folder"; r.IsFolder = true;
        try
        {
            var items = new DirectoryInfo(r.Source.Path).EnumerateFileSystemInfos().OrderBy(i => i is FileInfo).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            r.Summary = $"{items.Count(i => i is DirectoryInfo):N0} folders, {items.Count(i => i is FileInfo):N0} files";
            r.Add(new EntriesView("Files", items.Select(i => new Entry(i is DirectoryInfo ? i.Name + "\\" : i.Name, (i as FileInfo)?.Length, i.LastWriteTime, i is DirectoryInfo ? "Folder" : i.Extension, () => i.FullName)).ToList()));
        }
        catch (UnauthorizedAccessException) { r.Problem = new(ProblemKind.Denied, "Windows only lets administrators or the system look inside this folder.", !Files.IsAdmin); r.Summary = r.Problem.Message; }
        catch (IOException e) { r.Problem = new(ProblemKind.Other, e.Message, false); r.Summary = e.Message; }
    }

    public static void Zip(Report r)
    {
        try
        {
            using var z = new ZipArchive(Files.Open(r.Source.Path));
            Office(r, z);
        }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException) { r.Notes.Add("The document text couldn't be extracted: " + e.Message); }
        Archive(r);
    }

    static void Office(Report r, ZipArchive z)
    {
        string Load(string name) { using var s = new StreamReader(z.GetEntry(name)!.Open()); return s.ReadToEnd(); }
        bool Has(string name) => z.GetEntry(name) is not null;
        IEnumerable<string> Numbered(string pattern) => z.Entries.Select(e => (e.FullName, m: Regex.Match(e.FullName, pattern))).Where(x => x.m.Success).OrderBy(x => int.Parse(x.m.Groups[1].Value)).Select(x => x.FullName);

        if (Has("word/document.xml"))
        {
            r.Kind = "Word document";
            r.Add(new TextView("Document text", Paragraphs(Load("word/document.xml"))));
        }
        else if (Numbered(@"^ppt/slides/slide(\d+)\.xml$").ToList() is { Count: > 0 } slides)
        {
            r.Kind = "PowerPoint presentation";
            r.Add(new TextView("Slide text", string.Join("\n\n", slides.Select((s, i) => $"── Slide {i + 1} ──\n{Paragraphs(Load(s))}"))));
        }
        else if (Has("xl/workbook.xml") || Has("xl/workbook.bin")) Excel(r);
        else if (Has("content.xml") && Has("mimetype"))
        {
            r.Kind = "OpenDocument file";
            r.Add(new TextView("Document text", Paragraphs(Load("content.xml"))));
        }
        else if (Has("META-INF/container.xml") && z.Entries.Any(e => e.FullName.EndsWith(".opf")))
        {
            r.Kind = "EPUB book";
            var opf = z.Entries.First(e => e.FullName.EndsWith(".opf")).FullName; var dir = opf.Contains('/') ? opf[..(opf.LastIndexOf('/') + 1)] : "";
            var x = Decode.ParseXml(Load(opf));
            var files = x.Descendants().Where(e => e.Name.LocalName == "item").ToDictionary(e => (string)e.Attribute("id")!, e => (string)e.Attribute("href")!);
            var parts = x.Descendants().Where(e => e.Name.LocalName == "itemref").Select(e => files.GetValueOrDefault((string)e.Attribute("idref")!)).Where(h => h is not null && Has(dir + Uri.UnescapeDataString(h)));
            r.Add(new TextView("Book text", string.Join("\n\n", parts.Select(h => HtmlText(Load(dir + Uri.UnescapeDataString(h!)))))));
        }
        else if (Has("AndroidManifest.xml")) r.Kind = "Android app (APK)";
        else if (Has("META-INF/MANIFEST.MF")) r.Kind = "Java archive (JAR)";
        else if (Has("AppxManifest.xml") || z.Entries.Any(e => e.FullName.StartsWith("AppxMetadata/"))) r.Kind = "Windows app package";
        else if (z.Entries.Any(e => e.FullName.EndsWith(".nuspec") && !e.FullName.Contains('/'))) r.Kind = "NuGet package";
    }

    static string Paragraphs(string xml)
    {
        var sb = new StringBuilder();
        foreach (var p in Decode.ParseXml(xml).Descendants().Where(e => e.Name.LocalName is "p" or "h"))
        {
            foreach (var n in p.DescendantNodes())
                if (n is XText t && t.Parent!.Name.LocalName is not ("instrText" or "delText")) sb.Append(t.Value);
                else if (n is XElement { Name.LocalName: "tab" } tab && tab.Parent!.Name.LocalName == "r") sb.Append('\t');
                else if (n is XElement { Name.LocalName: "br" or "line-break" }) sb.Append('\n');
            sb.Append('\n');
        }
        return sb.ToString().Trim();
    }

    static string HtmlText(string html)
    {
        html = Regex.Replace(html, @"<(script|style|head)\b.*?</\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"\s+", " ");
        html = Regex.Replace(html, @"</(p|div|h\d|li|tr)>|<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        return System.Net.WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "")).Trim();
    }

    public static void Excel(Report r)
    {
        r.Kind = "Excel workbook";
        var sheets = new List<Table>();
        using var s = Files.Open(r.Source.Path);
        using var x = ExcelReaderFactory.CreateReader(s);
        do
        {
            var rows = new List<object?[]>();
            while (x.Read()) rows.Add(Enumerable.Range(0, x.FieldCount).Select(i => x.GetValue(i)).ToArray());
            int w = rows.Count == 0 ? 0 : rows.Max(a => a.Length);
            sheets.Add(Table.FromRows(x.Name, Enumerable.Range(0, w).Select(ColumnName).ToArray(), rows.ConvertAll(a => a.Length == w ? a : [.. a, .. new object?[w - a.Length]])));
        } while (x.NextResult());
        r.Summary = $"{sheets.Count} {(sheets.Count == 1 ? "sheet" : "sheets")}";
        r.Add(new TablesView("Sheets", sheets));
    }
    static string ColumnName(int i) => i < 26 ? ((char)('A' + i)).ToString() : ColumnName(i / 26 - 1) + (char)('A' + i % 26);

    public static void Archive(Report r)
    {
        var path = r.Source.Path;
        using var a = Open(path);
        var list = new List<Entry>(); bool locked = false;
        foreach (var e in a.Entries)
        {
            if (e.IsDirectory || e.Key is not { } key) continue;
            locked |= e.IsEncrypted;
            list.Add(new Entry(key, e.Size, e.LastModifiedTime, e.IsEncrypted ? "Password-protected" : e.CompressionType.ToString(), () =>
            {
                if (e.IsEncrypted) throw new InvalidDataException("This item is password-protected.");
                using var again = Open(path);
                using var s = again.Entries.First(x => x.Key == key && !x.IsDirectory).OpenEntryStream();
                return Temp.Write(key, s);
            }));
        }
        if (locked) r.Notes.Add("Some items are password-protected: their names are visible but their contents can't be opened.");
        var sum = $"{list.Count:N0} {(list.Count == 1 ? "file" : "files")} inside, {Decode.Size(list.Sum(e => Math.Max(0, e.Size ?? 0)))} unpacked";
        r.Summary = r.Summary.Length > 0 ? r.Summary : sum;
        r.Add(new EntriesView("Files inside", list));
    }
    static IArchive Open(string path) => ArchiveFactory.Open(new FileInfo(path), new ReaderOptions());

    public static void Compressed(Report r, string id)
    {
        var src = r.Source;
        var inner = Path.GetFileNameWithoutExtension(src.Name);
        if (src.Extension is ".tgz" or ".tbz2" or ".txz") inner += ".tar";
        if (inner.Length == 0 || inner == src.Name) inner = src.Name + ".unpacked";
        string Unpack()
        {
            using var f = Files.Open(src.Path);
            using Stream s = id switch
            {
                "gzip" => new System.IO.Compression.GZipStream(f, System.IO.Compression.CompressionMode.Decompress),
                "bzip2" => new BZip2Stream(f, CompressionMode.Decompress, false),
                "xz" => new XZStream(f),
                _ => new DecompressionStream(f, 0, true, false),
            };
            return Temp.Write(inner, s);
        }
        r.Summary = $"One compressed item, {Decode.Size(new FileInfo(src.Path).Length)} compressed. Double-click it to open.";
        r.Add(new EntriesView("Contents", [new Entry(inner, null, null, id, Unpack)]));
    }

    public static void Cab(Report r)
    {
        // Windows' own expand.exe handles every cabinet compression method.
        var cab = r.Source.Path;
        var (_, output) = Files.Run("expand.exe", TimeSpan.FromSeconds(60), "-D", cab);
        var list = new List<Entry>();
        foreach (var line in output.Split('\n').Select(l => l.Trim()))
        {
            var prefix = Path.GetFileName(cab) + ": ";
            int p = line.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (p < 0) continue;
            var name = line[(p + prefix.Length)..].Trim();
            if (name.Length == 0) continue;
            list.Add(new Entry(name, null, null, "", () =>
            {
                var dir = Path.GetDirectoryName(Temp.NewFile("cab"))!;
                Files.Run("expand.exe", TimeSpan.FromMinutes(2), cab, "-F:" + Path.GetFileName(name), dir);
                return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).FirstOrDefault() ?? throw new InvalidDataException("Windows couldn't unpack this item.");
            }));
        }
        if (list.Count == 0) throw new InvalidDataException("Windows couldn't list the cabinet's contents.");
        r.Summary = $"{list.Count:N0} {(list.Count == 1 ? "file" : "files")} inside";
        r.Add(new EntriesView("Files inside", list));
    }
}
