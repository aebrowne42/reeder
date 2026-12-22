using System.Text;
using Reeder.Core;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Reeder.Readers;

static class Documents
{
    public static void Pdf(Report r)
    {
        r.Add(new PdfView("Pages", r.Source.Path));
        using var d = PdfDocument.Open(Files.ReadAll(r.Source.Path));
        var sb = new StringBuilder(); bool any = false;
        for (int i = 1; i <= d.NumberOfPages; i++)
        {
            string t; try { t = ContentOrderTextExtractor.GetText(d.GetPage(i), true).Trim(); } catch (Exception e) when (e is not OutOfMemoryException) { t = $"(couldn't extract: {e.Message})"; }
            any |= t.Length > 0;
            sb.Append($"── Page {i} ──\n{t}\n\n");
        }
        r.Summary = $"{d.NumberOfPages} {(d.NumberOfPages == 1 ? "page" : "pages")}" + (string.IsNullOrWhiteSpace(d.Information.Title) ? "" : $", “{d.Information.Title}”");
        if (any) r.Add(new TextView("Text", sb.ToString())); else r.Notes.Add("There is no selectable text; the pages are probably scanned pictures.");
    }
}
