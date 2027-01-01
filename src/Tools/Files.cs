using System.IO;
using System.Text;

namespace N1XLaunch;

/// <summary>Opens files that came with a tool. Anyone can have written them, so none may lead to another computer or take forever to read.</summary>
public static class Files
{
    /// <summary>
    /// Whether a path found in a tool's files can be opened without contacting another computer. Windows signs in to
    /// network paths by itself, which hands that computer the user's password hash. The folder is one the search already
    /// accepted; the path is relative to it, or a full path with a drive letter.
    /// </summary>
    public static bool StaysLocal(string folder, string path, int links = 0)
    {
        // Covers \\server, //server, \\?\UNC and \??\UNC. Short names (~) are refused because .NET follows links to expand them.
        if (path == "" || path[0] is '\\' or '/' || path.Contains('~') || links > 20) return false;
        try
        {
            var full = Path.GetFullPath(Path.Combine(folder, path));
            folder = folder.TrimEnd('\\');
            var at = folder != "" && full.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) ? folder + "\\" : Path.GetPathRoot(full)!;
            var parts = full[at.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            // From the top down, so each link is read before anything behind it is touched.
            for (int i = 0; i < parts.Length; i++)
            {
                var parent = at;
                at = Path.Combine(at, parts[i]);
                if (Native.LinkTarget(at) is { } target)
                    return target != "" && StaysLocal(parent, Path.Combine([target, .. parts[(i + 1)..]]), links + 1);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>File.Exists for files that came with a tool; false when opening the file would leave this computer.</summary>
    public static bool LocalFile(string folder, string path) => StaysLocal(folder, path) && File.Exists(Path.Combine(folder, path));

    /// <summary>Launch scripts and settings files are small. Anything bigger is something else, and could keep the launcher from opening.</summary>
    public const int MaxSize = 256 * 1024;

    /// <summary>A script or settings file that came with a tool. Empty when it is missing, too big or on another computer.</summary>
    public static string Read(string folder, string path)
    {
        if (!LocalFile(folder, path)) return "";
        using var s = File.OpenRead(Path.Combine(folder, path));
        if (s.Length > MaxSize) return "";
        var bytes = new byte[s.Length + 1];
        int size = s.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (size == bytes.Length) return ""; // it grew while it was read, so it may never end
        using var r = new StreamReader(new MemoryStream(bytes, 0, size), Encoding.UTF8);
        return r.ReadToEnd();
    }

    /// <summary>The first 8 KB, for a README or a script of any size.</summary>
    public static string ReadStart(string folder, string path)
    {
        if (!LocalFile(folder, path)) return "";
        using var r = new StreamReader(Path.Combine(folder, path), Encoding.UTF8);
        var buf = new char[8192];
        return new string(buf, 0, r.ReadBlock(buf));
    }
}
