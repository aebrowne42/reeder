using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Isam.Esent.Interop;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Reeder.Tests;

public class SqliteTests
{
    static SqliteConnection Db(string p, string sql)
    {
        var c = new SqliteConnection($"Data Source={p};Pooling=False"); c.Open();
        using var k = c.CreateCommand(); k.CommandText = sql; k.ExecuteNonQuery(); return c;
    }

    [Fact]
    public void Reads_rows_values_and_schema_whatever_the_extension()
    {
        var p = T.PathFor("thing.dat");
        Db(p, "create table \"odd \"\"name\"(id integer, t text, b blob); insert into \"odd \"\"name\" values (1,'héllo',x'0102'),(2,null,null); create view v as select id from \"odd \"\"name\"; create table none(x)").Dispose();
        var r = T.Open(p);
        Assert.Equal("SQLite database", r.Kind); Assert.Empty(r.Notes);
        var rows = r.Rows("odd \"name");
        Assert.Equal([1L, "héllo", new byte[] { 1, 2 }], rows[0]); Assert.Null(rows[1][1]);
        Assert.Equal(2, r.Rows("v (view)").Count);
        Assert.Equal("none", r.View<TablesView>().Tables[^1].Name);
        Assert.Contains("create table", r.View<TextView>().Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sees_uncheckpointed_changes_and_leaves_a_live_database_alone()
    {
        var p = T.PathFor("live.db");
        using var c = Db(p, "pragma journal_mode=wal; pragma wal_autocheckpoint=0; create table t(x); insert into t values (1),(2),(3)");
        string State() => string.Join("|", Directory.GetFiles(Path.GetDirectoryName(p)!).Order().Select(f => { using var s = Files.Open(f); return Path.GetFileName(f) + (f.EndsWith("-shm") ? "" : Convert.ToHexString(SHA256.HashData(s))) + File.GetLastWriteTimeUtc(f).Ticks; }));
        var before = State();
        Assert.Equal(3, T.Open(p).Rows("t").Count);
        Assert.Equal(before, State());
    }

    [Fact]
    public void A_damaged_database_still_opens_with_an_explanation()
    {
        var p = T.PathFor("bad.db"); Db(p, "create table t(x); insert into t values (1)").Dispose();
        var b = File.ReadAllBytes(p); Array.Fill(b, (byte)0xAA, 100, 2000); File.WriteAllBytes(p, b);
        var r = T.Open(p);
        Assert.Contains(r.Notes, n => n.Contains("couldn't be fully decoded"));
    }
}

public class EseTests
{
    [Fact]
    public void Reads_a_database_that_was_never_closed_properly()
    {
        var live = T.PathFor("live.edb"); var copy = T.PathFor("copy.edb"); var dir = Path.GetDirectoryName(live)! + "\\";
        using (var i = new Instance("ReederTestWriter"))
        {
            i.Parameters.Recovery = false; i.Parameters.TempDirectory = i.Parameters.SystemDirectory = i.Parameters.LogFileDirectory = dir; i.Init();
            using var s = new Session(i);
            Api.JetCreateDatabase(s, live, null, out var db, CreateDatabaseGrbit.None);
            Api.JetCreateTable(s, db, "People", 0, 100, out var t);
            Api.JetAddColumn(s, t, "Id", new JET_COLUMNDEF { coltyp = JET_coltyp.Long }, null, 0, out var id);
            Api.JetAddColumn(s, t, "Name", new JET_COLUMNDEF { coltyp = JET_coltyp.LongText, cp = JET_CP.Unicode }, null, 0, out var name);
            Api.JetBeginTransaction(s);
            for (int n = 0; n < 50; n++) { using var u = new Update(s, t, JET_prep.Insert); Api.SetColumn(s, t, id, n); Api.SetColumn(s, t, name, "Zoë " + n, System.Text.Encoding.Unicode); u.Save(); }
            Api.JetCommitTransaction(s, CommitTransactionGrbit.None);
            Api.JetCloseTable(s, t);
            Api.JetCloseDatabase(s, db, CloseDatabaseGrbit.None); Api.JetDetachDatabase(s, live);
        }
        // Mark both header pages "dirty" (state 2), as they are while a program has the database open.
        Api.JetGetDatabaseFileInfo(live, out int page, JET_DbInfo.PageSize);
        var bytes = File.ReadAllBytes(live);
        foreach (var at in new[] { 0, page })
        {
            uint Sum() { uint x = 0x89ABCDEF; for (int o = 4; o < page; o += 4) x ^= BitConverter.ToUInt32(bytes, at + o); return x; }
            Assert.Equal(BitConverter.ToUInt32(bytes, at), Sum());
            BitConverter.TryWriteBytes(bytes.AsSpan(at + 52), 2); BitConverter.TryWriteBytes(bytes.AsSpan(at), Sum());
        }
        File.WriteAllBytes(copy, bytes);
        var hash = SHA256.HashData(File.ReadAllBytes(copy));
        var r = T.Open(copy);
        Assert.Equal("Windows ESE database", r.Kind);
        Assert.Contains(r.Notes, n => n.Contains("repaired a temporary copy"));
        var rows = r.Rows("People");
        Assert.Equal(50, rows.Count); Assert.Equal([7, "Zoë 7"], rows[7]);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(copy)));
    }
}

public class RegistryTests
{
    [DllImport("advapi32", CharSet = CharSet.Unicode)] static extern int RegLoadAppKeyW(string f, out SafeRegistryHandle h, int sam, int opt, int r);

    [Fact]
    public void Reads_every_value_type_including_very_large_ones()
    {
        var p = T.PathFor("app.dat"); var big = new byte[50_000]; new Random(1).NextBytes(big);
        Assert.Equal(0, RegLoadAppKeyW(p, out var h, 0xF003F, 0, 0));
        using (var k = RegistryKey.FromHandle(h))
        {
            using var s = k.CreateSubKey(@"Ünïcode\Deep");
            s.SetValue("str", "héllo"); s.SetValue("num", 42); s.SetValue("q", 1L << 40, RegistryValueKind.QWord); s.SetValue("multi", new[] { "a", "b" }); s.SetValue("big", big); s.SetValue("", "dflt");
            for (int i = 0; i < 1500; i++) k.CreateSubKey(@"Many\k" + i).Dispose();
            k.Flush();
        }
        var r = T.Open(p);
        var v = r.Rows("All values").Where(x => (string)x[0]! == @"Ünïcode\Deep").ToDictionary(x => (string)x[1]!, x => x[3]);
        Assert.Equal("héllo", v["str"]); Assert.Equal(42u, v["num"]); Assert.Equal(1L << 40, v["q"]); Assert.Equal(new[] { "a", "b" }, v["multi"]); Assert.Equal(big, v["big"]); Assert.Equal("dflt", v["(Default)"]);
        Assert.StartsWith("1,504 keys, 6 values", r.Summary);
        Assert.Equal(1500, r.View<TreeView>().Root.Children.First(n => n.Name.EndsWith("Many")).Children.Count());
    }
}
