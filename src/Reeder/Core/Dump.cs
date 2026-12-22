using System.Text;

namespace Reeder.Core;

public static class Dump
{
    public static string Text(Report r, int rows = 5)
    {
        var sb = new StringBuilder($"KIND: {r.Kind}\nSUMMARY: {r.Summary}\n");
        foreach (var n in r.Notes) sb.Append($"NOTE: {n}\n");
        if (r.Problem is { } p) sb.Append($"PROBLEM: {p.Kind}, admin may help: {p.AdminMayHelp}\n");
        foreach (var v in r.Views)
        {
            sb.Append($"\n=== {v.Title} ({v.GetType().Name})\n");
            switch (v)
            {
                case TextView t: sb.Append(t.Text.Length > 1500 ? t.Text[..1500] + "…" : t.Text).Append('\n'); break;
                case TablesView ts:
                    foreach (var t in ts.Tables)
                    {
                        sb.Append($"--- {t.Name} [{t.Count?.ToString() ?? "?"}] {string.Join(" | ", t.Columns)}\n");
                        foreach (var row in t.Rows().Take(rows)) sb.Append("  ").Append(string.Join(" | ", row.Select(c => Decode.Cell(c) is var s && s.Length > 80 ? s[..80] + "…" : s))).Append('\n');
                    }
                    break;
                case TreeView t: Tree(sb, t.Root, 0); break;
                case EntriesView es: foreach (var e in es.Entries.Take(rows * 3)) sb.Append($"  {e.Name}  {e.Size}  {e.Info}\n"); break;
            }
        }
        return sb.ToString();
    }
    static void Tree(StringBuilder sb, Node n, int depth)
    {
        sb.Append(' ', depth * 2).Append(n.Display).Append('\n');
        if (depth < 3) foreach (var c in n.Children.Take(5)) Tree(sb, c, depth + 1);
    }
}
