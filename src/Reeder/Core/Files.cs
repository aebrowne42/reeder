using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Reeder.Core;

public enum ProblemKind { Missing, Denied, Locked, Other }
public sealed record AccessProblem(ProblemKind Kind, string Message, bool AdminMayHelp);
public sealed class AccessException(AccessProblem p) : IOException(p.Message) { public AccessProblem Problem { get; } = p; }

/// <summary>All reading goes through here. Files are only ever opened for reading, sharing with everyone.</summary>
public static class Files
{
    public static bool IsAdmin { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);

    public static byte[] Head(string path, int max)
    {
        using var s = Open(path);
        var buf = new byte[Math.Min(max, s.Length)];
        return buf[..s.ReadAtLeast(buf, buf.Length, false)];
    }

    public static byte[] ReadAll(string path, long limit = 1L << 30)
    {
        using var s = Open(path);
        if (s.Length > limit) throw new InvalidDataException($"The file is too large to decode in memory ({Decode.Size(s.Length)}).");
        var buf = new byte[s.Length];
        return buf[..s.ReadAtLeast(buf, buf.Length, false)];
    }

    /// <summary>Returns a source that ordinary code can read, copying through elevated routes when needed.</summary>
    public static Source MakeReadable(Source src)
    {
        try { using var s = Open(src.Path); return src; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { throw new AccessException(new(ProblemKind.Missing, "This file doesn't exist (or its folder is hidden from your account).", !IsAdmin)); }
        catch (UnauthorizedAccessException)
        {
            if (!IsAdmin) throw new AccessException(new(ProblemKind.Denied, "Windows only lets administrators or the system read this file.", true));
            try { return src with { Path = BackupCopy(src) }; }
            catch (Exception e) { throw new AccessException(new(ProblemKind.Denied, "Windows refused access even as administrator: " + e.Message, false)); }
        }
        catch (IOException e) when ((e.HResult & 0xFFFF) is 32 or 33)
        {
            var who = LockedBy(src.Path);
            var by = who.Count > 0 ? "in use by " + string.Join(", ", who) : "in use by another program";
            if (!IsAdmin) throw new AccessException(new(ProblemKind.Locked, $"This file is {by}, which has locked it so nothing else can read it.", true));
            try { return src with { Path = ShadowCopy(src) }; }
            catch (Exception x) { throw new AccessException(new(ProblemKind.Locked, $"This file is {by}, and a snapshot copy failed: {x.Message}", false)); }
        }
        catch (IOException e) { throw new AccessException(new(ProblemKind.Other, e.Message, false)); }
    }

    static string ShadowCopy(Source src)
    {
        // Windows' own tool: takes a temporary volume snapshot, copies from it, then discards the snapshot.
        var dest = Temp.NewFile(src.Name);
        var (code, output) = Run("esentutl.exe", TimeSpan.FromMinutes(2), "/y", src.Path, "/vss", "/d", dest);
        if (!File.Exists(dest)) throw new IOException($"esentutl exit code {code}. {output.Trim().Split('\n').LastOrDefault()}");
        return dest;
    }

    public static (int Code, string Output) Run(string systemExe, TimeSpan timeout, params string[] args)
    {
        var psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, systemExe))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Temp.Root };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout)) { p.Kill(true); throw new TimeoutException($"{systemExe} took too long."); }
        return (p.ExitCode, o.Result + e.Result);
    }

    static string BackupCopy(Source src)
    {
        EnablePrivilege("SeBackupPrivilege");
        using var h = CreateFileW(src.Path, 0x80000000, 7, 0, 3, 0x02000000, 0);
        if (h.IsInvalid) throw new Win32Exception();
        using var s = new FileStream(h, FileAccess.Read);
        return Temp.Write(src.Name, s);
    }

    static void EnablePrivilege(string name)
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x28, out var token)) throw new Win32Exception();
        using (token)
        {
            if (!LookupPrivilegeValueW(null, name, out var luid)) throw new Win32Exception();
            var tp = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };
            if (!AdjustTokenPrivileges(token, false, ref tp, 0, 0, 0) || Marshal.GetLastWin32Error() != 0) throw new Win32Exception();
        }
    }

    /// <summary>Names the programs holding a file open, using the Windows Restart Manager.</summary>
    public static List<string> LockedBy(string path)
    {
        var names = new List<string>();
        if (RmStartSession(out var session, 0, Guid.NewGuid().ToString("N")) != 0) return names;
        try
        {
            if (RmRegisterResources(session, 1, [path], 0, 0, 0, 0) != 0) return names;
            uint count = 0, reason = 0;
            RmGetList(session, out var needed, ref count, null, ref reason);
            if (needed == 0) return names;
            var info = new RmProcessInfo[needed]; count = needed;
            if (RmGetList(session, out needed, ref count, info, ref reason) != 0) return names;
            names.AddRange(info.Take((int)count).Select(i => i.AppName).Where(n => n.Length > 0).Distinct());
        }
        finally { RmEndSession(session); }
        return names;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TokenPrivileges { public int Count; public long Luid; public int Attributes; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RmProcessInfo
    {
        public int Pid; public System.Runtime.InteropServices.ComTypes.FILETIME Start;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public int Type; public uint Status; public uint Session; [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string n, uint a, uint s, nint sa, uint c, uint f, nint t);
    [DllImport("advapi32", SetLastError = true)] static extern bool OpenProcessToken(nint p, uint a, out SafeAccessTokenHandle t);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValueW(string? s, string n, out long l);
    [DllImport("advapi32", SetLastError = true)] static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle t, bool d, ref TokenPrivileges n, int l, nint p, nint r);
    [DllImport("rstrtmgr", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint h, int f, string key);
    [DllImport("rstrtmgr")] static extern int RmEndSession(uint h);
    [DllImport("rstrtmgr", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint h, uint n, string[] files, uint a, nint ap, uint s, nint sn);
    [DllImport("rstrtmgr")] static extern int RmGetList(uint h, out uint needed, ref uint count, [In, Out] RmProcessInfo[]? info, ref uint reasons);
}

/// <summary>Per-run scratch folder; removed on exit. Every extracted item gets its own subfolder.</summary>
public static class Temp
{
    public const long MaxExtract = 4L << 30;
    static readonly string Base = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Reeder");
    static int _n;
    public static string Root { get; } = Create();

    static string Create()
    {
        var dir = System.IO.Path.Combine(Base, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        // Clear out copies left behind by a Reeder that crashed (its process no longer exists).
        foreach (var old in Directory.GetDirectories(Base))
            if (int.TryParse(System.IO.Path.GetFileName(old).Split('-')[0], out var pid) && !Running(pid))
                try { Directory.Delete(old, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return dir;
    }
    static bool Running(int pid) { try { using var p = Process.GetProcessById(pid); return true; } catch (ArgumentException) { return false; } }

    public static string NewFile(string name)
    {
        // Only the last path segment, with anything Windows dislikes replaced, so an archive can't write elsewhere.
        name = name.Split('/', '\\').Last();
        name = string.Concat(name.Select(c => c < 32 || "<>:\"|?*".Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        if (name.Length == 0) name = "item";
        if (name.Length > 100) name = name[..60] + "~" + name[^35..];
        var stem = name.Split('.')[0].Trim().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT"))) name = "_" + name;
        var dir = System.IO.Path.Combine(Root, Interlocked.Increment(ref _n).ToString());
        Directory.CreateDirectory(dir);
        return System.IO.Path.Combine(dir, name);
    }

    public static string Write(string name, Stream from)
    {
        var path = NewFile(name);
        using var to = File.Create(path);
        var buf = new byte[1 << 17]; long total = 0; int n;
        while ((n = from.Read(buf)) > 0)
        {
            if ((total += n) > MaxExtract) throw new InvalidDataException($"Stopped: the item is larger than {Decode.Size(MaxExtract)}.");
            to.Write(buf, 0, n);
        }
        return path;
    }
    public static string Write(string name, byte[] data) => Write(name, new MemoryStream(data));
    public static string Copy(string path) { using var s = Files.Open(path); return Write(System.IO.Path.GetFileName(path), s); }

    public static void Cleanup() { try { Directory.Delete(Root, true); } catch { /* something still open; Windows clears temp eventually */ } }
}
