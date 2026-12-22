global using System.IO;
global using Reeder.Core;
global using Xunit;
using System.IO.Compression;
using System.Text;

namespace Reeder.Tests;

static class T
{
    static T() => AppDomain.CurrentDomain.ProcessExit += (_, _) => { Temp.Cleanup(); try { Directory.Delete(Dir, true); } catch (IOException) { } };
    public static readonly string Dir = Directory.CreateTempSubdirectory("reeder-tests-").FullName;
    public static string PathFor(string name) { var d = Path.Combine(Dir, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return Path.Combine(d, name); }
    public static string Make(string name, byte[] b) { var p = PathFor(name); File.WriteAllBytes(p, b); return p; }
    public static string Make(string name, string s) => Make(name, Encoding.UTF8.GetBytes(s));
    public static Report Open(string path) => Analyzer.Analyze(Source.FromPath(path));
    public static V View<V>(this Report r, string? title = null) where V : View => r.Views.OfType<V>().First(v => title is null || v.Title == title);
    public static List<object?[]> Rows(this Report r, string? table = null) => r.Views.OfType<TablesView>().SelectMany(t => t.Tables).First(t => table is null || t.Name == table).Rows().ToList();
    public static string Read(this Entry e) => File.ReadAllText(e.Extract!());
    public static string Zip(string name, params (string Name, string Text)[] items)
    {
        var p = PathFor(name);
        using var z = ZipFile.Open(p, ZipArchiveMode.Create);
        foreach (var i in items) { using var w = new StreamWriter(z.CreateEntry(i.Name).Open()); w.Write(i.Text); }
        return p;
    }
    public static string Tar(string name, string option)
    {
        var src = Make("hello.txt", "hello from inside"); var p = PathFor(name);
        var (code, o) = Files.Run("tar.exe", TimeSpan.FromSeconds(30), option, "-cf", p, "-C", Path.GetDirectoryName(src)!, "hello.txt");
        Assert.True(code == 0, o); return p;
    }
}
