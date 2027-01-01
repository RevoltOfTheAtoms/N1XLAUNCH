using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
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
    /// <summary>
    /// Windows' own programs, with their full path. By name alone, Windows can run a file with that name from the current
    /// folder instead, and that can be a folder someone else made.
    /// </summary>
    public static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Explorer = Path.Combine(Windows, "explorer.exe"), Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
        PowerShell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
        NvidiaSmi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");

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

    /// <summary>This laptop's address on the home network: the adapter that has a gateway.</summary>
    public static string LanAddress()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up) continue;
            if (n.NetworkInterfaceType is not (NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)) continue;
            var ip = n.GetIPProperties();
            if (!ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            var own = ip.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (own != null) return own.Address.ToString();
        }
        return "";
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

    delegate bool EachWindow(IntPtr window, IntPtr unused);
    [DllImport("user32.dll")] static extern bool EnumWindows(EachWindow each, IntPtr unused);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint which);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr window);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr window, int what);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int how);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);

    /// <summary>The windows that the user can see or has minimised, with their process. The one used last comes first.</summary>
    public static List<(IntPtr Window, int Pid, bool Console)> OpenWindows()
    {
        static string Class(IntPtr window) { var name = new StringBuilder(256); _ = GetClassNameW(window, name, name.Capacity); return name.ToString(); }
        var list = new List<(IntPtr, int, bool)>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out int pid);
            // In Windows Terminal, a program only has a hidden window. The one on the screen owns it.
            var shown = GetAncestor(window, 3 /* GA_ROOTOWNER */);
            // Overlays are tool windows, and a Store app that Windows has paused keeps a CoreWindow. Neither can be seen.
            bool tool = (GetWindowLongW(shown, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0;
            if (IsWindowVisible(shown) && GetWindowTextLengthW(shown) > 0 && !tool && Class(shown) != "Windows.UI.Core.CoreWindow")
                list.Add((shown, pid, Class(window) is "ConsoleWindowClass" or "PseudoConsoleWindow"));
            return true;
        }, 0);
        return list;
    }

    public static void BringToFront(IntPtr window)
    {
        if (IsIconic(window)) ShowWindowAsync(window, 9 /* SW_RESTORE */);
        SetForegroundWindow(window);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int AssocQueryStringW(int flags, int what, string type, string verb, StringBuilder text, ref int size);

    /// <summary>The program that opens web pages for this user. Empty when Windows does not name one.</summary>
    public static string Browser()
    {
        int n = 2048; var sb = new StringBuilder(n);
        return AssocQueryStringW(0, 2 /* ASSOCSTR_EXECUTABLE */, "http", "open", sb, ref n) == 0 ? sb.ToString() : "";
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateFileW(string file, uint access, int share, IntPtr security, int mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

    /// <summary>
    /// Where a symbolic link or junction goes, without following it. Null when the path is no link, and empty when it goes
    /// anywhere but a drive letter or a relative path. FileInfo.LinkTarget cannot be used for this: it shortens network
    /// targets such as \\?\unc\server and \\?\GLOBALROOT\Device\Mup\server to what looks like a relative path.
    /// </summary>
    public static string? LinkTarget(string path)
    {
        try { if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) return null; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        // OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT
        var h = CreateFileW(path, 0, 7, 0, 3, 0x02200000, 0);
        if (h == -1) return "";
        var data = new byte[16384];
        int size;
        try { if (!DeviceIoControl(h, 0x000900A8 /* FSCTL_GET_REPARSE_POINT */, 0, 0, data, data.Length, out size, 0) || size < 20) return ""; }
        finally { CloseHandle(h); }

        uint tag = BitConverter.ToUInt32(data, 0);
        bool symlink = tag == 0xA000000C, junction = tag == 0xA0000003;
        // Other kinds, such as OneDrive files, only point elsewhere when this bit is set.
        if (!symlink && !junction) return (tag & 0x20000000) == 0 ? null : "";
        int start = (symlink ? 20 : 16) + BitConverter.ToUInt16(data, 8), length = BitConverter.ToUInt16(data, 10);
        if (start + length > size) return "";
        var target = Encoding.Unicode.GetString(data, start, length);
        if (symlink && (data[16] & 1) != 0) return Path.IsPathRooted(target) || target.Contains(':') ? "" : target;
        if (junction && target.StartsWith(@"\??\Volume{", StringComparison.OrdinalIgnoreCase)) return null; // a drive mounted in a folder
        return target.Length > 6 && target.StartsWith(@"\??\") && char.IsAsciiLetter(target[4]) && target[5] == ':' && target[6] == '\\' ? target[4..] : "";
    }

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
