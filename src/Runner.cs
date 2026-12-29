using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace N1XLaunch;

public record Status(bool Online, bool OnNetwork, List<int> Pids, string PortTakenBy);

/// <summary>Everything the launcher does to a tool: check it, start it, stop it, change its network setting.</summary>
public static class Runner
{
    const RegexOptions I = RegexOptions.IgnoreCase;

    // ---- Status, read from what is really running ----

    public static Status Check(Tool t, List<Listener> listeners, Dictionary<int, Proc> procs)
    {
        if (t.Kind != Kind.Server || t.Port == 0)
        {
            var mine = t.Process == "" && t.Owner == "" ? [] : Matching(t.Process != "" ? t.Process : t.Owner, procs);
            return new(mine.Count > 0, false, mine, "");
        }
        var onPort = listeners.Where(l => l.Port == t.Port).ToList();
        var ours = onPort.Where(l => Chain(l.Pid, procs).Any(p => IsOwner(t, p))).ToList();
        var other = ours.Count == 0 && onPort.Count > 0 ? procs.GetValueOrDefault(onPort[0].Pid)?.Name ?? "another program" : "";
        return new(ours.Count > 0, ours.Any(l => l.OnNetwork), ours.Select(l => l.Pid).Distinct().ToList(), other);
    }

    static bool IsOwner(Tool t, Proc p) => p.Pid != Environment.ProcessId && t.Owner != "" && Regex.IsMatch(p.Text, t.Owner, I)
        && !p.Name.Equals("N1XLaunch.exe", StringComparison.OrdinalIgnoreCase);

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

    public static string LogFile(Tool t) => Path.Combine(Config.Dir, "logs", t.Id + ".log");
    /// <summary>Separate, because a running tool keeps its own log locked. The dot keeps it apart from the log of a tool called "x-stop".</summary>
    static string StopLogFile(Tool t) => Path.Combine(Config.Dir, "logs", t.Id + ".stop.log");

    /// <summary>Returns the process to watch while the tool starts, or null when Windows opens it.</summary>
    public static Process? Start(Tool t, bool lan)
    {
        if (t.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start("explorer.exe", t.Path)?.Dispose();
            return null;
        }
        if (t.Kind == Kind.Terminal)
        {
            var wt = new ProcessStartInfo("wt.exe") { UseShellExecute = true };
            foreach (var a in new[] { "-d", t.WorkDir, t.Path }) wt.ArgumentList.Add(a);
            Process.Start(wt)?.Dispose();
            return null;
        }
        if (t.Lan == LanMode.Ollama || t.Kind == Kind.App)
        {
            Process.Start(new ProcessStartInfo(t.Path, t.FullArgs) { UseShellExecute = true, WorkingDirectory = t.WorkDir })?.Dispose();
            return null;
        }

        bool newPort = t.Port > 0 && t.Port != t.DefaultPort;
        var file = t.Lan == LanMode.Script || (newPort && t.Ports == PortMode.Script) ? ScriptCopy(t, lan) : t.Path;
        var args = t.FullArgs;
        // Start options come after the script's own, so an address in them would win over the switch.
        if (t.Lan == LanMode.Script) args = SetHost(args, File.ReadAllText(t.Path), lan, out _);
        if (newPort && t.Ports == PortMode.Args)
        {
            // Replace the option when it is there already, and add it otherwise.
            var flag = t.PortArgs.Split(' ')[0];
            var there = new Regex($@"(?<!\S)({Regex.Escape(flag)}[ =])\d+");
            args = there.IsMatch(args) ? there.Replace(args, "${1}" + t.Port) : args + " " + t.PortArgs.Replace("{port}", t.Port.ToString());
        }
        if (t.Lan == LanMode.Args)
            args += " " + t.LanArgs.Replace("{host}", Host(lan)).Replace("{lan}", lan ? "true" : "false");
        return Hidden(t, file, args.Trim(), LogFile(t));
    }

    static string Host(bool lan) => lan ? "0.0.0.0" : "127.0.0.1";

    /// <summary>Whether an address, or a list of them, can be reached from other computers. Names and variables count as not.</summary>
    static bool Shared(string address) => address.Trim('"', '\'').Split(',')
        .Any(a => IPAddress.TryParse(a.Trim(), out var ip) && !IPAddress.IsLoopback(ip));

    /// <summary>
    /// Sets every network address option in a line of a script. Shared says what the last one was, because that is the
    /// one programs use; null when there is none. With LAN on, an address that is already shared stays as it is.
    /// </summary>
    static string SetHost(string line, string script, bool lan, out bool? shared)
    {
        bool comfy = Discovery.MainPy.IsMatch(script), vllm = Discovery.VllmConfig.IsMatch(script);
        bool? last = null;
        line = Discovery.AnyHostArg.Replace(line, m =>
        {
            bool listen = m.Groups[1].Value.Equals("--listen", StringComparison.OrdinalIgnoreCase), given = m.Groups[4].Success;
            if (!(listen ? comfy : vllm && given)) return m.Value;
            // ComfyUI listens on every address when --listen has none.
            last = !given || Shared(m.Groups[4].Value);
            if (lan && last == true) return m.Value;
            if (!given) return $"{m.Groups[1].Value}={Host(lan)}{m.Groups[2].Value}";
            var old = m.Groups[4].Value;
            var quote = old[0] is '"' or '\'' ? old[..1] : m.Groups[3].Value.Contains(',') ? "'" : "";
            return m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value + quote + Host(lan) + quote;
        });
        line = Discovery.HostArg.Replace(line, m =>
        {
            bool was = Shared(m.Groups[2].Value);
            last ??= was;
            return lan && was ? m.Value : m.Groups[1].Value + Host(lan);
        });
        shared = last;
        return line;
    }

    /// <summary>Runs without a window. cmd does the logging, so the tool keeps running if the launcher closes.</summary>
    static Process Hidden(Tool t, string file, string args, string log)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        var run = file.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
            ? $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{file}\" {args}" : $"\"{file}\" {args}";
        var info = new ProcessStartInfo("cmd.exe", $"/d /s /c \"{run} > \"{log}\" 2>&1 < nul\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = t.WorkDir != "" ? t.WorkDir : Path.GetDirectoryName(t.Path)!,
        };
        info.Environment["PYTHONUNBUFFERED"] = "1";
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        return Process.Start(info)!;
    }

    /// <summary>
    /// Copies the launch script with only its network address and port changed. The original stays as it is, and later
    /// edits to it are picked up on the next start.
    /// </summary>
    public static string ScriptCopy(Tool t, bool lan)
    {
        var text = File.ReadAllText(t.Path);
        var dir = Path.GetDirectoryName(t.Path)!;
        bool ps = t.Path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
        var lines = text.Split('\n');
        int changed = 0;
        void Replace(Regex r, string with)
        {
            for (int i = 0; i < lines.Length; i++)
                if (!Discovery.IsComment(lines[i]) && r.IsMatch(lines[i])) { lines[i] = r.Replace(lines[i], with); changed++; }
        }
        void Add(string value, string vllm, string comfy, string what)
        {
            if (changed == 0) Replace(Discovery.VllmConfig, $"${{1}} {vllm} {value}");
            if (changed == 0) Replace(Discovery.ComfyMain, $"${{1}} {comfy} {value}");
            if (changed == 0) throw new InvalidOperationException($"Could not find the {what} in {Path.GetFileName(t.Path)}.");
        }
        if (t.Lan == LanMode.Script)
        {
            for (int i = 0; i < lines.Length; i++)
                if (!Discovery.IsComment(lines[i])) { lines[i] = SetHost(lines[i], text, lan, out var was); if (was != null) changed++; }
            Add(Host(lan), "--host", "--listen", "network address");
        }
        if (t.Ports == PortMode.Script && t.Port > 0 && t.Port != t.DefaultPort)
        {
            changed = 0;
            Replace(Discovery.PortText, "${1}" + t.Port);
            Add(t.Port.ToString(), "--port", "--port", "port");
        }
        text = string.Join("\n", lines);
        text = ps ? text.Replace("$PSScriptRoot", dir) : Regex.Replace(text, "%~dp0", _ => dir + "\\", I);

        var folder = Path.Combine(Config.Dir, "run", t.Id);
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, Path.GetFileName(t.Path));
        File.WriteAllText(copy, text, new UTF8Encoding(ps));
        return copy;
    }

    // ---- Stop ----

    public static async Task Stop(Tool t)
    {
        if (t.StopScript != "")
        {
            using var p = Hidden(t, t.StopScript, "", StopLogFile(t));
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) throw new InvalidOperationException($"The stop script failed. The details are in {StopLogFile(t)}");
            return;
        }
        var procs = Native.Processes();
        var roots = new HashSet<int>();
        foreach (var pid in Check(t, Native.Listeners(), procs).Pids)
        {
            // Go up to the outermost process that is part of this tool, so wrappers and pause prompts close too.
            // vLLM Monitor itself is left open; only its server is stopped.
            var chain = Chain(pid, procs).ToList();
            int top = 0;
            if (!t.OpensManager)
                for (int i = 1; i < chain.Count && (IsOwner(t, chain[i])); i++) top = i;
            roots.Add(chain.Count > 0 ? chain[top].Pid : pid);
        }
        if (t.Process != "") roots.UnionWith(Matching(t.Process, procs));

        foreach (var pid in roots)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (t.Kind == Kind.App && p.CloseMainWindow())
                {
                    using var wait = new CancellationTokenSource(5000);
                    try { await p.WaitForExitAsync(wait.Token); continue; } catch (OperationCanceledException) { }
                }
                p.Kill(entireProcessTree: true);
            }
            catch (ArgumentException) { }          // already gone
            catch (InvalidOperationException) { }  // exited meanwhile
        }
        for (int i = 0; i < 40; i++)
        {
            if (!Check(t, Native.Listeners(), Native.Processes()).Online) return;
            await Task.Delay(250);
        }
        throw new InvalidOperationException($"{t.Name} is still running.");
    }

    // ---- LAN setting ----

    /// <summary>What the tool's own files say now. Null when only the launcher's setting decides.</summary>
    public static bool? ReadLan(Tool t)
    {
        static bool? Wide(Match m) => m.Success ? m.Groups[^1].Value.Trim('"', '\'') is "0.0.0.0" or "::" : null;
        try
        {
            switch (t.Lan)
            {
                case LanMode.Ollama: return Native.Sql(Discovery.OllamaDb, "select expose from settings") == 1;
                case LanMode.VllmYaml:
                    return Discovery.VllmProfiles().Any(f => Wide(Regex.Match(File.ReadAllText(f), @"(?m)^host:\s*(\S+)")) == true);
                case LanMode.Script:
                    var code = string.Join("\n", File.ReadAllLines(t.Path).Where(l => !Discovery.IsComment(l)));
                    bool? shared = null;
                    foreach (var line in code.Split('\n')) { SetHost(line, code, true, out var was); shared = was ?? shared; }
                    if (shared != null) return shared;
                    if (Discovery.VllmConfig.Match(code) is { Success: true } c)
                    {
                        // Relative to the script's folder, which is also where the script runs.
                        var dir = Path.GetDirectoryName(t.Path)!;
                        var yaml = c.Groups[2].Value.Trim('"').Replace("$PSScriptRoot", ".");
                        return Discovery.LocalFile(dir, yaml) && Wide(Regex.Match(File.ReadAllText(Path.Combine(dir, yaml)), @"(?m)^host:\s*(\S+)")) == true;
                    }
                    return false;
                case LanMode.Args when t.Id == "sillytavern":
                    return Discovery.LocalFile(t.WorkDir, "config.yaml") && Regex.IsMatch(File.ReadAllText(Path.Combine(t.WorkDir, "config.yaml")), @"(?m)^listen:\s*true");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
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
                File.WriteAllText(f, Regex.Replace(File.ReadAllText(f), @"(?m)^host:[ \t]*[^\s#]+", "host: " + Host(lan)));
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
