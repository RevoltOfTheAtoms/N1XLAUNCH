using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace N1XLaunch;

/// <summary>The details behind a card's info button. Rows that cannot be found are left out.</summary>
public static class Info
{
    const RegexOptions I = RegexOptions.IgnoreCase;

    public static (string Folder, List<(string Label, string Value)> Rows) For(Tool t, Status s, bool lanWanted)
    {
        var rows = new List<(string, string)>();
        void Row(string label, string? value) { if (!string.IsNullOrWhiteSpace(value)) rows.Add((label, value)); }

        var (folder, exe) = Install(t);
        var used = t.Path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ? ScriptPaths(t.Path).Where(Directory.Exists).ToList() : [];
        Row("Installed in", t.StopScript != "" && t.Known == "paperclip" ? Linux(t.Path) : folder);
        Row("Version", Version(t, folder, exe));
        if (used.Count > 0) Row("Folders it uses", string.Join("\n", used));
        if (!t.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) Row("Started by", t.Path);
        Row("Start options", t.FullArgs);
        if (t.Kind == Kind.Server && t.Port > 0)
        {
            var end = t.ApiOnly ? "/v1" : "";
            Row("Address", $"http://127.0.0.1:{t.Port}{end}");
            if (s.Online && s.OnNetwork && Runner.LanAddress() is { Length: > 0 } ip) Row("LAN address", $"http://{ip}:{t.Port}{end}");
        }
        if (t.Lan != LanMode.None) Row("LAN sharing", s.Online ? s.OnNetwork ? "On" : "Off" : lanWanted ? "On when started" : "Off");
        else if (t.Kind != Kind.Terminal) Row("LAN sharing", s.Online && s.OnNetwork ? "On, set by the tool itself" : t.LanNote);
        if (s.Online) Row("Running", Running(s.Pids));
        if (File.Exists(Runner.LogFile(t))) Row("Log", Runner.LogFile(t));
        return (Directory.Exists(folder) ? folder : Directory.Exists(t.WorkDir) ? t.WorkDir : "", rows);
    }

    static (string Folder, string Exe) Install(Tool t)
    {
        static string Dir(string f) => Path.GetDirectoryName(f) ?? "";
        if (t.Known == "vllm") return (Discovery.VllmRoot() ?? "", "");
        if (t.Known == "unsloth") return (Dir(Dir(t.Path)), t.Path);
        if (t.Kind == Kind.Terminal) return (Dir(t.Path), t.Path);
        if (t.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            if (t.Target != "") return (Dir(t.Target), t.Target);
            return (PackageFolder(t.Process), "");
        }
        // A script that starts a program elsewhere: the program's folder is the install location.
        if (t.Path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            var exe = ScriptPaths(t.Path).FirstOrDefault(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p));
            if (exe != null) return (Dir(exe), exe);
        }
        return (Dir(t.Path), t.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t.Path : "");
    }

    /// <summary>Full paths written in a script, with $env:NAME filled in.</summary>
    static IEnumerable<string> ScriptPaths(string script)
    {
        var code = LaunchScript.Code(Discovery.Read(Path.GetDirectoryName(script)!, Path.GetFileName(script)), ps: true);
        return Regex.Matches(code, @"['""]((?:[A-Z]:|\$env:\w+)\\[^'""\r\n]+)['""]", I)
            .Select(m => Regex.Replace(m.Groups[1].Value, @"^\$env:(\w+)", v => Environment.GetEnvironmentVariable(v.Groups[1].Value) ?? v.Value, I))
            .Where(p => Discovery.StaysLocal("", p)).Distinct();
    }

    static string Linux(string script) =>
        Regex.Match(File.ReadAllText(script), @"\$distro\s*=\s*'([^']+)'") is { Success: true } m ? $"Linux (WSL), {m.Groups[1].Value}" : "Linux (WSL)";

    /// <summary>Store apps: Windows records each package's folder in the registry.</summary>
    static string PackageFolder(string pattern)
    {
        using var all = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        foreach (var name in all?.GetSubKeyNames() ?? [])
        {
            using var k = all!.OpenSubKey(name);
            if (k?.GetValue("PackageRootFolder") is string f && pattern != "" && Regex.IsMatch(f + "\\", pattern, I)) return f;
        }
        return "";
    }

    static string Version(Tool t, string folder, string exe)
    {
        string Find(string file, string pattern) =>
            Regex.Match(Discovery.Read(folder, file), pattern) is { Success: true } m ? m.Groups[1].Value : "";
        try
        {
            if (t.Known == "vllm") return Path.GetFileName(folder);
            if (t.Known == "comfyui") return Find(@"ComfyUI\comfyui_version.py", @"__version__\s*=\s*""([^""]+)""");
            if (t.Known == "unsloth" && Directory.Exists(Path.Combine(folder, @"unsloth_studio\Lib\site-packages")))
                return Directory.EnumerateDirectories(Path.Combine(folder, @"unsloth_studio\Lib\site-packages"), "unsloth-*.dist-info")
                    .Select(d => Path.GetFileName(d)["unsloth-".Length..^".dist-info".Length]).FirstOrDefault() ?? "";
            if (Regex.Match(folder, @"\\WindowsApps\\[^\\_]+_([\d.]+)_", I) is { Success: true } pkg) return pkg.Groups[1].Value;
            if (exe != "" && File.Exists(exe)) return FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0] is { Length: > 0 } v ? v : Listed(folder);
            return Find("package.json", @"""version""\s*:\s*""([^""]+)""");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The version in Windows' list of installed apps, for programs that carry none themselves.</summary>
    static string Listed(string folder)
    {
        using var all = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
        foreach (var name in all?.GetSubKeyNames() ?? [])
        {
            using var k = all!.OpenSubKey(name);
            if (k?.GetValue("InstallLocation") is string f && f.Trim('"').TrimEnd('\\').Equals(folder, StringComparison.OrdinalIgnoreCase))
                return k.GetValue("DisplayVersion") as string ?? "";
        }
        return "";
    }

    static string Running(List<int> pids)
    {
        long bytes = 0; DateTime since = DateTime.MaxValue; var alive = new List<int>();
        foreach (var pid in pids)
            try
            {
                using var p = Process.GetProcessById(pid);
                bytes += p.WorkingSet64;
                if (p.StartTime < since) since = p.StartTime;
                alive.Add(pid);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        if (alive.Count == 0) return "";
        var when = since.Date == DateTime.Today ? $"{since:HH:mm}" : $"{since:d MMMM HH:mm}";
        return $"Since {when}, {bytes / 1073741824.0:0.0} GB RAM, process {string.Join(", ", alive)}";
    }
}
