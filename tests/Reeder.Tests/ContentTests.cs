using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Reeder.Tests;

public class ContentTests
{
    [Fact]
    public void Text_encodings()
    {
        const string s = "Grüße, こんにちは, plain words\nsecond line";
        Assert.Equal(s, T.Open(T.Make("a", Encoding.UTF8.GetBytes(s))).View<TextView>().Text);
        Assert.Equal(s, T.Open(T.Make("a", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(s)])).View<TextView>().Text);
        const string l = "plain utf-16 words without any byte order mark";
        Assert.Equal(l, T.Open(T.Make("a", Encoding.Unicode.GetBytes(l))).View<TextView>().Text);
        const string w = "Un café très agréable, s'il vous plaît, monsieur";
        Assert.Equal(w, T.Open(T.Make("a", Encoding.Latin1.GetBytes(w))).View<TextView>().Text);
    }

    [Fact]
    public void Json_lines_csv_and_xml()
    {
        var j = T.Open(T.Make("x", "[{\"a\":1,\"b\":\"x\"},{\"a\":2}]")); Assert.Equal([2L, null], j.Rows()[1]);
        var l = T.Open(T.Make("x.log", "{\"a\":1}\n{\"a\":2}\n{\"b\":3}\n")); Assert.Equal("JSON Lines data", l.Kind); Assert.Equal(3, l.Rows().Count);
        var c = T.Open(T.Make("x.csv", "name,note\r\nAnn,\"said \"\"hi, all\"\"\nthen left\"\r\n")); Assert.Equal(["Ann", "said \"hi, all\"\nthen left"], c.Rows()[0]);
        Assert.Equal("a", T.Open(T.Make("x", "<a b='1'><c>t</c></a>")).View<TreeView>().Root.Name);
    }

    [Fact]
    public void Xml_cannot_pull_in_other_files()
    {
        var secret = T.Make("secret.txt", "TOPSECRET");
        var r = T.Open(T.Make("x.xml", $"<!DOCTYPE a [<!ENTITY e SYSTEM \"{new Uri(secret)}\">]><a>&e;</a>"));
        Assert.DoesNotContain("TOPSECRET", Dump.Text(r));
    }

    [Fact]
    public void Dates_and_nested_values_are_decoded()
    {
        Assert.Equal("Unix milliseconds", Decode.DateColumn("TIME", ["1783564666826", null, "", "1783565879370"]));
        Assert.Equal("2026-07-09 02:37:46", Decode.DateFor("1783564666826", "Unix milliseconds"));
        Assert.Null(Decode.DateColumn("TIME", ["1783564666826", "n/a"])); Assert.Null(Decode.DateColumn("size", [1783564666L]));
        Assert.Contains("2026-07-09 02:37:46 UTC", Decode.Explain(DateTime.Parse("2026-07-09T02:37:46Z").ToFileTimeUtc()));
        Assert.Contains("\"a\": 1", Decode.Explain("{\"a\":1}"));
        Assert.Contains("hello there world", Decode.Explain(Convert.ToBase64String("hello there world!"u8)));
    }

    [Fact]
    public void Programs_certificates_and_shortcuts()
    {
        var r = T.Open(Path.Combine(Environment.SystemDirectory, "version.dll"));
        Assert.Equal("Windows library", r.Kind); Assert.Contains(r.Rows("Functions it provides"), x => (string)x[1]! == "GetFileVersionInfoW"); Assert.NotEmpty(r.Rows("Functions it uses"));
        using var k = RSA.Create(2048); var q = new CertificateRequest("CN=Test Cert", k, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = q.CreateSelfSigned(DateTimeOffset.Now, DateTimeOffset.Now.AddDays(1));
        Assert.Equal("Test Cert", T.Open(T.Make("a.cer", cert.RawData)).Summary); Assert.Equal("Test Cert", T.Open(T.Make("a.pem", cert.ExportCertificatePem())).Summary);
    }

    [Fact]
    public void Pdf_text()
    {
        var b = new UglyToad.PdfPig.Writer.PdfDocumentBuilder(); var f = b.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        b.AddPage(UglyToad.PdfPig.Content.PageSize.A4).AddText("Hello from a PDF", 12, new(50, 700), f);
        Assert.Contains("Hello from a PDF", T.Open(T.Make("a.pdf", b.Build())).View<TextView>().Text);
    }

    [Fact]
    public void Unknown_data_gets_strings_and_embedded_files()
    {
        var junk = new byte[5000]; new Random(3).NextBytes(junk);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var p = T.Make("x.zzz", [0, 1, 2, 3, .. junk, .. "find me please"u8, 0, .. Encoding.Unicode.GetBytes("wide words here"), 0, 1, .. png]);
        var r = T.Open(p);
        Assert.Equal("Unknown binary data", r.Kind);
        Assert.Contains(r.View<EntriesView>().Entries, e => e.Info == "PNG image" && T.Open(e.Extract!()).Kind == "PNG image");
        var s = Decode.Strings(p).ToList();
        Assert.Contains(s, x => ((string)x[2]!).Contains("find me please")); Assert.Contains(s, x => (string)x[1]! == "UTF-16" && ((string)x[2]!).EndsWith("wide words here"));
    }

    [Fact]
    public void Problems_are_explained()
    {
        Assert.Equal(ProblemKind.Missing, T.Open(@"C:\no such folder\x.db").Problem!.Kind);
        Assert.Contains("nothing", T.Open(T.Make("e.db", "")).Summary);
        var p = T.Make("locked.bin", "abc");
        using var hold = new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (!Files.IsAdmin) { var x = T.Open(p).Problem!; Assert.Equal(ProblemKind.Locked, x.Kind); Assert.True(x.AdminMayHelp); }
    }
}

/// <summary>Cuts short and scrambles valid files; opening one must always finish and never throw.</summary>
public class DamageTests
{
    public static TheoryData<string> Kinds => ["zip", "7z", "gz", "dll", "json", "pdf", "hive", "ico", "lnk"];

    static byte[] Sample(string k) => k switch
    {
        "zip" => File.ReadAllBytes(T.Zip("a.zip", ("a.txt", "aaaa"), ("word/document.xml", "<a/>"))),
        "7z" => File.ReadAllBytes(T.Tar("a.7z", "-a")), "gz" => File.ReadAllBytes(T.Tar("a.tar.gz", "-z")),
        "dll" => File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "version.dll")),
        "json" => Encoding.UTF8.GetBytes("{\"a\":[1,2,{\"b\":null}]}"),
        "pdf" => new UglyToad.PdfPig.Writer.PdfDocumentBuilder().Build(),
        "hive" => File.ReadAllBytes(@"C:\Users\Default\NTUSER.DAT"),
        "ico" => [0, 0, 1, 0, 1, 0, 16, 16, 0, 0, 1, 0, 32, 0, 40, 0, 0, 0, 22, 0, 0, 0, .. new byte[64]],
        _ => [0x4C, 0, 0, 0, 1, 0x14, 2, 0, 0, 0, 0, 0, 0xC0, 0, 0, 0, 0, 0, 0, 0x46, .. new byte[80]],
    };

    [Theory, MemberData(nameof(Kinds))]
    public async Task Damaged_files_never_crash(string kind)
    {
        var good = Sample(kind); var rnd = new Random(42);
        for (int i = 0; i < 12; i++)
        {
            var b = (byte[])good.Clone();
            if (i % 3 == 0) b = b[..rnd.Next(1, b.Length)];
            else for (int n = 0; n < 1 + b.Length / 500; n++) b[rnd.Next(Math.Min(4, b.Length - 1), b.Length)] = (byte)rnd.Next(256);
            var p = T.Make("x." + (kind == "hive" ? "dat" : kind), b);
            var work = Task.Run(() => { var r = T.Open(p); foreach (var t in r.Views.OfType<TablesView>().SelectMany(v => v.Tables)) try { t.Rows().Take(3000).Count(); } catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException)) { } });
            Assert.True(await Task.WhenAny(work, Task.Delay(20_000)) == work, $"{kind} #{i} hung"); await work;
        }
    }
}
