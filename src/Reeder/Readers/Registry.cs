using System.Text;
using Reeder.Core;

namespace Reeder.Readers;

/// <summary>Reads registry hive files directly, without loading them into the live registry.</summary>
sealed class Registry
{
    readonly byte[] _b;
    Registry(byte[] b) => _b = b;

    public static void Read(Report r)
    {
        var h = new Registry(Files.ReadAll(r.Source.Path));
        if (h.U32(4) != h.U32(8)) r.Notes.Add("This hive has changes waiting in its .LOG files, so the most recent edits may not appear.");
        int root = (int)h.U32(0x24);
        var name = h.Key(root).Name;
        r.Add(new TreeView("Keys", h.ToNode(root, name.Length == 0 ? "(root)" : name, 0)));
        int keys = 0, values = 0;
        foreach (var (_, off) in h.Walk(root, "", 0)) { keys++; values += Math.Max(0, (int)h.U32(h.CellAt(off, "nk") + 0x24)); }
        r.Add(new TablesView("All values", [new("All values", ["Key", "Name", "Type", "Data", "Key changed"], values, () => h.Flat(root))]));
        r.Summary = $"{keys:N0} keys, {values:N0} values";
    }

    uint U32(int o) => BitConverter.ToUInt32(_b, o);
    ushort U16(int o) => BitConverter.ToUInt16(_b, o);
    /// <summary>Cell offsets are relative to 0x1000, and each cell starts with a 4-byte size. Checks the 2-letter tag.</summary>
    int CellAt(int offset, string? tag = null)
    {
        long p = (long)offset + 0x1004;
        if (offset < 0 || p + 4 > _b.Length) throw new InvalidDataException("The hive is damaged (bad cell offset).");
        if (tag is not null && (_b[p] != tag[0] || _b[p + 1] != tag[1])) throw new InvalidDataException($"The hive is damaged (expected '{tag}').");
        return (int)p;
    }
    string Name(int at, int len, bool ascii) => (ascii ? Encoding.Latin1 : Encoding.Unicode).GetString(_b, at, Math.Min(len, _b.Length - at));

    (string Name, DateTime? Modified) Key(int cell)
    {
        int k = CellAt(cell, "nk");
        return (Name(k + 0x4C, U16(k + 0x48), (U16(k + 2) & 0x20) != 0), FileTime(BitConverter.ToInt64(_b, k + 4)));
    }
    static DateTime? FileTime(long t) => t > 0 && t < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(t) : null;

    List<int> SubKeys(int cell)
    {
        int k = CellAt(cell, "nk"); var list = new List<int>();
        if (U32(k + 0x14) > 0) Collect((int)U32(k + 0x1C), list, 0);
        return list;
    }
    void Collect(int cell, List<int> into, int depth)
    {
        int p = CellAt(cell); int n = U16(p + 2);
        switch ((char)_b[p], (char)_b[p + 1])
        {
            case ('l', 'f') or ('l', 'h'): for (int i = 0; i < n; i++) into.Add((int)U32(p + 4 + i * 8)); break;
            case ('l', 'i'): for (int i = 0; i < n; i++) into.Add((int)U32(p + 4 + i * 4)); break;
            case ('r', 'i') when depth < 4: for (int i = 0; i < n; i++) Collect((int)U32(p + 4 + i * 4), into, depth + 1); break;
        }
    }

    IEnumerable<(string Name, string Type, object? Data)> Values(int cell)
    {
        int k = CellAt(cell, "nk"); int n = (int)U32(k + 0x24);
        if (n <= 0) yield break;
        int list = CellAt((int)U32(k + 0x28));
        for (int i = 0; i < n && list + i * 4 + 4 <= _b.Length; i++)
        {
            int v; try { v = CellAt((int)U32(list + i * 4), "vk"); } catch (InvalidDataException) { continue; }
            int len = U16(v + 2); uint type = U32(v + 0xC);
            var name = len == 0 ? "(Default)" : Name(v + 0x14, len, (U16(v + 0x10) & 1) != 0);
            byte[] raw; try { raw = Data(v); } catch (Exception e) when (e is InvalidDataException or ArgumentException) { raw = []; }
            var (t, d) = Interpret(type, raw);
            yield return (name, t, d);
        }
    }

    byte[] Data(int v)
    {
        uint size = U32(v + 4);
        if ((size & 0x80000000) != 0) return _b.AsSpan(v + 8, (int)Math.Min(size & 0x7FFFFFFF, 4)).ToArray();
        if (size == 0) return [];
        int p = CellAt((int)U32(v + 8));
        if (size > 16344 && _b[p] == 'd' && _b[p + 1] == 'b')
        {
            var o = new MemoryStream(); int n = U16(p + 2), list = CellAt((int)U32(p + 4));
            for (int i = 0; i < n && o.Length < size; i++) o.Write(_b, CellAt((int)U32(list + i * 4)), (int)Math.Min(16344, size - o.Length));
            return o.ToArray();
        }
        return _b.AsSpan(p, (int)size).ToArray();
    }

    static (string, object?) Interpret(uint type, byte[] d)
    {
        string S() => Encoding.Unicode.GetString(d, 0, d.Length & ~1).TrimEnd('\0');
        switch (type)
        {
            case 0: return ("NONE", d);
            case 1: return ("SZ", S());
            case 2: return ("EXPAND_SZ", S());
            case 3: return ("BINARY", d);
            case 4 when d.Length >= 4: return ("DWORD", BitConverter.ToUInt32(d));
            case 5 when d.Length >= 4: return ("DWORD_BE", System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(d));
            case 6: return ("LINK", S());
            case 7: return ("MULTI_SZ", S().Split('\0'));
            case 11 when d.Length >= 8: return ("QWORD", BitConverter.ToInt64(d));
        }
        // Store-app settings.dat files use their own types, each value followed by an 8-byte "last written" time.
        if ((type & 0xFFFFFF00) == 0x5F5E100 && d.Length >= 8)
        {
            var b = d[..^8]; int n = b.Length;
            (string, object?) A(string t, int need, Func<object?> f) => ("App " + t, n >= need ? f() : d);
            switch (type & 0xFF)
            {
                case 0x01: return A("UInt8", 1, () => b[0]);
                case 0x02: return A("Int16", 2, () => BitConverter.ToInt16(b));
                case 0x03: return A("UInt16", 2, () => BitConverter.ToUInt16(b));
                case 0x04: return A("Int32", 4, () => BitConverter.ToInt32(b));
                case 0x05: return A("UInt32", 4, () => BitConverter.ToUInt32(b));
                case 0x06: return A("Int64", 8, () => BitConverter.ToInt64(b));
                case 0x07: return A("UInt64", 8, () => BitConverter.ToUInt64(b));
                case 0x08: return A("Single", 4, () => BitConverter.ToSingle(b));
                case 0x09: return A("Double", 8, () => BitConverter.ToDouble(b));
                case 0x0A: return A("Char", 2, () => BitConverter.ToChar(b).ToString());
                case 0x0B: return A("Boolean", 1, () => b[0] != 0);
                case 0x0C: return A("String", 0, () => Encoding.Unicode.GetString(b, 0, n & ~1).TrimEnd('\0'));
                case 0x0E: return A("DateTime", 8, () => (object?)FileTime(BitConverter.ToInt64(b)) ?? b);
                case 0x0F: return A("TimeSpan", 8, () => TimeSpan.FromTicks(BitConverter.ToInt64(b)).ToString());
                case 0x10: return A("Guid", 16, () => new Guid(b.AsSpan(0, 16)).ToString());
                default: return ("App type 0x" + (type & 0xFF).ToString("X2"), b);
            }
        }
        return (type <= 11 ? "BINARY" : $"0x{type:X}", d);
    }

    Node ToNode(int cell, string name, int depth) => new("📁 " + name, null, () =>
    {
        var kids = new List<Node>();
        if (depth > 512) return kids;
        foreach (var s in SubKeys(cell)) { try { kids.Add(ToNode(s, Key(s).Name, depth + 1)); } catch (InvalidDataException) { } }
        foreach (var (n, _, d) in Values(cell)) kids.Add(new Node(n, d ?? ""));
        return kids;
    });

    IEnumerable<(string Path, int Cell)> Walk(int cell, string path, int depth)
    {
        yield return (path, cell);
        if (depth > 512) yield break;
        foreach (var s in SubKeys(cell))
        {
            string n; try { n = Key(s).Name; } catch (InvalidDataException) { continue; }
            foreach (var x in Walk(s, path.Length == 0 ? n : path + "\\" + n, depth + 1)) yield return x;
        }
    }
    IEnumerable<object?[]> Flat(int root)
    {
        foreach (var (path, cell) in Walk(root, "", 0))
        {
            var when = Key(cell).Modified;
            foreach (var (n, t, d) in Values(cell)) yield return [path, n, t, d, when];
        }
    }
}
