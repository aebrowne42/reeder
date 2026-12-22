using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Reeder.Core;

/// <summary>Turns raw values into something a person can read.</summary>
public static class Decode
{
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 256 };

    static Decode() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string Size(long n)
    {
        string[] u = ["bytes", "KB", "MB", "GB", "TB"]; double d = n; int i = 0;
        while (d >= 1024 && i < 4) { d /= 1024; i++; }
        return i == 0 ? $"{n:N0} {(n == 1 ? "byte" : "bytes")}" : $"{d:0.#} {u[i]}";
    }

    public static string Date(DateTime d) => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>One-line rendering for grids and trees.</summary>
    public static string Cell(object? v)
    {
        switch (v)
        {
            case null: return "";
            case byte[] b:
                if (b.Length == 0) return "(empty)";
                if (b.Length == 8 && Dates(BitConverter.ToInt64(b)).FirstOrDefault(d => d.Name == "Windows FILETIME") is { Name: not null } ft) return Date(ft.Date);
                if (Text(b) is { } t) return Line(t);
                var kind = Detector.FromBytes(b);
                return kind is not null ? $"[{Size(b.Length)}: {kind.Name}]" : $"[{Size(b.Length)}] {Convert.ToHexString(b, 0, Math.Min(24, b.Length))}{(b.Length > 24 ? "…" : "")}";
            case DateTime d: return Date(d);
            case string[] a: return Line(string.Join(" | ", a));
            case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
            default: return Line(v.ToString() ?? "");
        }
    }

    static string Line(string s)
    {
        if (s.Length > 400) s = s[..400] + "…";
        return s.IndexOfAny(['\r', '\n', '\t', '\0']) < 0 ? s : s.Replace("\r\n", " ⏎ ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Replace("\0", "");
    }

    /// <summary>Full, multi-section explanation of one value for the detail pane.</summary>
    public static string Explain(object? v)
    {
        if (v is null) return "(no value / NULL)";
        var sb = new StringBuilder();
        void Section(string title, string body) => sb.Append(sb.Length > 0 ? "\n\n" : "").Append("── ").Append(title).Append(" ──\n").Append(body);
        if (v is byte[] b)
        {
            var kind = Detector.FromBytes(b);
            Section("Binary value", Size(b.Length) + (kind is null ? "" : $"\nLooks like: {kind.Name}"));
            if (Text(b) is { } t) Section("As text", Structured(t)?.Body ?? t);
            if (b.Length == 16) Section("As GUID", new Guid(b).ToString("B"));
            if (b.Length == 8) foreach (var (n, d) in Dates(BitConverter.ToInt64(b))) Section("As date", $"{Date(d)} UTC  ({n})");
            Section(b.Length > 4096 ? "Hex (first 4 KB)" : "Hex", Hex(b.AsSpan(0, Math.Min(b.Length, 4096)), 0));
            return sb.ToString();
        }
        if (v is string[] a) v = string.Join("\n", a);
        var s = v as string ?? Cell(v);
        var st = v is string ? Structured(s) : null;
        if (st is { } nice) Section(nice.Kind + ", formatted", nice.Body);
        Section(st is not null ? "Original" : v is string ? $"Text, {s.Length:N0} characters" : v.GetType().Name, s);
        if (AsInteger(v) is { } num)
        {
            if (v is not string) Section("Hex", "0x" + num.ToString("X"));
            var dates = Dates(num).ToList();
            if (dates.Count > 0) Section("Could be a date", string.Join("\n", dates.Select(d => $"{Date(d.Date)} UTC  /  {Date(d.Date.ToLocalTime())} your time   ({d.Name})")));
        }
        else if (v is string)
        {
            if (st is null && Base64(s) is { } raw)
                Section("Decoded from Base64", Text(raw) is { } t ? Structured(t)?.Body ?? t
                    : (Detector.FromBytes(raw) is { } k ? k.Name + "\n" : "") + Hex(raw.AsSpan(0, Math.Min(raw.Length, 1024)), 0));
            if (s.Contains('%') && Uri.UnescapeDataString(s) is var u && u != s) Section("URL-decoded", u);
        }
        return sb.ToString();
    }

    public static (string Kind, string Body)? Structured(string s)
    {
        var t = s.AsSpan().Trim();
        if (t.Length < 2) return null;
        if (t[0] is '{' or '[')
            try { using var d = JsonDocument.Parse(s, Lenient); return ("JSON", JsonSerializer.Serialize(d.RootElement, Pretty)); } catch (JsonException) { }
        if (t[0] == '<')
            try { return ("XML", ParseXml(s).ToString()); } catch (XmlException) { }
        return null;
    }

    public static XDocument ParseXml(string s)
    {
        // No DTDs and no resolver: a hostile file can't pull in other files or expand forever.
        using var r = XmlReader.Create(new StringReader(s.TrimStart('\uFEFF', ' ', '\r', '\n', '\t')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        return XDocument.Load(r);
    }

    static byte[]? Base64(string s)
    {
        s = s.Trim();
        if (s.Length < 16 || s.Length % 4 != 0 || !s.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')) return null;
        if (s.All(char.IsAsciiHexDigit)) return null;
        var buf = new byte[s.Length / 4 * 3];
        return Convert.TryFromBase64String(s, buf, out var n) ? buf[..n] : null;
    }

    public static long? AsInteger(object? v) => v switch
    {
        long l => l, int i => i, uint u => u, short h => h, ushort w => w, byte b => b, ulong q when q <= long.MaxValue => (long)q,
        string s when s.Length is >= 9 and <= 19 && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var p) => p,
        _ => null,
    };

    static readonly DateTime Min = new(1995, 1, 1, 0, 0, 0, DateTimeKind.Utc), Max = new(2060, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly (string Name, long EpochTicks, double TicksPerUnit)[] Clocks =
    [
        ("Unix seconds", DateTime.UnixEpoch.Ticks, 1e7), ("Unix milliseconds", DateTime.UnixEpoch.Ticks, 1e4),
        ("Unix microseconds", DateTime.UnixEpoch.Ticks, 10), ("Unix nanoseconds", DateTime.UnixEpoch.Ticks, .01),
        ("Windows FILETIME", new DateTime(1601, 1, 1).Ticks, 1), ("Chrome/WebKit microseconds", new DateTime(1601, 1, 1).Ticks, 10),
        (".NET ticks", 0, 1),
    ];

    /// <summary>Every common clock under which this number is a believable date.</summary>
    public static IEnumerable<(string Name, DateTime Date)> Dates(long n)
    {
        if (n < 100_000_000) yield break;
        foreach (var (name, epoch, per) in Clocks)
        {
            var ticks = epoch + n * per;
            if (ticks >= Min.Ticks && ticks <= Max.Ticks) yield return (name, new DateTime((long)ticks, DateTimeKind.Utc));
        }
    }

    static readonly string[] TimeWords = ["time", "date", "stamp", "created", "modified", "accessed", "expire", "last", "_at", "_utc", "since", "until", "when"];

    /// <summary>If a whole column is plainly timestamps, says which clock it uses.</summary>
    public static string? DateColumn(string column, IEnumerable<object?> values)
    {
        if (!TimeWords.Any(w => column.Contains(w, StringComparison.OrdinalIgnoreCase))) return null;
        string? clock = null;
        foreach (var v in values)
        {
            if (v is null or DBNull or "" or "0" or 0 or 0L) continue;
            if (AsInteger(v) is not { } n) return null;
            var hit = Dates(n).FirstOrDefault();
            if (hit.Name is null || clock is not null && clock != hit.Name) return null;
            clock = hit.Name;
        }
        return clock;
    }
    public static string? DateFor(object? v, string clock) =>
        AsInteger(v) is { } n && Dates(n).FirstOrDefault(d => d.Name == clock) is { Name: not null } hit ? Date(hit.Date) : null;

    /// <summary>Decodes bytes as text only when they really are text; otherwise null.</summary>
    public static string? Text(byte[] b) => DetectEncoding(b) is { } e ? e.GetString(b).TrimStart('\uFEFF').TrimEnd('\0') : null;

    public static Encoding? DetectEncoding(ReadOnlySpan<byte> b)
    {
        if (b.Length == 0) return Encoding.UTF8;
        if (b.StartsWith<byte>([0xEF, 0xBB, 0xBF])) return Encoding.UTF8;
        if (b.StartsWith<byte>([0xFF, 0xFE, 0, 0])) return Encoding.UTF32;
        if (b.StartsWith<byte>([0xFF, 0xFE])) return Encoding.Unicode;
        if (b.StartsWith<byte>([0xFE, 0xFF])) return Encoding.BigEndianUnicode;
        var s = b[..Math.Min(b.Length, 64 * 1024)];
        if (s.Length >= 4 && Utf16(s, 0) is true) return Encoding.Unicode;
        if (s.Length >= 4 && Utf16(s, 1) is true) return Encoding.BigEndianUnicode;
        while (s.Length > 1 && s[^1] == 0) s = s[..^1];
        int control = 0, high = 0;
        foreach (var c in s) { if (c < 32 && c is not (9 or 10 or 12 or 13 or 27)) control++; else if (c >= 128) high++; }
        if (control > 0) return null;
        if (high == 0) return Encoding.UTF8;
        // A multi-byte character may be cut off at the end of the sample, so forgive the last 3 bytes.
        for (int cut = 0; cut <= Math.Min(3, s.Length - 1); cut++)
            if (System.Text.Unicode.Utf8.IsValid(s[..^cut])) return Encoding.UTF8;
        return s.Length >= 32 && high < s.Length * .15 ? Encoding.GetEncoding(1252) : null;
    }

    static bool Utf16(ReadOnlySpan<byte> s, int zeroAt0)
    {
        int zero = 0, bad = 0, n = s.Length / 2;
        for (int i = 0; i < n; i++)
        {
            byte hi = s[i * 2 + 1 - zeroAt0], lo = s[i * 2 + zeroAt0];
            if (hi == 0) { zero++; if (lo < 32 && lo is not (9 or 10 or 13 or 0)) bad++; if (lo == 0 && i < n - 1) bad++; }
        }
        return bad == 0 && zero > n * .7;
    }

    public static string Hex(ReadOnlySpan<byte> b, long offset)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < b.Length; i += 16) { if (i > 0) sb.Append('\n'); HexLine(sb, b.Slice(i, Math.Min(16, b.Length - i)), offset + i); }
        return sb.ToString();
    }
    public static void HexLine(StringBuilder sb, ReadOnlySpan<byte> row, long offset)
    {
        sb.Append(offset.ToString("X8")).Append("  ");
        for (int i = 0; i < 16; i++) { sb.Append(i < row.Length ? row[i].ToString("X2") : "  ").Append(i == 7 ? "  " : " "); }
        sb.Append(' ');
        foreach (var c in row) sb.Append(c is >= 32 and < 127 ? (char)c : '·');
    }

    public static double Entropy(ReadOnlySpan<byte> b)
    {
        if (b.Length == 0) return 0;
        Span<int> f = stackalloc int[256]; f.Clear();
        foreach (var x in b) f[x]++;
        double e = 0;
        foreach (var n in f) if (n > 0) { var p = (double)n / b.Length; e -= p * Math.Log2(p); }
        return e;
    }

    /// <summary>Readable runs (plain and UTF-16) in binary data, with their positions.</summary>
    public static IEnumerable<object?[]> Strings(string path, int min = 5)
    {
        using var s = Files.Open(path);
        var buf = new byte[1 << 20]; long pos = 0; int n;
        var a = new StringBuilder(); long aAt = 0;
        var w = new StringBuilder(); long wAt = 0; int prev = -1; long wNext = -1;
        while ((n = s.Read(buf)) > 0)
        {
            for (int i = 0; i < n; i++, pos++)
            {
                byte c = buf[i];
                if (c is >= 32 and < 127) { if (a.Length == 0) aAt = pos; if (a.Length < 4000) a.Append((char)c); }
                else { if (a.Length >= min) yield return [aAt.ToString("X8"), "Text", a.ToString()]; a.Clear(); }
                if (c == 0 && prev is >= 32 and < 127)
                {
                    if (w.Length > 0 && pos - 1 != wNext) { if (w.Length >= min) yield return [wAt.ToString("X8"), "UTF-16", w.ToString()]; w.Clear(); }
                    if (w.Length == 0) wAt = pos - 1;
                    if (w.Length < 4000) w.Append((char)prev);
                    wNext = pos + 1;
                }
                prev = c;
            }
        }
        if (a.Length >= min) yield return [aAt.ToString("X8"), "Text", a.ToString()];
        if (w.Length >= min) yield return [wAt.ToString("X8"), "UTF-16", w.ToString()];
    }
}
