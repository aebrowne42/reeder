using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;
using Reeder.Core;

namespace Reeder.Readers;

static class EventLogs
{
    static readonly string[] Levels = ["Info", "Critical", "Error", "Warning", "Info", "Verbose"];

    public static void Read(Report r)
    {
        var path = r.Source.Path; bool etl = r.Source.Extension == ".etl";
        if (etl && Trace(path) is { } trace)
        {
            r.Summary = "Trace of events, in the order they happened";
            r.Add(new TablesView("Events", [trace]));
            return;
        }
        // Newest first where the format allows it; traces can only be read forwards.
        IEnumerable<object?[]> Rows()
        {
            using var reader = new EventLogReader(new EventLogQuery(path, PathType.FilePath) { ReverseDirection = !etl });
            while (true)
            {
                EventRecord? e; string? bad = null;
                try { e = reader.ReadEvent(); } catch (EventLogException x) { e = null; bad = x.Message; }
                if (bad is not null) { yield return [null, "", null, "", $"(unreadable event: {bad})", "", ""]; yield break; }
                if (e is null) yield break;
                using (e) yield return Row(e);
            }
        }
        if (!Rows().Any()) r.Notes.Add("There are no events in this file.");
        r.Summary = etl ? "Trace of events, in the order they happened" : "Events, newest first";
        r.Add(new TablesView("Events", [new("Events", Columns, null, Rows)]));
    }

    static readonly string[] Columns = ["Time (UTC)", "Level", "Event ID", "Source", "Message", "Details", "Computer"];

    /// <summary>Windows' tracerpt understands self-describing trace events, which the event log reader shows as raw hex.</summary>
    static Table? Trace(string path)
    {
        var xml = Temp.NewFile("trace.xml");
        try { Files.Run("tracerpt.exe", TimeSpan.FromMinutes(3), path, "-o", xml, "-of", "XML", "-y", "-lr"); } catch (TimeoutException) { return null; }
        if (!File.Exists(xml)) return null;
        IEnumerable<object?[]> Rows()
        {
            using var s = Files.Open(xml);
            using var x = System.Xml.XmlReader.Create(s, new() { CheckCharacters = false, DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
            x.MoveToContent(); x.Read();
            while (!x.EOF)
            {
                if (x.NodeType != System.Xml.XmlNodeType.Element || x.LocalName != "Event") { x.Read(); continue; }
                var e = (XElement)XNode.ReadFrom(x);
                XElement? Find(string n) => e.Descendants().FirstOrDefault(d => d.Name.LocalName == n);
                var data = e.Descendants().Where(d => d.Name.LocalName is "Data" or "ComplexData" && d.Attribute("Name") is not null).Select(d => (N: (string)d.Attribute("Name")!, V: d.Value.Trim())).ToList();
                var time = DateTimeOffset.TryParse((string?)Find("TimeCreated")?.Attribute("SystemTime"), System.Globalization.CultureInfo.InvariantCulture, out var t) ? t.UtcDateTime : (DateTime?)null;
                int.TryParse(Find("Level")?.Value, out var level); int.TryParse(Find("EventID")?.Value, out var id);
                var info = e.Elements().FirstOrDefault(c => c.Name.LocalName == "RenderingInfo");
                var msg = data.Find(d => d.N.Equals("message", StringComparison.OrdinalIgnoreCase)).V ?? info?.Elements().FirstOrDefault(c => c.Name.LocalName == "Message")?.Value.Trim() ?? info?.Elements().FirstOrDefault(c => c.Name.LocalName == "Task")?.Value.Trim();
                yield return [time, level < Levels.Length ? Levels[level] : level.ToString(), id, (string?)Find("Provider")?.Attribute("Name") ?? (string?)Find("Provider")?.Attribute("Guid"), msg, string.Join("\n", data.Select(d => $"{d.N}: {d.V}")), Find("Computer")?.Value];
            }
        }
        try { return Rows().Any() ? new Table("Events", Columns, null, Rows) : null; } catch (System.Xml.XmlException) { return null; }
    }

    static object?[] Row(EventRecord e)
    {
        string? msg = null, details = null;
        try { msg = e.FormatDescription(); } catch (EventLogException) { }
        try { details = Details(e.ToXml()); } catch (Exception x) when (x is EventLogException or System.Xml.XmlException) { }
        int level = e.Level ?? 0;
        return [e.TimeCreated?.ToUniversalTime(), level < Levels.Length ? Levels[level] : level.ToString(), e.Id, e.ProviderName ?? e.ProviderId?.ToString(), msg ?? "", details ?? "", e.MachineName];
    }

    static string Details(string xml)
    {
        var x = Decode.ParseXml(xml).Root!;
        var parts = x.Elements().Where(e => e.Name.LocalName is "EventData" or "UserData" or "ProcessingErrorData" or "BinaryEventData")
            .SelectMany(e => e.Descendants().Where(d => !d.HasElements))
            .Select(d => ((string?)d.Attribute("Name") ?? d.Name.LocalName) is var n && n == "Data" ? d.Value : $"{n}: {d.Value}");
        return string.Join("\n", parts);
    }
}
