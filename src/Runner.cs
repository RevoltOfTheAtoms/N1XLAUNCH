using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace N1XLaunch;

/// <summary>Sure is false when only the name of a program says that it is this tool.</summary>
public record Status(bool Online, bool OnNetwork, List<int> Pids, string PortTakenBy, bool Sure = true);

/// <summary>Everything the launcher does to a tool: check it, start it, stop it, change its network setting.</summary>
public static class Runner
{
    const RegexOptions I = RegexOptions.IgnoreCase;

    // ---- Status, read from what is really running ----

    public static List<Status> Check(IReadOnlyList<Tool> tools, List<Listener> listeners, Dictionary<int, Proc> procs)
    {
        var all = tools.Select(t => Check(t, listeners, procs)).ToList();
        // Several tools can use the same program on the same port, such as llama-server for different models.
        for (int i = 0; i < all.Count; i++)
            if (!all[i].Sure && all.FindIndex(s => s.Sure && s.Pids.Intersect(all[i].Pids).Any()) is >= 0 and var other)
                all[i] = new(false, false, [], tools[other].Name);
        return all;
    }

    public static Status Check(Tool t, List<Listener> listeners, Dictionary<int, Proc> procs)
    {
        if (t.Kind == Kind.Terminal) return new(false, false, [], ""); // sessions are the user's own, and have no status
        if (t.Kind != Kind.Server || t.Port == 0)
        {
            // Without a port to go by, a program that only mentions the tool, such as an editor with its folder open, is not it.
            var mine = procs.Values.Where(p => p.Pid != Environment.ProcessId && (t.Kind == Kind.App && !t.Custom
                ? t.Process != "" && p.Path != "" && Regex.IsMatch(p.Path + "\n", t.Process, I) : Runs(t, p))).Select(p => p.Pid).ToList();
            return new(mine.Count > 0, false, mine, "");
        }
        var onPort = listeners.Where(l => l.Port == t.Port).ToList();
        var claims = onPort.ToLookup(l => Owns(t, l.Pid, procs));
        var ours = claims[Claim.Sure].Concat(claims[Claim.Name]).ToList();
        var other = ours.Count == 0 && onPort.Count > 0 ? procs.GetValueOrDefault(onPort[0].Pid)?.Name ?? "another program" : "";
        return new(ours.Count > 0, ours.Any(l => l.OnNetwork), ours.Select(l => l.Pid).Distinct().ToList(), other, Sure: ours.Count == 0 || claims[Claim.Sure].Any());
    }

    enum Claim { None, Name, Sure }

    /// <summary>Whether the program that holds the port is the tool. The nearest sign counts, from that program upwards.</summary>
    static Claim Owns(Tool t, int pid, Dictionary<int, Proc> procs)
    {
        bool named = procs.TryGetValue(pid, out var server) && t.Programs.Contains(server.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var p in Chain(pid, procs))
        {
            if (IsOwner(t, p)) return Claim.Sure;
            if (IsCmd(p) && (p.Command.Contains(MarkStart, StringComparison.OrdinalIgnoreCase) || p.Command.Contains($"> \"{OldLogs}\\", StringComparison.OrdinalIgnoreCase)))
                return Claim.None; // the launcher started it for another tool
        }
        return named ? Claim.Name : Claim.None;
    }

    static bool IsOwner(Tool t, Proc p) => p.Pid != Environment.ProcessId && (StartedHere(t, p) || t.Owner != "" && Regex.IsMatch(p.Text, t.Owner, I))
        && !p.Name.Equals("N1XLaunch.exe", StringComparison.OrdinalIgnoreCase);

    static bool IsCmd(Proc p) => p.Name.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase);
    static bool IsShell(Proc p) => Regex.IsMatch(p.Name, @"^(cmd|powershell|pwsh)\.exe$", I);

    /// <summary>The cmd from Hidden. Its mark names the tool, also when it runs a copy of the script from another folder.</summary>
    static bool StartedHere(Tool t, Proc p) => IsCmd(p) && (p.Command.Contains(Mark(t), StringComparison.OrdinalIgnoreCase)
        || p.Command.Contains($"> \"{Path.Combine(OldLogs, t.Id + ".log")}\"", StringComparison.OrdinalIgnoreCase)); // started by an older version, and still running

    /// <summary>Whether a process is the tool itself: its program, a shell that runs its script, or a program in its folder that the script names.</summary>
    static bool Runs(Tool t, Proc p) => t.Path != "" && (StartedHere(t, p) || p.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase)
        || IsShell(p) && Regex.IsMatch(p.Command, @"\s(?:/c|-f(?:ile)?)\s*[\s""]" + "\"*" + Regex.Escape(t.Path) + @"(?=[\s""]|$)", I)
        || t.WorkDir != "" && t.Programs.Contains(p.Name, StringComparer.OrdinalIgnoreCase)
            && p.Path.StartsWith(t.WorkDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether a process above the server is part of the tool, so that Stop closes it too. An editor or terminal with the
    /// tool's folder open also names the tool, but must stay. So must Explorer: everything opened from it would close too.
    /// </summary>
    static bool IsWrapper(Tool t, Proc p) => IsOwner(t, p) && (IsShell(p)
        ? StartedHere(t, p) || Regex.IsMatch(p.Command, @"\s(?:/c|-f(?:ile)?)[\s""]", I)
        : !p.Path.StartsWith(Native.Windows + "\\", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(p.Path, t.Owner, I) || Regex.IsMatch(p.Name, @"^(pythonw?|py|uv)\.exe$", I));

    static List<int> Matching(string pattern, Dictionary<int, Proc> procs) =>
        procs.Values.Where(p => p.Pid != Environment.ProcessId && p.Path != "" && Regex.IsMatch(p.Text, pattern, I)).Select(p => p.Pid).ToList();

    /// <summary>A process and its ancestors. Windows reuses ids, so a "parent" younger than its child is ignored.</summary>
    static IEnumerable<Proc> Chain(int pid, Dictionary<int, Proc> procs)
    {
        long born = long.MaxValue;
        for (int i = 0; i < 8 && procs.TryGetValue(pid, out var p); i++)
        {
            var created = Native.Created(pid);
            if (i > 0 && (created == 0 || created > born)) yield break;
            yield return p;
            born = created; pid = p.Parent;
        }
    }

    // ---- Start ----

    /// <summary>Goes in the command line of what the launcher starts, to recognise it later. The folder keeps test copies of the launcher apart.</summary>
    static string MarkStart => $"set \"N1XLAUNCH_TOOL={Config.Dir}\\";
    static string Mark(Tool t) => $"{MarkStart}{t.Id}\"";

    /// <summary>Older versions saved everything that tools printed here, which can be private, such as chats.</summary>
    static string OldLogs => Path.Combine(Config.Dir, "logs");

    /// <summary>Deletes what older versions saved. A tool that still runs since then keeps its file locked, so that one goes another time.</summary>
    public static void DeleteOldLogs()
    {
        try
        {
            if (!Directory.Exists(OldLogs)) return;
            foreach (var file in Directory.GetFiles(OldLogs).Where(f => f.EndsWith(".log", StringComparison.OrdinalIgnoreCase)))
                try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (!Directory.EnumerateFileSystemEntries(OldLogs).Any()) Directory.Delete(OldLogs);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Returns the process to watch while the tool starts, or null when Windows opens it.</summary>
    public static Process? Start(Tool t, bool lan)
    {
        if (t.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(Native.Explorer, t.Path)?.Dispose();
            return null;
        }
        if (t.Kind == Kind.Terminal)
        {
            var terminal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
            var info = new ProcessStartInfo(File.Exists(terminal) ? terminal : t.Path) { UseShellExecute = true, WorkingDirectory = t.WorkDir };
            if (info.FileName == terminal) foreach (var a in new[] { "-d", t.WorkDir, t.Path }) info.ArgumentList.Add(a);
            Process.Start(info)?.Dispose();
            return null;
        }
        if (t.Lan == LanMode.Ollama || t.Kind == Kind.App)
        {
            // Windows opens PowerShell scripts in an editor instead of running them.
            bool script = t.Path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
            Process.Start(new ProcessStartInfo(script ? Native.PowerShell : t.Path, script ? $"-NoProfile -ExecutionPolicy Bypass -File \"{t.Path}\" {t.FullArgs}" : t.FullArgs)
                { UseShellExecute = true, WorkingDirectory = t.WorkDir })?.Dispose();
            return null;
        }

        bool newPort = t.Port > 0 && t.Port != t.DefaultPort;
        var file = t.Lan == LanMode.Script || (newPort && t.Ports == PortMode.Script) ? ScriptCopy(t, lan) : t.Path;
        var args = t.FullArgs;
        // Start options come after the script's own, so an address in them would win over the switch.
        if (t.Lan == LanMode.Script) args = LaunchScript.SetAddress(args, false, LaunchScript.ProgramIn(LaunchScript.Code(Load(t.Path).Text, IsPs(t.Path))), lan) ?? args;
        if (newPort && t.Ports == PortMode.Args)
        {
            // Replace the option when it is there already, and add it otherwise.
            var flag = t.PortArgs.Split(' ')[0];
            var there = new Regex($@"(?<!\S)({Regex.Escape(flag)}[ =])\d+");
            args = there.IsMatch(args) ? there.Replace(args, "${1}" + t.Port) : args + " " + t.PortArgs.Replace("{port}", t.Port.ToString());
        }
        if (t.Lan == LanMode.Args)
            args += " " + t.LanArgs.Replace("{host}", LaunchScript.Host(lan)).Replace("{lan}", lan ? "true" : "false");
        return Hidden(t, file, args.Trim(), Mark(t) + "&");
    }

    static bool IsPs(string file) => file.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs without a window. What the tool prints is its own business and can be private, so it is thrown away, never read or saved.</summary>
    static Process Hidden(Tool t, string file, string args, string mark = "")
    {
        var run = IsPs(file)
            ? $"\"{Native.PowerShell}\" -NoProfile -ExecutionPolicy Bypass -File \"{file}\" {args}" : $"\"{file}\" {args}";
        var info = new ProcessStartInfo(Native.Cmd, $"/d /s /c \"{mark}{run} > nul 2>&1 < nul\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = t.WorkDir != "" ? t.WorkDir : Path.GetDirectoryName(t.Path)!,
        };
        info.Environment[RootVariable] = Path.GetDirectoryName(t.Path) ?? "";
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        return Process.Start(info)!;
    }

    /// <summary>Tells a script copy where the original is. A variable works wherever $PSScriptRoot does, and with any characters in the path.</summary>
    const string RootVariable = "N1XLAUNCH_ROOT";

    /// <summary>
    /// The script to run: a copy with only the network address and port changed, or the original when it needs no change.
    /// The original stays as it is, and later edits to it are picked up on the next start.
    /// </summary>
    public static string ScriptCopy(Tool t, bool lan)
    {
        var (text, encoding) = Load(t.Path);
        bool ps = IsPs(t.Path);
        string Need(string? changed, string what) => changed ?? throw new InvalidOperationException($"Could not find the {what} in {Path.GetFileName(t.Path)}.");
        var now = t.Lan == LanMode.Script ? Need(LaunchScript.SetHost(text, ps, lan), "network address") : text;
        if (t.Ports == PortMode.Script && t.Port > 0 && t.Port != t.DefaultPort) now = Need(LaunchScript.SetPort(now, ps, t.DefaultPort, t.Port), "port");
        if (now == text) return t.Path;

        now = ps ? Regex.Replace(now, @"\$(?:PSScriptRoot\b|\{PSScriptRoot\})|\bSplit-Path\s+(?:-(?:Parent|Path)\s+)*\$(?:PSCommandPath\b|MyInvocation\.MyCommand\.(?:Path|Definition)\b)(?!\s+-(?!Parent\b))(?:\s+-Parent\b)?",
            $"$${{env:{RootVariable}}}", I) : Regex.Replace(now, "%~dp0", $"%{RootVariable}%\\", I);
        var folder = Path.Combine(Config.Dir, "run", t.Id);
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, Path.GetFileName(t.Path));
        File.WriteAllBytes(copy, encoding.GetBytes(now));
        return copy;
    }

    /// <summary>Latin1 keeps every byte as it is, whatever the script's encoding. Only UTF-16 needs to be read as such.</summary>
    static (string Text, Encoding Encoding) Load(string script)
    {
        if (new FileInfo(script).Length > Discovery.MaxSize) throw new InvalidOperationException($"{Path.GetFileName(script)} is too big for a launch script.");
        var bytes = File.ReadAllBytes(script);
        var encoding = bytes is [0xFF, 0xFE, ..] ? Encoding.Unicode : Encoding.Latin1;
        return (encoding.GetString(bytes), encoding);
    }

    // ---- Stop ----

    /// <summary>How long a stop script can take before the launcher stops waiting for it.</summary>
    public static TimeSpan StopLimit = TimeSpan.FromMinutes(3);

    public static async Task Stop(Tool t)
    {
        if (t.StopScript != "")
        {
            using var p = Hidden(t, t.StopScript, "");
            using var limit = new CancellationTokenSource(StopLimit);
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { throw new InvalidOperationException($"The stop script is still busy after {StopLimit.TotalMinutes:0.#} minutes: {t.StopScript}"); }
            if (p.ExitCode != 0) throw new InvalidOperationException($"The stop script failed with code {p.ExitCode}. Run it yourself to see why: {t.StopScript}");
            return;
        }
        var procs = Native.Processes();
        var roots = new HashSet<int>();
        foreach (var pid in Check(t, Native.Listeners(), procs).Pids)
        {
            // All that the launcher itself started for this tool is part of it. Otherwise go up to the outermost process that
            // is, so wrappers and pause prompts close too. vLLM Monitor itself is left open; only its server is stopped.
            var chain = Chain(pid, procs).ToList();
            int top = Math.Max(0, chain.FindIndex(p => StartedHere(t, p)));
            if (top == 0 && !t.OpensManager)
                for (int i = 1; i < chain.Count && IsWrapper(t, chain[i]); i++) top = i;
            roots.Add(chain.Count > 0 ? chain[top].Pid : pid);
        }
        if (t.Process != "" && t.Kind != Kind.App) roots.UnionWith(Matching(t.Process, procs));
        if (t.Kind == Kind.App && !await Close(roots)) throw new InvalidOperationException($"{t.Name} is still open. It may be asking what to do with unsaved work.");

        string problem = "";
        foreach (var pid in roots) problem = End(pid) is { Length: > 0 } p ? " " + p : problem;
        for (int i = 0; i < 40; i++)
        {
            if (!Check(t, Native.Listeners(), Native.Processes()).Online) return;
            await Task.Delay(250);
        }
        throw new InvalidOperationException($"{t.Name} is still running.{problem}");
    }

    /// <summary>The browser that End leaves open. Null for the one that Windows opens web pages with.</summary>
    public static string? Browser;

    /// <summary>
    /// Ends a process and everything it started, except the user's browser: a tool that opens its page starts the browser
    /// when none is open yet, and all its tabs would close with the tool. Returns what went wrong.
    /// </summary>
    public static string End(int pid)
    {
        var browser = Browser ?? Native.Browser();
        // A browser that the tool controls by itself is part of it.
        bool Keep(Proc p) => p.Path.Equals(browser, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(p.Command, "-headless|--remote-debugging", I);
        string problem = "";
        try
        {
            using var p = Process.GetProcessById(pid);
            long born = Native.Created(pid);
            try { p.Kill(); } // first, so that it cannot start anything again
            catch (System.ComponentModel.Win32Exception e) { problem = e.Message; }
            // Windows reuses ids, so a "child" older than its parent is ignored.
            foreach (var child in Native.Processes().Values.Where(c => c.Parent == pid && c.Pid != pid && Native.Created(c.Pid) >= born && !Keep(c)))
                problem = End(child.Pid) is { Length: > 0 } more ? more : problem;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { } // already gone
        return problem;
    }

    /// <summary>
    /// Asks an app to close, as its own close button would, and gives it 5 seconds. False when it keeps a window open.
    /// Without one it can be ended: apps in the notification area only hide their window.
    /// </summary>
    static async Task<bool> Close(HashSet<int> pids)
    {
        var asked = new HashSet<IntPtr>(); // an app can have several windows
        for (long end = Environment.TickCount64 + 5000; ; await Task.Delay(250))
        {
            bool last = Environment.TickCount64 > end, running = false, open = false;
            foreach (var pid in pids)
                try
                {
                    using var p = Process.GetProcessById(pid);
                    running = true;
                    if (p.MainWindowHandle == 0) continue;
                    if (asked.Add(p.MainWindowHandle)) p.CloseMainWindow();
                    open |= last && p.Responding; // one that hangs cannot ask anything
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { } // already gone
            if (!running || asked.Count == 0) return true;
            if (last) return !open;
        }
    }

    // ---- LAN setting ----

    /// <summary>What the tool's own files say now. Null when only the launcher's setting decides.</summary>
    public static bool? ReadLan(Tool t)
    {
        // vLLM listens on every address when host: is empty.
        static bool Wide(string yaml) => Regex.Match(yaml, @"(?m)^host:[ \t]*([^\s#]*)") is { Success: true } m
            && (m.Groups[1].Value.Trim('"', '\'') is "" or "null" or "~" || LaunchScript.IsShared(m.Groups[1].Value));
        try
        {
            switch (t.Lan)
            {
                case LanMode.Ollama: return Native.Sql(Discovery.OllamaDb, "select expose from settings") == 1;
                case LanMode.VllmYaml:
                    return Discovery.VllmProfiles().Any(f => Wide(File.ReadAllText(f)));
                case LanMode.Script:
                    var dir = Path.GetDirectoryName(t.Path)!;
                    var code = LaunchScript.Code(Discovery.Read(dir, Path.GetFileName(t.Path)), IsPs(t.Path));
                    // Relative to the script's folder, which is also where the script runs.
                    return LaunchScript.Shares(code, LaunchScript.ProgramIn(code))
                        ?? (LaunchScript.VllmFile(code) is { } yaml && Wide(Discovery.Read(dir, yaml.Replace("$PSScriptRoot", "."))));
                case LanMode.Args when t.Known == "sillytavern":
                    return Regex.IsMatch(Discovery.Read(t.WorkDir, "config.yaml"), @"(?m)^listen:\s*true");
            }
        }
        catch (Exception) { } // whatever is wrong with its files, the tool still gets a card
        return null;
    }

    /// <summary>Tools that keep the setting in their own files, so it also applies when they are started elsewhere.</summary>
    public static bool StoresLan(Tool t) => t.Lan is LanMode.Ollama or LanMode.VllmYaml;

    public static void WriteLan(Tool t, bool lan)
    {
        if (t.Lan == LanMode.Ollama)
            Native.Sql(Discovery.OllamaDb, $"update settings set expose = {(lan ? 1 : 0)}", write: true);
        else if (t.Lan == LanMode.VllmYaml)
            foreach (var f in Discovery.VllmProfiles().ToList())
                File.WriteAllText(f, Regex.Replace(File.ReadAllText(f), @"(?m)^host:(?:[ \t]+[^\s#]+)?", "host: " + LaunchScript.Host(lan)));
    }

    /// <summary>Sets the port in every vLLM Monitor profile.</summary>
    public static void WritePort(int port)
    {
        foreach (var f in Discovery.VllmProfiles().ToList())
            File.WriteAllText(f, Regex.Replace(File.ReadAllText(f), @"(?m)^port:[ \t]*\d+", "port: " + port));
    }

    /// <summary>This laptop's address on the home network: the adapter that has a gateway.</summary>
    public static string LanAddress()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up
                     && n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet))
        {
            var ip = n.GetIPProperties();
            if (!ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            if (ip.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork) is { } a) return a.Address.ToString();
        }
        return "";
    }
}
