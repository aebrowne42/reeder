using Reeder.Readers;

namespace Reeder.Core;

public static class Analyzer
{
    public static Report Analyze(Source src)
    {
        var r = new Report { Source = src };
        if (Directory.Exists(src.Path)) { Containers.Folder(r); return r; }
        try { src = Files.MakeReadable(src); }
        catch (AccessException e) { r.Kind = "Can't open this file"; r.Problem = e.Problem; r.Summary = e.Problem.Message; return r; }

        r = new Report { Source = src };
        Format f;
        try { f = Detector.Detect(src.Path, src.Extension); }
        catch (IOException e) { r.Problem = new(ProblemKind.Other, e.Message, false); r.Kind = "Can't read this file"; r.Summary = e.Message; return r; }
        r.Kind = f.Name;
        try { Read(f.Id, r); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            r.Notes.Add($"This looks like a {f.Name}, but it couldn't be fully decoded: {e.Message}");
        }
        if (r.Views.Count == 0 && f.Id != "empty") Fallback.Read(r, f);
        if (f.Id == "empty") r.Summary = "There is nothing in this file (0 bytes).";
        return r;
    }

    static void Read(string id, Report r)
    {
        switch (id)
        {
            case "sqlite": Sqlite.Read(r); break;
            case "ese": Ese.Read(r); break;
            case "registry": Registry.Read(r); break;
            case "evtx": case "etl": EventLogs.Read(r); break;
            case "text": TextFiles.Read(r); break;
            case "zip": Containers.Zip(r); break;
            case "archive": Containers.Archive(r); break;
            case "gzip": case "bzip2": case "xz": case "zstd": Containers.Compressed(r, id); break;
            case "cab": Containers.Cab(r); break;
            case "ole": Ole.Read(r); break;
            case "pdf": Documents.Pdf(r); break;
            case "pe": Programs.Read(r); break;
            case "lnk": Shell.Shortcut(r); break;
            case "cert": Programs.Certificate(r); break;
            case "image": r.Add(new Core.ImageView("Picture", r.Source.Path)); r.Summary = Decode.Size(new FileInfo(r.Source.Path).Length); break;
            case "media": r.Add(new Core.MediaView("Play", r.Source.Path)); r.Summary = Decode.Size(new FileInfo(r.Source.Path).Length); break;
            case "font": r.Add(new Core.FontView("Preview", r.Source.Path)); break;
        }
    }
}
