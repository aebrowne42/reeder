using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Reeder.Core;

namespace Reeder.Readers;

static class TextFiles
{
    const int Limit = 32 << 20;

    public static void Read(Report r)
    {
        var path = r.Source.Path; var ext = r.Source.Extension;
        long size = new FileInfo(path).Length;
        var bytes = Files.Head(path, Limit);
        var enc = Decode.DetectEncoding(bytes) ?? Encoding.Latin1;
        var text = enc.GetString(bytes).TrimStart('\uFEFF');
        bool whole = size <= Limit;
        if (!whole) r.Notes.Add($"Showing the first {Decode.Size(Limit)} of {Decode.Size(size)}.");
        r.Kind = r.Kind == "Text file" ? Name(ext) : r.Kind;
        r.Summary = $"{text.Count(c => c == '\n') + 1:N0} lines, {enc.WebName.ToUpperInvariant()}, {Decode.Size(size)}";

        var lead = text.AsSpan().TrimStart();
        bool shown = false;
        if (lead.Length > 0 && lead[0] is '{' or '[') shown = whole && Json(r, text) || JsonLines(r, text, whole);
        else if (lead.Length > 0 && lead[0] == '<' && whole && ext is not (".html" or ".htm")) shown = Xml(r, text);
        else if (Csv.Sniff(text, ext) is { } sep)
        {
            var header = Csv.Parse(new StringReader(text), sep).First();
            var cols = header.Select((h, i) => string.IsNullOrWhiteSpace(h) ? $"Column {i + 1}" : h).ToArray();
            r.Kind = "Table (CSV)"; shown = true;
            r.Add(new TablesView("Table", [new("Rows", cols, null, () => Csv.Parse(new StringReader(text), sep).Skip(1).Select(x => x.Cast<object?>().ToArray()))]));
        }
        r.Add(new TextView(shown ? "Original text" : "Text", text, ext));
    }

    static string Name(string ext) => ext switch
    {
        ".log" => "Log file", ".ini" or ".inf" or ".cfg" or ".conf" => "Settings file", ".md" => "Markdown document", ".html" or ".htm" => "Web page (source)",
        ".ps1" or ".bat" or ".cmd" or ".sh" or ".py" or ".js" or ".ts" or ".cs" or ".cpp" or ".c" or ".h" or ".java" or ".rs" or ".go" => "Source code", ".reg" => "Registry export", ".eml" => "Email message", _ => "Text file",
    };

    static bool Json(Report r, string text)
    {
        JsonDocument d;
        try { d = JsonDocument.Parse(text, Decode.Lenient); } catch (JsonException) { return false; }
        r.Kind = "JSON data";
        var root = d.RootElement;
        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Object))
            r.Add(new TablesView("Table", [ObjectTable(root.EnumerateArray().ToList())]));
        r.Add(new TreeView("Tree", JsonNode("(root)", root)));
        r.Add(new TextView("Formatted", Decode.Structured(text)!.Value.Body, ".json"));
        return true;
    }

    static bool JsonLines(Report r, string text, bool whole)
    {
        var items = new List<JsonElement>(); int bad = 0;
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { using var d = JsonDocument.Parse(line, Decode.Lenient); if (d.RootElement.ValueKind == JsonValueKind.Object) items.Add(d.RootElement.Clone()); else bad++; }
            catch (JsonException) { if (++bad > 5 && items.Count < bad) return false; }
        }
        if (items.Count < 2 || bad > items.Count / 10 + 1) return false;
        if (bad > (whole ? 0 : 1)) r.Notes.Add($"{bad} lines weren't valid JSON and aren't in the table.");
        r.Kind = "JSON Lines data";
        r.Add(new TablesView("Table", [ObjectTable(items)]));
        return true;
    }

    static Table ObjectTable(List<JsonElement> items)
    {
        var cols = items.Take(2000).SelectMany(i => i.EnumerateObject().Select(p => p.Name)).Distinct().Take(200).ToArray();
        return new Table("Items", cols, items.Count, () => items.Select(i => Array.ConvertAll(cols, c => i.TryGetProperty(c, out var v) ? Scalar(v) : null)));
    }

    static object? Scalar(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => null, JsonValueKind.String => e.GetString(), JsonValueKind.True => true, JsonValueKind.False => false,
        JsonValueKind.Number when e.TryGetInt64(out var l) => l, _ => e.GetRawText(),
    };

    static Node JsonNode(string name, JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => new($"{name}  {{{e.EnumerateObject().Count()}}}", null, () => e.EnumerateObject().Select(p => JsonNode(p.Name, p.Value))),
        JsonValueKind.Array => new($"{name}  [{e.GetArrayLength()}]", null, () => e.EnumerateArray().Select((x, i) => JsonNode($"[{i}]", x))),
        _ => new(name, Scalar(e) ?? "null"),
    };

    static bool Xml(Report r, string text)
    {
        XDocument d;
        try { d = Decode.ParseXml(text); } catch (XmlException) { return false; }
        r.Kind = r.Source.Extension == ".svg" ? "SVG drawing (source)" : "XML data";
        r.Add(new TreeView("Tree", XmlNode(d.Root!)));
        r.Add(new TextView("Formatted", d.ToString(), ".xml"));
        return true;
    }

    static Node XmlNode(XElement e)
    {
        bool branch = e.HasElements || e.HasAttributes;
        return new Node(e.Name.LocalName, e.HasElements || e.Value.Length == 0 ? null : e.Value, !branch ? null : () =>
            e.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => new Node("@" + a.Name.LocalName, a.Value)).Concat(e.Elements().Select(XmlNode)));
    }
}

public static class Csv
{
    public static char? Sniff(string text, string ext)
    {
        if (ext == ".tsv") return '\t';
        var lines = text.Split('\n', 12).Take(11).Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) return null;
        var best = new[] { ',', ';', '\t', '|' }.Select(c => (c, n: lines[0].Count(x => x == c))).MaxBy(x => x.n);
        if (ext == ".csv") return best.n > 0 ? best.c : ',';
        // Without a .csv name, demand several lines that all split the same way.
        if (ext is not ("" or ".txt" or ".dat" or ".log") || lines.Count < 4 || best.n < 2) return null;
        return lines.Take(10).All(l => l.Count(x => x == best.c) == best.n) ? best.c : null;
    }

    public static IEnumerable<string[]> Parse(TextReader r, char sep)
    {
        var row = new List<string>(); var f = new StringBuilder(); bool quoted = false, any = false; int c;
        while ((c = r.Read()) >= 0)
        {
            char ch = (char)c; any = true;
            if (quoted) { if (ch != '"') f.Append(ch); else if (r.Peek() == '"') { r.Read(); f.Append('"'); } else quoted = false; }
            else if (ch == '"' && f.Length == 0) quoted = true;
            else if (ch == sep) { row.Add(f.ToString()); f.Clear(); }
            else if (ch == '\n') { row.Add(f.ToString()); f.Clear(); if (row.Count > 1 || row[0].Length > 0) yield return row.ToArray(); row.Clear(); any = false; }
            else if (ch != '\r') f.Append(ch);
        }
        if (any) { row.Add(f.ToString()); yield return row.ToArray(); }
    }
}
