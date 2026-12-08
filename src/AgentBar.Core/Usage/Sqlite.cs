using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentBar.Core.Usage;

/// The few SQLite calls AgentBar makes, against the SQLite the operating system ships:
/// `winsqlite3.dll` on Windows 10 and later, `libsqlite3` on macOS and Linux. No NuGet
/// package — the macOS app links the system library too, and reading two numbers out of
/// someone else's database is not worth a dependency.
///
/// Platform-neutral on purpose (Core's tests run on macOS): this is a C library, not
/// Win32, and the resolver below only picks its file name.
public static class Sqlite
{
    public const int OK = 0;
    public const int ROW = 100;
    public const int OPEN_READONLY = 0x00000001;
    public const int OPEN_READWRITE = 0x00000002;
    public const int OPEN_CREATE = 0x00000004;
    public const int OPEN_URI = 0x00000040;

    private const string Lib = "agentbar-sqlite3";
    private static readonly IntPtr Transient = new(-1);

    static Sqlite()
    {
        try { NativeLibrary.SetDllImportResolver(typeof(Sqlite).Assembly, Resolve); }
        catch (InvalidOperationException) { /* a resolver is already set for this assembly */ }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Lib) return IntPtr.Zero;
        string[] candidates = OperatingSystem.IsWindows() ? new[] { "winsqlite3", "sqlite3" }
            : OperatingSystem.IsMacOS() ? new[] { "libsqlite3.dylib", "/usr/lib/libsqlite3.dylib" }
            : new[] { "libsqlite3.so.0", "libsqlite3.so" };
        foreach (var c in candidates)
            if (NativeLibrary.TryLoad(c, out var h)) return h;
        return IntPtr.Zero;
    }

    [DllImport(Lib, EntryPoint = "sqlite3_open_v2")]
    private static extern int open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Lib, EntryPoint = "sqlite3_close")]
    private static extern int close(IntPtr db);
    [DllImport(Lib, EntryPoint = "sqlite3_prepare_v2")]
    private static extern int prepare_v2(IntPtr db, byte[] sql, int nbytes, out IntPtr stmt, IntPtr tail);
    [DllImport(Lib, EntryPoint = "sqlite3_finalize")]
    private static extern int finalize(IntPtr stmt);
    [DllImport(Lib, EntryPoint = "sqlite3_step")]
    private static extern int step(IntPtr stmt);
    [DllImport(Lib, EntryPoint = "sqlite3_bind_text")]
    private static extern int bind_text(IntPtr stmt, int index, byte[] text, int n, IntPtr destructor);
    [DllImport(Lib, EntryPoint = "sqlite3_column_int64")]
    private static extern long column_int64(IntPtr stmt, int col);
    [DllImport(Lib, EntryPoint = "sqlite3_exec")]
    private static extern int exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr errmsg);

    private static byte[] Z(string s) => Encoding.UTF8.GetBytes(s + "\0");

    /// An open database, closed on dispose.
    public sealed class Db : IDisposable
    {
        internal IntPtr Handle;
        internal Db(IntPtr h) => Handle = h;
        public void Dispose()
        {
            if (Handle != IntPtr.Zero) { close(Handle); Handle = IntPtr.Zero; }
        }
    }

    /// **Read-only, and it has to stay that way.** A plain open of a WAL database lets
    /// this process checkpoint a log another process is still writing; the URI form with
    /// `mode=ro` is the one that promises not to. Null when the file is missing, the
    /// library is missing, or the open fails.
    public static Db? OpenReadOnly(string path)
    {
        if (!File.Exists(path)) return null;
        var uri = "file:" + Uri.EscapeDataString(path).Replace("%2F", "/").Replace("%5C", "/").Replace("%3A", ":") + "?mode=ro";
        return Open(uri, OPEN_READONLY | OPEN_URI);
    }

    /// A read-write open, creating the file. Only tests build databases.
    public static Db? OpenForWriting(string path) => Open(path, OPEN_READWRITE | OPEN_CREATE);

    private static Db? Open(string name, int flags)
    {
        try
        {
            if (open_v2(Z(name), out var h, flags, IntPtr.Zero) == OK) return new Db(h);
            if (h != IntPtr.Zero) close(h);
            return null;
        }
        catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    public static bool Exec(Db db, string sql) => exec(db.Handle, Z(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == OK;

    /// Runs `sql` with `args` bound as text and returns the first row's first `columns`
    /// integers, or null when it does not prepare or yields no row.
    public static long[]? QueryRow(Db db, string sql, int columns, params string[] args)
    {
        if (prepare_v2(db.Handle, Z(sql), -1, out var stmt, IntPtr.Zero) != OK) return null;
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                var b = Encoding.UTF8.GetBytes(args[i]);
                bind_text(stmt, i + 1, b, b.Length, Transient);
            }
            if (step(stmt) != ROW) return null;
            var outp = new long[columns];
            for (int c = 0; c < columns; c++) outp[c] = column_int64(stmt, c);
            return outp;
        }
        finally { finalize(stmt); }
    }
}
