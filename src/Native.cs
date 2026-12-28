using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace N1XLaunch;

public record Listener(IPAddress Address, int Port, int Pid)
{
    public bool OnNetwork => !IPAddress.IsLoopback(Address);
}

public record Proc(int Pid, int Parent, string Name)
{
    string? _path, _cmd;
    public string Path => _path ??= Native.ImagePath(Pid);
    public string Command => _cmd ??= Native.CommandLine(Pid);
    public string Text => Path + "\n" + Command;
}

public static class Native
{
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int cls, uint reserved);

    public static List<Listener> Listeners()
    {
        var list = new List<Listener>();
        foreach (var family in new[] { 2, 23 })
        {
            int size = 0;
            GetExtendedTcpTable(0, ref size, false, family, 3, 0);
            for (int attempt = 0; attempt < 4; attempt++)
            {
                size += 4096;
                var mem = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetExtendedTcpTable(mem, ref size, false, family, 3, 0) != 0) continue;
                    int n = Marshal.ReadInt32(mem), row = family == 2 ? 24 : 56;
                    for (int i = 0; i < n; i++)
                    {
                        var p = mem + 4 + i * row;
                        var addr = new byte[family == 2 ? 4 : 16];
                        Marshal.Copy(family == 2 ? p + 4 : p, addr, 0, addr.Length);
                        int portAt = family == 2 ? 8 : 20, pidAt = family == 2 ? 20 : 52;
                        int port = Marshal.ReadByte(p + portAt) << 8 | Marshal.ReadByte(p + portAt + 1);
                        list.Add(new(new IPAddress(addr), port, Marshal.ReadInt32(p + pidAt)));
                    }
                    break;
                }
                finally { Marshal.FreeHGlobal(mem); }
            }
        }
        return list;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Entry
    {
        public int Size, Usage, Pid; public IntPtr Heap; public int Module, Threads, Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref Entry e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref Entry e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder text, ref int size);
    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);
    [DllImport("kernel32.dll")]
    static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);

    public static Dictionary<int, Proc> Processes()
    {
        var all = new Dictionary<int, Proc>();
        var snap = CreateToolhelp32Snapshot(2, 0);
        try
        {
            var e = new Entry { Size = Marshal.SizeOf<Entry>() };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                all[e.Pid] = new(e.Pid, e.Parent, e.Name);
        }
        finally { CloseHandle(snap); }
        return all;
    }

    static T WithProcess<T>(int pid, T none, Func<IntPtr, T> use)
    {
        var h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == 0) return none;
        try { return use(h); } finally { CloseHandle(h); }
    }

    public static string ImagePath(int pid) => WithProcess(pid, "", h =>
    {
        int n = 2048; var sb = new StringBuilder(n);
        return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : "";
    });

    public static long Created(int pid) => WithProcess(pid, 0L, h =>
        GetProcessTimes(h, out var c, out _, out _, out _) ? c : 0L);

    public static string CommandLine(int pid) => WithProcess(pid, "", h =>
    {
        const int size = 70000;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            // ProcessCommandLineInformation returns a UNICODE_STRING.
            if (NtQueryInformationProcess(h, 60, buf, size, out _) != 0) return "";
            int len = (ushort)Marshal.ReadInt16(buf);
            return len == 0 ? "" : Marshal.PtrToStringUni(Marshal.ReadIntPtr(buf + IntPtr.Size), len / 2) ?? "";
        }
        finally { Marshal.FreeHGlobal(buf); }
    });

    [StructLayout(LayoutKind.Sequential)]
    struct MemStatus
    {
        public int Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExt;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemStatus m);

    /// <summary>RAM plus page file that programs can still claim, in GB. Model loads fail when this runs out.</summary>
    public static (double Free, double Total) Commit()
    {
        var m = new MemStatus { Length = Marshal.SizeOf<MemStatus>() };
        GlobalMemoryStatusEx(ref m);
        return (m.AvailPage / 1073741824.0, m.TotalPage / 1073741824.0);
    }

    // SQLite ships with Windows as winsqlite3.dll.
    [DllImport("winsqlite3.dll")] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr st, IntPtr tail);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_step(IntPtr st);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_column_int(IntPtr st, int col);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_finalize(IntPtr st);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);

    /// <summary>Runs one statement; returns the first integer column, or null if there was no row.</summary>
    public static int? Sql(string file, string sql, bool write = false)
    {
        static byte[] Z(string s) => Encoding.UTF8.GetBytes(s + "\0");
        IntPtr db = 0, st = 0;
        try
        {
            if (sqlite3_open_v2(Z(file), out db, write ? 2 : 1, 0) != 0) throw new InvalidOperationException("Could not open " + file);
            sqlite3_busy_timeout(db, 3000);
            if (sqlite3_prepare_v2(db, Z(sql), -1, out st, 0) != 0) throw new InvalidOperationException("Unexpected layout in " + file);
            int rc = sqlite3_step(st);
            if (rc == 100) return sqlite3_column_int(st, 0);
            if (rc != 101) throw new InvalidOperationException($"SQLite error {rc} in {file}");
            return null;
        }
        finally { if (st != 0) sqlite3_finalize(st); if (db != 0) sqlite3_close(db); }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(System.Drawing.Size size, int flags, out IntPtr bmp); }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, in Guid iid, out IShellItemImageFactory item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    public static BitmapSource? Icon(string path)
    {
        if (path == "") return null;
        try
        {
            if (SHCreateItemFromParsingName(path, 0, typeof(IShellItemImageFactory).GUID, out var item) != 0) return null;
            if (item.GetImage(new(96, 96), 4, out var bmp) != 0) return null; // SIIGBF_ICONONLY
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { DeleteObject(bmp); }
        }
        catch (Exception e) when (e is COMException or ArgumentException) { return null; }
    }
}
