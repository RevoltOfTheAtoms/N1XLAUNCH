using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace N1XLaunch;

/// <summary>Everything the launcher does to a tool: start it and stop it.</summary>
public static class Runner
{
    const RegexOptions I = RegexOptions.IgnoreCase;

    // ---- Start ----

    /// <summary>
    /// Goes in the command line of every tool that a launcher starts, to recognise it later. The settings folder keeps the
    /// launchers of one PC apart.
    /// </summary>
    public static string Mark(string settings, string id) => $"set \"N1XLAUNCH_TOOL={settings}\\{id}";

    static string Logs => Path.Combine(Config.Dir, "logs");
    public static string LogFile(Tool t) => Path.Combine(Logs, t.Id + ".log");

    /// <summary>Whether the launcher gets to see what it prints. Windows opens the others, or they have a window of their own.</summary>
    public static bool CanSaveLog(Tool t) => t.Kind == Kind.Server && !t.InStartMenu && t.Lan != LanMode.Ollama;

    /// <summary>
    /// Deletes what tools printed, except for the tools whose log the user wants, by their ids. It can be private, such as
    /// chats, and older versions saved it for every tool. A tool that still runs keeps its file locked, so that one goes
    /// another time.
    /// </summary>
    public static void DeleteLogs(IEnumerable<string> wanted)
    {
        var logs = Logs;
        var keep = wanted.Select(id => id + ".log").ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(logs)) return;
            foreach (var file in Directory.GetFiles(logs).Where(f => f.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !keep.Contains(Path.GetFileName(f))))
            {
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (!Directory.EnumerateFileSystemEntries(logs).Any()) Directory.Delete(logs);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Returns the process to watch while the tool starts, or null when Windows opens it.</summary>
    public static Process? Start(Tool t, bool lan, bool saveLog = false)
    {
        if (t.InStartMenu) Process.Start(Native.Explorer, t.Path)?.Dispose();
        else if (t.Kind == Kind.Terminal) OpenTerminal(t);
        else if (t.Lan == LanMode.Ollama || t.Kind == Kind.App) OpenApp(t);
        else
        {
            bool copy = t.Lan == LanMode.Script || t.Ports == PortMode.Script && HasNewPort(t);
            return Hidden(t, copy ? ScriptCopy(t, lan) : t.Path, StartOptions(t, lan), Mark(Config.Dir, t.Id) + "\"&", saveLog ? NewLog(t) : "nul");
        }
        return null;
    }

    /// <summary>
    /// An empty log, or "nul" when it cannot be written, such as when something from the last start still has it open. cmd
    /// would not start the tool then.
    /// </summary>
    static string NewLog(Tool t)
    {
        try
        {
            Directory.CreateDirectory(Logs);
            File.Create(LogFile(t)).Dispose();
            return LogFile(t);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "nul"; }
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

    /// <summary>Brings the window of a running tool to the front. False when it has none.</summary>
    public static bool Show(Tool t)
    {
        var procs = Native.Processes();
        var own = Checker.Check(t, Native.Listeners(), procs).Pids.ToHashSet();
        var roots = Checker.Roots(t);
        var browser = Browser ?? Native.Browser();
        bool BelongsTo(Proc p)
        {
            if (t.OpensManager) return Checker.IsWrapper(t, p); // the status is about its server, which has no window
            if (own.Contains(p.Pid)) return true;
            // What a script starts is part of the tool. What an app starts, such as an editor, is not that app.
            return !t.InStartMenu && !IsBrowser(p, browser) && Checker.Chain(p.Pid, procs).Any(a => roots.Contains(a.Pid));
        }
        var windows = Native.OpenWindows().Where(w => procs.TryGetValue(w.Pid, out var p) && BelongsTo(p))
            .OrderBy(w => w.Console).ThenByDescending(w => own.Contains(w.Pid)).ToList(); // a script's own window before its console
        if (windows.Count == 0) return false;
        Native.BringToFront(windows[0].Window);
        return true;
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

    /// <summary>
    /// Runs without a window. What it prints can be private, so that is thrown away ("nul") unless the user wants it in a
    /// file. cmd writes that file, so the tool keeps running when the launcher closes.
    /// </summary>
    static Process Hidden(Tool t, string file, string args, string mark = "", string output = "nul")
    {
        var run = LaunchScript.IsPowerShell(file) ? $"\"{Native.PowerShell}\" {PowerShellArgs(file, args)}" : $"\"{file}\" {args}";
        var info = new ProcessStartInfo(Native.Cmd, $"/d /s /c \"{mark}{run} > \"{output}\" 2>&1 < nul\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = t.WorkDir != "" ? t.WorkDir : Path.GetDirectoryName(t.Path)!,
        };
        info.Environment[RootVariable] = Path.GetDirectoryName(t.Path) ?? "";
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
        var roots = Checker.Roots(t);
        if (t.Kind == Kind.App && !await Close(roots))
            throw new InvalidOperationException($"{t.Name} is still open. It may be asking what to do with unsaved work.");

        string problem = "";
        foreach (var pid in roots) problem = End(pid) is { Length: > 0 } p ? " " + p : problem;
        for (int i = 0; i < 40; i++)
        {
            if (!Checker.Check(t, Native.Listeners(), Native.Processes()).Online) return;
            await Task.Delay(250);
        }
        throw new InvalidOperationException($"{t.Name} is still running.{problem}");
    }

    static async Task RunStopScript(Tool t)
    {
        using var p = Hidden(t, t.StopScript, "");
        using var limit = new CancellationTokenSource(StopLimit);
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException($"The stop script is still busy after {StopLimit.TotalMinutes:0.#} minutes: {t.StopScript}");
        }
        if (p.ExitCode != 0) throw new InvalidOperationException($"The stop script failed with code {p.ExitCode}. Run it yourself to see why: {t.StopScript}");
    }

    /// <summary>The browser that End leaves open. Null for the one that Windows opens web pages with.</summary>
    public static string? Browser;

    /// <summary>Whether a process is the user's browser. One that the tool controls by itself is part of the tool.</summary>
    static bool IsBrowser(Proc p, string browser) =>
        p.Path.Equals(browser, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(p.Command, "-headless|--remote-debugging", I);

    /// <summary>
    /// Ends a process and everything it started, except the user's browser: a tool that opens its page starts the browser
    /// when none is open yet, and all its tabs would close with the tool. Returns what went wrong.
    /// </summary>
    public static string End(int pid)
    {
        var browser = Browser ?? Native.Browser();
        string problem = "";
        try
        {
            using var p = Process.GetProcessById(pid);
            long born = Native.Created(pid);
            try { p.Kill(); } // first, so that it cannot start anything again
            catch (System.ComponentModel.Win32Exception e) { problem = e.Message; }
            // Windows reuses ids, so a "child" older than its parent is ignored.
            bool Started(Proc c) => c.Parent == pid && c.Pid != pid && Native.Created(c.Pid) >= born;
            foreach (var child in Native.Processes().Values.Where(c => Started(c) && !IsBrowser(c, browser)))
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
}
