using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Reeder.Core;

namespace Reeder.Readers;

/// <summary>EXE/DLL inspection. Files are parsed as data and never run or loaded.</summary>
static class Programs
{
    public static void Read(Report r)
    {
        var path = r.Source.Path;
        using var pe = new PEReader(Files.Open(path));
        var h = pe.PEHeaders; var opt = h.PEHeader ?? throw new InvalidDataException("No program header.");
        bool dll = (h.CoffHeader.Characteristics & Characteristics.Dll) != 0;
        r.Kind = (dll ? "Windows library" : "Windows program") + (pe.HasMetadata ? " (.NET)" : "");
        var v = FileVersionInfo.GetVersionInfo(path);
        r.Summary = string.Join(", ", new[] { v.FileDescription, v.FileVersion, v.CompanyName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var over = new List<(string, object?)>
        {
            ("Description", v.FileDescription), ("Product", v.ProductName), ("Version", v.FileVersion), ("Company", v.CompanyName), ("Copyright", v.LegalCopyright), ("Original name", v.OriginalFilename),
            ("Processor", h.CoffHeader.Machine.ToString()), ("Type", dll ? "Library (DLL)" : opt.Subsystem == Subsystem.WindowsCui ? "Command-line program" : opt.Subsystem == Subsystem.WindowsGui ? "Desktop program" : opt.Subsystem.ToString()),
            ("Signed by", Signer(path, opt.CertificateTableDirectory) ?? "Not signed inside the file (Windows files are often signed separately)"),
            ("Link timestamp", h.CoffHeader.TimeDateStamp), ("Entry point", "0x" + opt.AddressOfEntryPoint.ToString("X")),
        };
        r.Add(new TablesView("Overview", [Table.FromPairs("Overview", over.Where(o => o.Item2 is not (null or "")))]));

        var tables = new List<Table>();
        var img = new Image(pe);
        try { var imp = img.Imports(); if (imp.Count > 0) tables.Add(Table.FromRows("Functions it uses", ["Library", "Function"], imp)); } catch (Exception e) when (Bad(e)) { r.Notes.Add("The import list is damaged or packed."); }
        try { var exp = img.Exports(); if (exp.Count > 0) tables.Add(Table.FromRows("Functions it provides", ["Number", "Function"], exp)); } catch (Exception e) when (Bad(e)) { r.Notes.Add("The export list is damaged or packed."); }
        tables.Add(Table.FromRows("Sections", ["Name", "Size in file", "Size in memory", "Entropy (8 = compressed)"], h.SectionHeaders.Select(s => new object?[]
        { s.Name, s.SizeOfRawData, s.VirtualSize, Math.Round(Decode.Entropy(pe.GetSectionData(s.VirtualAddress).GetContent().AsSpan()), 2) }).ToList()));
        if (pe.HasMetadata)
        {
            var m = pe.GetMetadataReader();
            tables.Insert(0, Table.FromRows(".NET classes", ["Namespace", "Class", "Methods"], m.TypeDefinitions.Select(m.GetTypeDefinition).Select(t => new object?[]
            { m.GetString(t.Namespace), m.GetString(t.Name), string.Join(", ", t.GetMethods().Select(x => m.GetString(m.GetMethodDefinition(x).Name)).Distinct()) }).ToList()));
            tables.Insert(1, Table.FromRows(".NET libraries used", ["Name", "Version"], m.AssemblyReferences.Select(m.GetAssemblyReference).Select(a => new object?[] { m.GetString(a.Name), a.Version.ToString() }).ToList()));
        }
        r.Add(new TablesView("Inside", tables));
    }
    static bool Bad(Exception e) => e is BadImageFormatException or ArgumentException or InvalidDataException or IndexOutOfRangeException;

    static string? Signer(string path, DirectoryEntry dir)
    {
        if (dir.Size < 9) return null;
        try
        {
            using var s = Files.Open(path); s.Position = dir.RelativeVirtualAddress; // for this table alone, a file offset
            var b = new byte[dir.Size]; s.ReadExactly(b);
            var cms = new SignedCms(); cms.Decode(b.AsSpan(8));
            return cms.SignerInfos[0].Certificate?.GetNameInfo(X509NameType.SimpleName, false) is { } n ? n + "  (name read from the file; not verified)" : null;
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException) { return "Signature present but unreadable"; }
    }

    sealed class Image(PEReader pe)
    {
        readonly PEHeader _h = pe.PEHeaders.PEHeader!;
        BlobReader At(int rva) { var b = pe.GetSectionData(rva); return b.Length > 0 ? b.GetReader() : throw new InvalidDataException("Bad address"); }
        string Str(int rva) { var r = At(rva); var sb = new StringBuilder(); while (r.RemainingBytes > 0 && sb.Length < 2000 && r.ReadByte() is var c and not 0) sb.Append((char)c); return sb.ToString(); }

        public List<object?[]> Imports()
        {
            var rows = new List<object?[]>(); int rva = _h.ImportTableDirectory.RelativeVirtualAddress;
            if (rva == 0) return rows;
            bool x64 = _h.Magic == PEMagic.PE32Plus; var d = At(rva);
            while (d.RemainingBytes >= 20 && rows.Count < 200_000)
            {
                int names = d.ReadInt32(); d.ReadInt64(); int dllName = d.ReadInt32(), first = d.ReadInt32();
                if (dllName == 0) break;
                var lib = Str(dllName); var t = At(names != 0 ? names : first);
                while (t.RemainingBytes >= (x64 ? 8 : 4))
                {
                    long e = x64 ? t.ReadInt64() : t.ReadInt32();
                    if (e == 0) break;
                    rows.Add([lib, e < 0 ? $"#{e & 0xFFFF}" : Str((int)e + 2)]);
                }
            }
            return rows;
        }

        public List<object?[]> Exports()
        {
            var rows = new List<object?[]>(); int rva = _h.ExportTableDirectory.RelativeVirtualAddress;
            if (rva == 0) return rows;
            var d = At(rva); d.Offset += 16; int bas = d.ReadInt32(); d.ReadInt32(); int n = d.ReadInt32(); d.ReadInt32(); int names = d.ReadInt32(), ords = d.ReadInt32();
            if (n == 0) return rows;
            var a = At(names); var o = At(ords);
            for (int i = 0; i < n && a.RemainingBytes >= 4 && o.RemainingBytes >= 2; i++) rows.Add([bas + o.ReadUInt16(), Str(a.ReadInt32())]);
            return rows;
        }
    }

    public static void Certificate(Report r)
    {
        var b = Files.ReadAll(r.Source.Path, 16 << 20);
        var certs = new X509Certificate2Collection();
        if (r.Source.Extension == ".p7b") { var cms = new SignedCms(); cms.Decode(b); certs = cms.Certificates; }
        else if (Encoding.ASCII.GetString(b).Contains("-----BEGIN CERTIFICATE")) certs.ImportFromPem(Encoding.ASCII.GetString(b));
        else if (Decode.Text(b) is null) certs.Add(X509CertificateLoader.LoadCertificate(b));
        if (certs.Count == 0) { TextFiles.Read(r); return; }
        r.Summary = certs[0].GetNameInfo(X509NameType.SimpleName, false);
        r.Add(new TablesView("Certificate", certs.Select((c, i) => Table.FromPairs(c.GetNameInfo(X509NameType.SimpleName, false) is { Length: > 0 } n ? n : $"Certificate {i + 1}",
        [
            ("Issued to", c.Subject), ("Issued by", c.Issuer), ("Valid from", c.NotBefore.ToUniversalTime()), ("Valid until", c.NotAfter.ToUniversalTime()), ("Status", DateTime.Now > c.NotAfter ? "Expired" : DateTime.Now < c.NotBefore ? "Not valid yet" : "Within its dates"),
            ("Serial number", c.SerialNumber), ("Fingerprint (SHA-1)", c.Thumbprint), ("Algorithm", c.SignatureAlgorithm.FriendlyName),
            ("Names", string.Join(", ", c.Extensions.OfType<X509SubjectAlternativeNameExtension>().SelectMany(e => e.EnumerateDnsNames()))),
        ])).ToList()));
    }
}
