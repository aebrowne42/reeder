using Reeder.Core;

namespace Reeder.Readers;

/// <summary>Asks Windows itself: shortcut targets, and the same properties Explorer's Details tab shows.</summary>
static class Shell
{
    static T OnSta<T>(Func<T> f)
    {
        T result = default!; Exception? error = null;
        var t = new Thread(() => { try { result = f(); } catch (Exception e) { error = e; } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        return error is null ? result : throw new InvalidDataException(error.Message, error);
    }
    static dynamic Com(string id) => Activator.CreateInstance(Type.GetTypeFromProgID(id) ?? throw new NotSupportedException(id + " isn't available."))!;

    public static void Shortcut(Report r)
    {
        var path = r.Source.Path;
        if (r.Source.Extension != ".lnk") path = Temp.Write(r.Source.Name + ".lnk", Files.ReadAll(path, 16 << 20));
        var rows = OnSta(() =>
        {
            dynamic s = Com("WScript.Shell").CreateShortcut(path); // loads an existing shortcut; nothing is saved or launched
            return new List<(string, object?)> { ("Points to", (string)s.TargetPath), ("Arguments", (string)s.Arguments), ("Starts in", (string)s.WorkingDirectory), ("Description", (string)s.Description), ("Icon", (string)s.IconLocation), ("Shortcut key", (string)s.Hotkey) };
        });
        var target = rows[0].Item2 as string;
        r.Summary = string.IsNullOrEmpty(target) ? "Points to a Windows item rather than a file" : "Points to " + target;
        r.Add(new TablesView("Shortcut", [Table.FromPairs("Shortcut", rows.Where(x => x.Item2 is not (null or "")))]));
    }

    /// <summary>Targets of many shortcuts at once, for jump lists.</summary>
    public static List<object?[]> Targets(IReadOnlyList<string> links) => OnSta(() =>
    {
        dynamic shell = Com("WScript.Shell"); var rows = new List<object?[]>();
        foreach (var l in links)
            try { dynamic s = shell.CreateShortcut(l); if ((string)s.TargetPath is { Length: > 0 } t) rows.Add([t, (string)s.Arguments]); }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        return rows;
    });

    public static Table Properties(Source src)
    {
        var fi = new FileInfo(src.Path);
        var rows = new List<(string, object?)> { ("Name", src.Name), ("Location", src.Parent is null ? Path.GetDirectoryName(src.Path) : "Inside " + src.Parent.Trail) };
        if (fi.Exists) rows.Add(("Size", $"{Decode.Size(fi.Length)} ({fi.Length:N0} bytes)"));
        if (src.Parent is null) rows.AddRange([("Created", fi.CreationTime), ("Modified", fi.LastWriteTime), ("Attributes", fi.Attributes.ToString())]);
        try
        {
            rows.AddRange(OnSta(() =>
            {
                var list = new List<(string, object?)>();
                dynamic folder = Com("Shell.Application").NameSpace(Path.GetDirectoryName(src.Path)); dynamic? item = folder?.ParseName(Path.GetFileName(src.Path));
                if (item is null) return list;
                for (int i = 0; i < 330; i++)
                {
                    string label = folder!.GetDetailsOf(null, i), value = folder.GetDetailsOf(item, i);
                    if (label.Length == 0 || string.IsNullOrWhiteSpace(value) || Skip.Contains(label)) continue;
                    list.Add((label, value.Replace("\u200E", "").Replace("\u200F", "")));
                }
                return list;
            }));
        }
        catch (InvalidDataException) { /* Explorer has nothing to add */ }
        return Table.FromPairs("Properties", rows);
    }
    static readonly HashSet<string> Skip = ["Name", "Size", "Date modified", "Date created", "Attributes", "Path", "Folder", "Folder path", "Folder name", "Filename", "Space free", "Total size", "Computer", "Link status", "Sharing status", "Shared", "Space used", "Perceived type", "Rating", "Availability status"];
}
