using Microsoft.Data.Sqlite;
using Reeder.Core;

namespace Reeder.Readers;

static class Sqlite
{
    const long CopyLimit = 2L << 30;

    public static void Read(Report r)
    {
        var path = r.Source.Path;
        string cs;
        if (new FileInfo(path).Length <= CopyLimit)
        {
            // Work on a snapshot (plus any not-yet-merged changes) so the owning program is never disturbed.
            var copy = Temp.Copy(path);
            foreach (var side in new[] { "-wal", "-journal" })
                try { if (File.Exists(path + side)) { using var s = Files.Open(path + side); using var o = File.Create(copy + side); s.CopyTo(o); if (s.Length > 0 && side == "-wal") r.Notes.Add("Includes recent changes from the database's -wal file."); } }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { r.Notes.Add($"Recent changes in {Path.GetFileName(path)}{side} couldn't be read, so the newest data may be missing."); }
            cs = new SqliteConnectionStringBuilder { DataSource = copy, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString();
        }
        else
        {
            cs = new SqliteConnectionStringBuilder { DataSource = new Uri(path).AbsoluteUri + "?immutable=1", Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
            r.Notes.Add("Large database: reading it in place. Changes still in its -wal file aren't shown.");
        }

        using var c = Open(cs);
        var tables = new List<Table>(); var schema = new List<string>(); var broken = new List<string>();
        var budget = System.Diagnostics.Stopwatch.StartNew();
        var items = Query(c, "select name, type, sql from sqlite_master order by type, name").ToList();
        foreach (var it in items)
        {
            string name = (string)it[0]!, type = (string)it[1]!;
            if (it[2] is string sql) schema.Add(sql + ";");
            if (type is not ("table" or "view")) continue;
            var q = Quote(name);
            try
            {
                string[] cols;
                using (var cmd = c.CreateCommand()) { cmd.CommandText = $"select * from {q} limit 0"; using var rd = cmd.ExecuteReader(); cols = Enumerable.Range(0, rd.FieldCount).Select(rd.GetName).ToArray(); }
                long? count = null;
                if (type == "table" && budget.Elapsed < TimeSpan.FromSeconds(4)) count = (long)Query(c, $"select count(*) from {q}").First()[0]!;
                tables.Add(new Table(name + (type == "view" ? " (view)" : ""), cols, count, () => Stream(cs, $"select * from {q}")));
            }
            catch (SqliteException) { broken.Add(name); }
        }
        if (broken.Count > 0) r.Notes.Add("Couldn't read (needs the owning program's extensions, or damaged): " + string.Join(", ", broken));
        // Tables with data first; empty ones sink to the bottom.
        tables = [.. tables.OrderBy(t => t.Count == 0).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
        r.Summary = $"{tables.Count} tables, {tables.Count(t => t.Count is null or > 0)} with data, {tables.Sum(t => t.Count ?? 0):N0} rows in total";
        r.Add(new TablesView("Tables", tables));
        if (schema.Count > 0) r.Add(new TextView("Structure (SQL)", string.Join("\n\n", schema), ".sql"));
    }

    static SqliteConnection Open(string cs)
    {
        var c = new SqliteConnection(cs); c.Open();
        // Text columns can hold invalid UTF-8; and many Windows databases use collations we don't have.
        foreach (var n in new[] { "NOCASE_UNICODE", "UNICODE", "LOCALIZED", "UNICODE_EN-US_CI", "NoCaseUnicode" }) c.CreateCollation(n, (a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase));
        return c;
    }
    static string Quote(string n) => "\"" + n.Replace("\"", "\"\"") + "\"";
    static IEnumerable<object?[]> Stream(string cs, string sql) { using var c = Open(cs); foreach (var row in Query(c, sql)) yield return row; }
    static IEnumerable<object?[]> Query(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand(); cmd.CommandText = sql;
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            var row = new object?[rd.FieldCount];
            for (int i = 0; i < row.Length; i++) row[i] = rd.IsDBNull(i) ? null : rd.GetValue(i);
            yield return row;
        }
    }
}
