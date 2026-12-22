using System.Text;
using Microsoft.Isam.Esent.Interop;
using Microsoft.Isam.Esent.Interop.Vista;
using Microsoft.Isam.Esent.Interop.Windows10;
using Reeder.Core;
using Table = Reeder.Core.Table;

namespace Reeder.Readers;

/// <summary>Extensible Storage Engine: Windows Update, browser WebCache, SRUM usage data, Mail and more.</summary>
static class Ese
{
    static readonly object Gate = new(); // page size is process-wide in ESE, so one database is attached at a time
    static int _n;

    public static void Read(Report r)
    {
        var db = Temp.Copy(r.Source.Path);
        Api.JetGetDatabaseFileInfo(db, out int pageSize, JET_DbInfo.PageSize);
        var tables = new List<Table>();
        try { List(); }
        catch (EsentErrorException e) when (e.Error is JET_err.DatabaseDirtyShutdown or JET_err.DatabaseCorrupted or JET_err.ReadVerifyFailure)
        {
            // Normal for a database copied while in use. The repair touches only our temporary copy.
            // If the repair fails, listing again reports the real problem.
            Files.Run("esentutl.exe", TimeSpan.FromMinutes(5), "/p", db, "/o");
            tables.Clear(); List();
            r.Notes.Add("The database was in use or not closed cleanly. Reeder repaired a temporary copy to read it, so the very latest changes may be missing. The original is untouched.");
        }
        tables = [.. tables.OrderBy(t => t.Count == 0).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
        r.Summary = $"{tables.Count} tables, {tables.Count(t => t.Count != 0)} with data";
        r.Add(new TablesView("Tables", tables));

        void List()
        {
            lock (Gate)
            {
                using var s = new Attached(db, pageSize);
                foreach (var name in Api.GetTableNames(s.Session, s.Db).ToList())
                {
                    var cols = Api.GetTableColumns(s.Session, s.Db, name).ToArray();
                    if (name.StartsWith("MSys")) continue;
                    tables.Add(new Table(name, cols.Select(c => c.Name).ToArray(), Count(s, name), () => Rows(db, pageSize, name)));
                }
            }
        }
    }

    static long? Count(Attached s, string name)
    {
        Api.JetOpenTable(s.Session, s.Db, name, null, 0, OpenTableGrbit.ReadOnly, out var t);
        try
        {
            if (!Api.TryMoveFirst(s.Session, t)) return 0;
            Api.JetIndexRecordCount(s.Session, t, out var n, 200_000);
            return n < 200_000 ? n : null;
        }
        finally { Api.JetCloseTable(s.Session, t); }
    }

    static IEnumerable<object?[]> Rows(string db, int pageSize, string name)
    {
        lock (Gate)
        {
            using var s = new Attached(db, pageSize);
            var cols = Api.GetTableColumns(s.Session, s.Db, name).ToArray();
            Api.JetOpenTable(s.Session, s.Db, name, null, 0, OpenTableGrbit.ReadOnly, out var t);
            for (bool ok = Api.TryMoveFirst(s.Session, t); ok; ok = Api.TryMoveNext(s.Session, t))
                yield return Array.ConvertAll(cols, c => Value(c, s.Session, t));
        }
    }

    static object? Value(ColumnInfo c, Session s, JET_TABLEID t)
    {
        byte[]? b;
        try { b = Api.RetrieveColumn(s, t, c.Columnid); } catch (EsentErrorException e) { return $"(unreadable: {e.Error})"; }
        if (b is null) return null;
        switch (c.Coltyp)
        {
            case JET_coltyp.Bit: return b[0] != 0;
            case JET_coltyp.UnsignedByte: return b[0];
            case JET_coltyp.Short: return BitConverter.ToInt16(b);
            case JET_coltyp.Long: return BitConverter.ToInt32(b);
            case JET_coltyp.Currency: case VistaColtyp.LongLong: case Windows10Coltyp.UnsignedLongLong: return BitConverter.ToInt64(b);
            case JET_coltyp.IEEESingle: return BitConverter.ToSingle(b);
            case JET_coltyp.IEEEDouble: return BitConverter.ToDouble(b);
            case VistaColtyp.UnsignedLong: return BitConverter.ToUInt32(b);
            case VistaColtyp.UnsignedShort: return BitConverter.ToUInt16(b);
            case VistaColtyp.GUID: return new Guid(b).ToString();
            case JET_coltyp.DateTime:
                var d = BitConverter.ToDouble(b);
                try { return DateTime.FromOADate(d); } catch (ArgumentException) { return Decode.Dates(BitConverter.ToInt64(b)).Select(x => (object)x.Date).FirstOrDefault() ?? d; }
            case JET_coltyp.Text: case JET_coltyp.LongText: return (c.Cp == JET_CP.Unicode ? Encoding.Unicode : Encoding.Latin1).GetString(b).TrimEnd('\0');
            default: return b;
        }
    }

    sealed class Attached : IDisposable
    {
        readonly Instance _i;
        public Session Session { get; }
        public JET_DBID Db { get; }
        public Attached(string db, int pageSize)
        {
            SystemParameters.DatabasePageSize = pageSize;
            var dir = Path.Combine(Path.GetDirectoryName(db)!, "ese") + "\\";
            Directory.CreateDirectory(dir);
            _i = new Instance("Reeder" + Interlocked.Increment(ref _n));
            try
            {
                var p = _i.Parameters;
                p.Recovery = false; p.NoInformationEvent = true; p.CreatePathIfNotExist = true;
                p.TempDirectory = p.SystemDirectory = p.LogFileDirectory = dir;
                _i.Init();
                Session = new Session(_i);
                Api.JetAttachDatabase(Session, db, AttachDatabaseGrbit.ReadOnly);
                Api.JetOpenDatabase(Session, db, null, out var id, OpenDatabaseGrbit.ReadOnly);
                Db = id;
            }
            catch { _i.Dispose(); throw; }
        }
        public void Dispose() => _i.Dispose();
    }
}
