using OpenMcdf;

namespace Reeder.Tests;

public class ContainerTests
{
    [Fact]
    public void Zip_items_open_and_cannot_escape_the_temp_folder()
    {
        var r = T.Open(T.Zip("a.bin", ("in/data.json", "{\"a\":1}"), (@"..\..\..\evil.txt", "x"), ("../../CON.txt", "y")));
        Assert.Equal("ZIP archive", r.Kind);
        var e = r.View<EntriesView>().Entries;
        Assert.Equal(3, e.Count);
        foreach (var i in e) Assert.StartsWith(Temp.Root, Path.GetFullPath(i.Extract!()));
        Assert.Equal("JSON data", T.Open(e[0].Extract!()).Kind);
    }

    [Theory]
    [InlineData("a.7z", "-a"), InlineData("a.tar", "-a")]
    public void Archives(string name, string opt)
    {
        var r = T.Open(T.Tar(name, opt));
        Assert.Equal("hello from inside", r.View<EntriesView>().Entries.Single(e => e.Name == "hello.txt").Read());
    }

    [Theory]
    [InlineData("a.tar.gz", "-z"), InlineData("a.tar.bz2", "-j"), InlineData("a.tar.xz", "-J"), InlineData("a.tar.zst", "--zstd"), InlineData("a.tgz", "-z")]
    public void Compressed_then_archived(string name, string opt)
    {
        var inner = T.Open(T.Open(T.Tar(name, opt)).View<EntriesView>().Entries.Single().Extract!());
        Assert.Equal("TAR archive", inner.Kind);
        Assert.Equal("hello from inside", inner.View<EntriesView>().Entries.Single().Read());
    }

    [Fact]
    public void Office_files_show_their_text()
    {
        const string W = "xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'", A = "xmlns:a='http://schemas.openxmlformats.org/drawingml/2006/main'";
        var doc = T.Open(T.Zip("x.docx", ("[Content_Types].xml", "<Types/>"), ("word/document.xml", $"<w:document {W}><w:body><w:p><w:r><w:t>First</w:t></w:r><w:r><w:t> line</w:t></w:r></w:p><w:p><w:r><w:t>Second</w:t></w:r></w:p></w:body></w:document>")));
        Assert.Equal("Word document", doc.Kind); Assert.Equal("First line\nSecond", doc.View<TextView>().Text);
        var ppt = T.Open(T.Zip("x.pptx", ("ppt/slides/slide10.xml", $"<s {A}><a:p><a:t>Ten</a:t></a:p></s>"), ("ppt/slides/slide2.xml", $"<s {A}><a:p><a:t>Two</a:t></a:p></s>")));
        Assert.Matches("(?s)Two.*Ten", ppt.View<TextView>().Text);
        var xl = T.Open(T.Zip("x.xlsx",
            ("[Content_Types].xml", "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/></Types>"),
            ("_rels/.rels", "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='r1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument' Target='xl/workbook.xml'/></Relationships>"),
            ("xl/workbook.xml", "<workbook xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main' xmlns:r='http://schemas.openxmlformats.org/officeDocument/2006/relationships'><sheets><sheet name='Budget' sheetId='1' r:id='rId1'/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='rId1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet' Target='worksheets/sheet1.xml'/></Relationships>"),
            ("xl/worksheets/sheet1.xml", "<worksheet xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'><sheetData><row r='1'><c r='A1'><v>12</v></c><c r='B1' t='inlineStr'><is><t>rent</t></is></c></row></sheetData></worksheet>")));
        Assert.Equal("Excel workbook", xl.Kind); Assert.Equal([12.0, "rent"], xl.Rows("Budget")[0]);
    }

    [Fact]
    public void Outlook_message()
    {
        var p = T.PathFor("m.msg");
        using (var root = RootStorage.Create(p))
        {
            void Put(string n, string v) { using var s = root.CreateStream(n); s.Write(System.Text.Encoding.Unicode.GetBytes(v)); }
            Put("__properties_version1.0", "x"); Put("__substg1.0_0037001F", "Lunch?"); Put("__substg1.0_1000001F", "At noon."); Put("__substg1.0_0C1A001F", "Sam");
            root.Flush();
        }
        var r = T.Open(p);
        Assert.True(r.Notes.Count == 0, string.Join("; ", r.Notes));
        Assert.Equal("Outlook message", r.Kind); Assert.Equal("Lunch?", r.Summary); Assert.Contains("At noon.", r.View<TextView>().Text);
        Assert.NotEmpty(File.ReadAllBytes(r.View<EntriesView>().Entries.First(e => e.Name.Contains("0037")).Extract!()));
    }
}
