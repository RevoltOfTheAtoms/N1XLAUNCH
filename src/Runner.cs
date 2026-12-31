using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace N1XLaunch;

/// <summary>Sure is false when only the name of a program says that it is this tool.</summary>
public record Status(bool Online, bool OnNetwork, List<int> Pids, string PortTakenBy, bool Sure = true);

/// <summary>Everything the launcher does to a tool: check it, start it and stop it.</summary>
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
            bool foundApp = t.Kind == Kind.App && !t.Custom;
            var mine = procs.Values.Where(p => p.Pid != Environment.ProcessId && (foundApp ? IsApp(t, p) : Runs(t, p)))
                .Select(p => p.Pid).ToList();
            return new(mine.Count > 0, false, mine, "");
        }
        var onPort = listeners.Where(l => l.Port == t.Port).ToList();
        var claims = onPort.ToLookup(l => Owns(t, l.Pid, procs));
        var ours = claims[Claim.Sure].Concat(claims[Claim.Name]).ToList();
        if (ours.Count == 0)
        {
            var other = onPort.Count > 0 ? procs.GetValueOrDefault(onPort[0].Pid)?.Name ?? "another program" : "";
            return new(false, false, [], other);
        }
        return new(true, ours.Any(l => l.OnNetwork), ours.Select(l => l.Pid).Distinct().ToList(), "", Sure: claims[Claim.Sure].Any());
    }

    enum Claim { None, Name, Sure }

    /// <summary>Whether the program that holds the port is the tool. The nearest sign counts, from that program upwards.</summary>
    static Claim Owns(Tool t, int pid, Dictionary<int, Proc> procs)
    {
        bool named = procs.TryGetValue(pid, out var server) && t.Programs.Contains(server.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var p in Chain(pid, procs))
        {
            if (IsOwner(t, p)) return Claim.Sure;
            if (IsCmd(p) && LogsTo(p, @"logs\")) return Claim.None; // the launcher started it for another tool
        }
        return named ? Claim.Name : Claim.None;
    }

    static bool IsOwner(Tool t, Proc p)
    {
        if (p.Pid == Environment.ProcessId || p.Name.Equals("N1XLaunch.exe", StringComparison.OrdinalIgnoreCase)) return false;
        return StartedHere(t, p) || t.Owner != "" && Regex.IsMatch(p.Text, t.Owner, I);
    }

    static bool IsCmd(Proc p) => p.Name.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase);
    static bool IsShell(Proc p) => Regex.IsMatch(p.Name, @"^(cmd|powershell|pwsh)\.exe$", I);

    /// <summary>The cmd from Hidden. Its log file names the tool, also when it runs a copy of the script from another folder.</summary>
    static bool StartedHere(Tool t, Proc p) => IsCmd(p) && LogsTo(p, $"logs\\{t.Id}.log\"");
    /// <summary>The original N1XLaunch can have started it too.</summary>
    static bool LogsTo(Proc p, string log) =>
        new[] { Config.Dir, Config.Original }.Any(d => p.Command.Contains($"> \"{d}\\{log}", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a process is an app that the search found.</summary>
    static bool IsApp(Tool t, Proc p) => t.Process != "" && p.Path != "" && Regex.IsMatch(p.Path + "\n", t.Process, I);

    /// <summary>
    /// Whether a process is the tool itself: its program, a shell that runs its script, or a program in its folder that the
    /// script names.
    /// </summary>
    static bool Runs(Tool t, Proc p)
    {
        if (t.Path == "") return false;
        if (StartedHere(t, p) || p.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase)) return true;
        if (IsShell(p) && Regex.IsMatch(p.Command, @"\s(?:/c|-f(?:ile)?)\s*[\s""]" + "\"*" + Regex.Escape(t.Path) + @"(?=[\s""]|$)", I)) return true;
        return t.WorkDir != "" && t.Programs.Contains(p.Name, StringComparer.OrdinalIgnoreCase)
            && p.Path.StartsWith(t.WorkDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether a process above the server is part of the tool, so that Stop closes it too. An editor or terminal with the
    /// tool's folder open also names the tool, but must stay. So must Explorer: everything opened from it would close too.
    /// </summary>
    static bool IsWrapper(Tool t, Proc p)
    {
        if (!IsOwner(t, p)) return false;
        if (IsShell(p)) return StartedHere(t, p) || Regex.IsMatch(p.Command, @"\s(?:/c|-f(?:ile)?)[\s""]", I); // it runs a script
        if (Regex.IsMatch(p.Name, @"^(pythonw?|py|uv)\.exe$", I)) return true;
        return !p.Path.StartsWith(Native.Windows + "\\", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(p.Path, t.Owner, I);
    }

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
            born = created;
            pid = p.Parent;
        }
    }

    // ---- Start ----

    public static string LogFile(Tool t) => Path.Combine(Config.Dir, "logs", t.Id + ".log");
    /// <summary>Separate, because a running tool keeps its own log locked. The dot keeps it apart from the log of a tool called "x-stop".</summary>
    static string StopLogFile(Tool t) => Path.Combine(Config.Dir, "logs", t.Id + ".stop.log");

    /// <summary>Returns the process to watch while the tool starts, or null when Windows opens it.</summary>
    public static Process? Start(Tool t, bool lan)
    {
        if (t.InStartMenu) Process.Start(Native.Explorer, t.Path)?.Dispose();
        else if (t.Kind == Kind.Terminal) OpenTerminal(t);
        else if (t.Lan == LanMode.Ollama || t.Kind == Kind.App) OpenApp(t);
        else
        {
            bool copy = t.Lan == LanMode.Script || t.Ports == PortMode.Script && HasNewPort(t);
            return Hidden(t, copy ? ScriptCopy(t, lan) : t.Path, StartOptions(t, lan), LogFile(t));
        }
        return null;
    }

    static void OpenTerminal(Tool t)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var terminal = Path.Combine(local, @"Microsoft\WindowsApps\wt.exe");
        var info = new ProcessStartInfo(t.Path) { UseShellExecute = true, WorkingDirectory = t.WorkDir };
        if (File.Exists(terminal))
        {
            info.FileName = terminal;
            foreach (var a in new[] { "-d", t.WorkDir, t.Path }) info.ArgumentList.Add(a);
        }
        Process.Start(info)?.Dispose();
    }

    static void OpenApp(Tool t)
    {
        // Windows opens PowerShell scripts in an editor instead of running them.
        var info = LaunchScript.IsPowerShell(t.Path)
            ? new ProcessStartInfo(Native.PowerShell, PowerShellArgs(t.Path, t.FullArgs))
            : new ProcessStartInfo(t.Path, t.FullArgs);
        info.UseShellExecute = true;
        info.WorkingDirectory = t.WorkDir;
        Process.Start(info)?.Dispose();
    }

    static bool HasNewPort(Tool t) => t.Port > 0 && t.Port != t.DefaultPort;

    /// <summary>The tool's start options, with its port and network address when it takes those as options.</summary>
    static string StartOptions(Tool t, bool lan)
    {
        var args = t.FullArgs;
        if (t.Lan == LanMode.Script)
        {
            // These come after the script's own, so an address in them would win over the switch.
            var program = LaunchScript.ProgramIn(LaunchScript.Code(Load(t.Path).Text, LaunchScript.IsPowerShell(t.Path)));
            args = LaunchScript.SetAddress(args, false, program, lan) ?? args;
        }
        if (t.Ports == PortMode.Args && HasNewPort(t))
        {
            // Replace the option when it is there already, and add it otherwise.
            var flag = t.PortArgs.Split(' ')[0];
            var there = new Regex($@"(?<!\S)({Regex.Escape(flag)}[ =])\d+");
            if (there.IsMatch(args)) args = there.Replace(args, "${1}" + t.Port);
            else args += " " + t.PortArgs.Replace("{port}", t.Port.ToString());
        }
        if (t.Lan == LanMode.Args)
            args += " " + t.LanArgs.Replace("{host}", LaunchScript.Host(lan)).Replace("{lan}", lan ? "true" : "false");
        return args.Trim();
    }

    /// <summary>What PowerShell needs to run a script. By default Windows does not allow scripts.</summary>
    static string PowerShellArgs(string script, string args) => $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" {args}";

    /// <summary>Runs without a window. cmd does the logging, so the tool keeps running if the launcher closes.</summary>
    static Process Hidden(Tool t, string file, string args, string log)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        var run = LaunchScript.IsPowerShell(file) ? $"\"{Native.PowerShell}\" {PowerShellArgs(file, args)}" : $"\"{file}\" {args}";
        var info = new ProcessStartInfo(Native.Cmd, $"/d /s /c \"{run} > \"{log}\" 2>&1 < nul\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = t.WorkDir != "" ? t.WorkDir : Path.GetDirectoryName(t.Path)!,
        };
        info.Environment[RootVariable] = Path.GetDirectoryName(t.Path) ?? "";
        info.Environment["PYTHONUNBUFFERED"] = "1";
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        return Process.Start(info)!;
    }

    /// <summary>
    /// Tells a script copy where the original is. A variable works wherever $PSScriptRoot does, and with any characters in
    /// the path.
    /// </summary>
    const string RootVariable = "N1XLAUNCH_ROOT";
    /// <summary>The ways a PowerShell script asks for its own folder: $PSScriptRoot, or Split-Path with its own path.</summary>
    const string OwnFolder = @"\$(?:PSScriptRoot\b|\{PSScriptRoot\})|" +
        @"\bSplit-Path\s+(?:-(?:Parent|Path)\s+)*\$(?:PSCommandPath\b|MyInvocation\.MyCommand\.(?:Path|Definition)\b)(?!\s+-(?!Parent\b))(?:\s+-Parent\b)?";

    /// <summary>
    /// The script to run: a copy with only the network address and port changed, or the original when it needs no change.
    /// The original stays as it is, and later edits to it are picked up on the next start.
    /// </summary>
    public static string ScriptCopy(Tool t, bool lan)
    {
        var (text, encoding) = Load(t.Path);
        bool ps = LaunchScript.IsPowerShell(t.Path);
        string Need(string? changed, string what) =>
            changed ?? throw new InvalidOperationException($"Could not find the {what} in {Path.GetFileName(t.Path)}.");
        var now = t.Lan == LanMode.Script ? Need(LaunchScript.SetHost(text, ps, lan), "network address") : text;
        if (t.Ports == PortMode.Script && HasNewPort(t)) now = Need(LaunchScript.SetPort(now, ps, t.DefaultPort, t.Port), "port");
        if (now == text) return t.Path;

        now = ps ? Regex.Replace(now, OwnFolder, $"$${{env:{RootVariable}}}", I) : Regex.Replace(now, "%~dp0", $"%{RootVariable}%\\", I);
        var folder = Path.Combine(Config.Dir, "run", t.Id);
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, Path.GetFileName(t.Path));
        File.WriteAllBytes(copy, encoding.GetBytes(now));
        return copy;
    }

    /// <summary>Latin1 keeps every byte as it is, whatever the script's encoding. Only UTF-16 needs to be read as such.</summary>
    static (string Text, Encoding Encoding) Load(string script)
    {
        if (new FileInfo(script).Length > Files.MaxSize)
            throw new InvalidOperationException($"{Path.GetFileName(script)} is too big for a launch script.");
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
            await RunStopScript(t);
            return;
        }
        var roots = Roots(t);
        if (t.Kind == Kind.App && !await Close(roots))
            throw new InvalidOperationException($"{t.Name} is still open. It may be asking what to do with unsaved work.");

        string problem = "";
        foreach (var pid in roots) problem = End(pid) is { Length: > 0 } p ? " " + p : problem;
        for (int i = 0; i < 40; i++)
        {
            if (!Check(t, Native.Listeners(), Native.Processes()).Online) return;
            await Task.Delay(250);
        }
        throw new InvalidOperationException($"{t.Name} is still running.{problem}");
    }

    static async Task RunStopScript(Tool t)
    {
        var log = StopLogFile(t);
        using var p = Hidden(t, t.StopScript, "", log);
        using var limit = new CancellationTokenSource(StopLimit);
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException($"The stop script is still busy after {StopLimit.TotalMinutes:0.#} minutes. The details are in {log}");
        }
        if (p.ExitCode != 0) throw new InvalidOperationException($"The stop script failed. The details are in {log}");
    }

    /// <summary>The processes to end, so that the whole tool closes with them.</summary>
    static HashSet<int> Roots(Tool t)
    {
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
        return roots;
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
        bool Keep(Proc p) =>
            p.Path.Equals(browser, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(p.Command, "-headless|--remote-debugging", I);
        string problem = "";
        try
        {
            using var p = Process.GetProcessById(pid);
            long born = Native.Created(pid);
            try { p.Kill(); } // first, so that it cannot start anything again
            catch (System.ComponentModel.Win32Exception e) { problem = e.Message; }
            // Windows reuses ids, so a "child" older than its parent is ignored.
            bool Started(Proc c) => c.Parent == pid && c.Pid != pid && Native.Created(c.Pid) >= born;
            foreach (var child in Native.Processes().Values.Where(c => Started(c) && !Keep(c)))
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

    // ---- This PC's own address ----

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
}
