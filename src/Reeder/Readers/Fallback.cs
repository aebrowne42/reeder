using Reeder.Core;

namespace Reeder.Readers;

/// <summary>For formats with no decoder: say what can be told, and offer any known files embedded inside.</summary>
static class Fallback
{
    public static void Read(Report r, Format f)
    {
        var path = r.Source.Path; var size = new FileInfo(path).Length;
        var b = Files.Head(path, 32 << 20);
        var e = Decode.Entropy(b);
        var feel = b.All(x => x == 0) ? "Every byte is zero, so there's nothing in it."
            : e > 7.9 ? "The bytes look random, so it's almost certainly encrypted or compressed."
            : e > 7 ? "It's densely packed, so probably partly compressed."
            : "It isn't encrypted; the Strings tab should show some of what's in it.";
        r.Summary = $"{Decode.Size(size)}. {feel}";
        if (f.Name == "Unknown binary data" && r.Notes.Count == 0) r.Notes.Add("Reeder doesn't recognise this format. The Strings and Hex tabs show what can be read.");
        else if (f.Id == "") r.Notes.Add("Reeder recognises this format but doesn't decode it yet. The Strings and Hex tabs show what can be read.");

        var found = new List<Entry>();
        for (int i = 4; i < b.Length - 32 && found.Count < 1000; i++)
        {
            if (b[i] is not (0x89 or 0xFF or 0x25 or 0x53 or 0x4D or 0x50 or 0x72 or 0x37 or 0x4F)) continue;
            var (name, ext) = Embedded(b.AsSpan(i));
            if (name is null) continue;
            int at = i;
            found.Add(new Entry($"{name} at {at:X8}", null, null, name, () =>
            {
                using var s = Files.Open(path); s.Position = at;
                return Temp.Write($"{at:X8}{ext}", s);
            }));
        }
        if (found.Count > 0) r.Add(new EntriesView("Files found inside", found));
    }

    static (string?, string?) Embedded(ReadOnlySpan<byte> b)
    {
        if (b[0] == 0x89 && b[1..].StartsWith("PNG\r\n"u8)) return ("PNG image", ".png");
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF && (b[3] is 0xE0 or 0xE1 or 0xDB)) return ("JPEG image", ".jpg");
        if (b.StartsWith("%PDF-1."u8)) return ("PDF document", ".pdf");
        if (b.StartsWith("SQLite format 3\0"u8)) return ("SQLite database", ".db");
        if (b.StartsWith("PK\u0003\u0004"u8)) return ("ZIP archive", ".zip");
        if (b.StartsWith("regf"u8) && b[4..8].SequenceEqual(b[8..12])) return ("Registry hive", ".dat");
        if (b.StartsWith("OggS\0\u0002"u8)) return ("Ogg media", ".ogg");
        if (b.StartsWith("MZ"u8) && Detector.FromBytes(b)?.Id == "pe") return ("Windows program", ".exe");
        return (null, null);
    }
}
