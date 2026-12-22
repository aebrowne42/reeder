using System.Text;

namespace Reeder.Core;

/// <summary>Id picks the reader; Name is what the user sees. An Id of "" means recognised but not decoded.</summary>
public sealed record Format(string Id, string Name);

/// <summary>Works out what a file is from its bytes. Extensions are only a tie-breaker, since Windows' .db/.dat mean nothing.</summary>
public static class Detector
{
    sealed record Sig(int Offset, byte[] Magic, string Id, string Name);
    static Sig S(string magic, string id, string name, int at = 0) => new(at, Encoding.Latin1.GetBytes(magic), id, name);

    static readonly Sig[] Sigs =
    [
        S("SQLite format 3\0", "sqlite", "SQLite database"),
        S("\xEF\xCD\xAB\x89", "ese", "Windows ESE database", 4),
        S("regf", "registry", "Windows registry hive"),
        S("ElfFile\0", "evtx", "Windows event log"),
        S("%PDF-", "pdf", "PDF document"),
        S("\x89PNG\r\n\x1A\n", "image", "PNG image"), S("\xFF\xD8\xFF", "image", "JPEG image"), S("GIF8", "image", "GIF image"),
        S("II*\0", "image", "TIFF image"), S("MM\0*", "image", "TIFF image"), S("DDS ", "image", "DirectDraw texture"),
        S("8BPS", "", "Photoshop document"), S("\0\0\0\x0CjP  ", "", "JPEG 2000 image"),
        S("PK\x03\x04", "zip", "ZIP archive"), S("PK\x05\x06", "zip", "ZIP archive (empty)"),
        S("7z\xBC\xAF\x27\x1C", "archive", "7-Zip archive"), S("Rar!\x1A\x07", "archive", "RAR archive"), S("ustar", "archive", "TAR archive", 257),
        S("\x1F\x8B\x08", "gzip", "GZip compressed file"), S("BZh", "bzip2", "BZip2 compressed file"), S("\xFD\x37zXZ\0", "xz", "XZ compressed file"),
        S("\x28\xB5\x2F\xFD", "zstd", "Zstandard compressed file"), S("MSCF\0\0\0\0", "cab", "Windows cabinet archive"),
        S("mozLz40\0", "", "Mozilla compressed JSON"),
        S("\xD0\xCF\x11\xE0\xA1\xB1\x1A\xE1", "ole", "OLE compound document"),
        S("L\0\0\0\x01\x14\x02\0\0\0\0\0\xC0\0\0\0\0\0\0F", "lnk", "Windows shortcut"),
        S("\0\x01\0\0\0", "font", "TrueType font"), S("OTTO", "font", "OpenType font"), S("ttcf", "font", "Font collection"),
        S("wOFF", "", "Web font (WOFF)"), S("wOF2", "", "Web font (WOFF2)"),
        S("ID3", "media", "MP3 audio"), S("fLaC", "media", "FLAC audio"), S("OggS", "media", "Ogg media"), S("MThd", "media", "MIDI music"),
        S("\x1A\x45\xDF\xA3", "media", "Matroska/WebM video"), S("\x30\x26\xB2\x75\x8E\x66\xCF\x11", "media", "Windows Media file"), S("FLV\x01", "", "Flash video"),
        S("\0\0\x01\xBA", "media", "MPEG video"), S("\0\0\x01\xB3", "media", "MPEG video"),
        S("\x7F" + "ELF", "", "Linux program (ELF)"), S("\xCF\xFA\xED\xFE", "", "macOS program (Mach-O)"), S("\xCA\xFE\xBA\xBE", "", "Java class or macOS program"),
        S("\0asm", "", "WebAssembly module"), S("dex\n", "", "Android bytecode (DEX)"), S("!<arch>\n", "", "Static library"),
        S("MAM\x04", "", "Compressed Windows Prefetch file"), S("SCCA", "", "Windows Prefetch file", 4), S("CMMM", "", "Windows thumbnail cache"), S("IMMM", "", "Windows icon cache"),
        S("MDMP", "", "Windows crash dump (minidump)"), S("PAGEDU64", "", "Windows kernel crash dump"), S("PAGEDUMP", "", "Windows kernel crash dump"),
        S("Microsoft C/C++ MSF 7.00", "", "Debug symbols (PDB)"), S("BSJB", "", "Portable .NET debug symbols"),
        S("vhdxfile", "", "Hyper-V disk image (VHDX)"), S("conectix", "", "Virtual PC disk image (VHD)"), S("KDMV", "", "VMware disk image"), S("QFI\xFB", "", "QEMU disk image"),
        S("CD001", "", "ISO disc image", 0x8001), S("MSWIM\0\0\0", "", "Windows image (WIM)"), S("bplist00", "", "Apple binary property list"),
        S("ITSF", "", "Compiled HTML help (CHM)"), S("!BDN", "", "Outlook data file (PST/OST)"), S("\0\x01\0\0Standard Jet DB", "", "Access database (MDB)"),
        S("\0\x01\0\0Standard ACE DB", "", "Access database (ACCDB)"), S("\x01\0\0\0\xD0\x8C\x9D\xDF\x01\x15\xD1\x11", "", "Data encrypted by Windows (DPAPI)"),
        S("PAR1", "", "Parquet data"), S("ARROW1", "", "Arrow data"), S("\x89HDF\r\n\x1A\n", "", "HDF5 data"), S("GGUF", "", "GGUF AI model"),
        S("\xD4\xC3\xB2\xA1", "", "Network capture (pcap)"), S("\x0A\x0D\x0D\x0A", "", "Network capture (pcapng)"), S("Salted__", "", "OpenSSL-encrypted data"),
        S("LUKS\xBA\xBE", "", "LUKS-encrypted disk"), S("{\\rtf", "text", "Rich Text document"), S("\x80\x04\x95", "", "Python pickle"),
    ];

    public static Format? FromBytes(ReadOnlySpan<byte> b)
    {
        if (b.Length < 4) return null;
        if (b.Length >= 12)
        {
            var tag = Encoding.Latin1.GetString(b.Slice(8, 4));
            if (b.StartsWith("RIFF"u8)) return tag switch { "WAVE" => new("media", "WAV audio"), "AVI " => new("media", "AVI video"), "WEBP" => new("image", "WebP image"), _ => new("", "RIFF container") };
            if (b.Slice(4, 4).SequenceEqual("ftyp"u8))
                return tag[..3] is "hei" or "mif" or "hev" ? new("image", "HEIC photo") : tag.StartsWith("avi") ? new("image", "AVIF image") : tag == "M4A " ? new("media", "M4A audio") : new("media", tag == "qt  " ? "QuickTime video" : "MP4 video");
        }
        if (b.StartsWith("MZ"u8) && b.Length >= 0x40)
        {
            int pe = BitConverter.ToInt32(b.Slice(0x3C, 4));
            return pe > 0 && pe + 4 <= b.Length && b.Slice(pe, 4).SequenceEqual("PE\0\0"u8) ? new("pe", "Windows program or library") : new("", "DOS program");
        }
        if (b.StartsWith("BM"u8) && b.Length >= 18 && BitConverter.ToInt32(b.Slice(14, 4)) is 12 or 40 or 52 or 56 or 108 or 124) return new("image", "Bitmap image");
        if (b[0] == 0 && b[1] == 0 && b[2] is 1 or 2 && b[3] == 0 && b.Length >= 22 && b[4] is > 0 and < 64 && b[5] == 0 && b[9] == 0) return b[2] == 1 ? new("image", "Icon") : new("image", "Mouse cursor");
        foreach (var s in Sigs)
            if (b.Length >= s.Offset + s.Magic.Length && b.Slice(s.Offset, s.Magic.Length).SequenceEqual(s.Magic)) return new(s.Id, s.Name);
        if (b[0] == 0xFF && (b[1] & 0xE6) == 0xE2 && (b[2] >> 4) is > 0 and < 15 && (b[2] & 0x0C) != 0x0C) return new("media", "MP3 audio");
        return null;
    }

    public static Format Detect(string path, string extension)
    {
        var head = Files.Head(path, 64 * 1024);
        if (head.Length == 0) return new("empty", "Empty file");
        // An .etl trace starts with a buffer header, which has no magic number.
        if (extension == ".etl") return new("etl", "Windows event trace");
        if (FromBytes(head) is { } f) return f;
        if (extension is ".cer" or ".crt" or ".der" or ".p7b" or ".pem") return new("cert", "Certificate");
        if (Decode.DetectEncoding(head) is not null) return new("text", "Text file");
        if (extension is ".mp3" or ".aac" or ".wma" or ".ts" or ".m2ts" or ".mpg") return new("media", "Media file");
        return new("", "Unknown binary data");
    }
}
