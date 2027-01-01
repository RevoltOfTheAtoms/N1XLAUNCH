using System.Text.RegularExpressions;

namespace N1XLaunch;

/// <summary>Sure is false when only the name of a program says that it is this tool.</summary>
public record Status(bool Online, bool OnNetwork, List<int> Pids, string PortTakenBy, bool Sure = true);

/// <summary>Finds out which programs belong to a tool, from what is really running. It changes nothing.</summary>
public static class Checker
{
    const RegexOptions I = RegexOptions.IgnoreCase;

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
            if (ByLauncher(p, "", "")) return Claim.None; // the launcher started it for another tool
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

    /// <summary>The cmd that Runner.Hidden starts. Its mark names the tool, also when it runs a copy of the script from another folder.</summary>
    static bool StartedHere(Tool t, Proc p) => ByLauncher(p, t.Id + "\"", t.Id + ".log\"");

    /// <summary>
    /// Whether a launcher started this cmd, and for which tool. The original N1XLaunch can have started it too. Older
    /// versions gave it a log file instead of a mark, and what they started can still be running.
    /// </summary>
    static bool ByLauncher(Proc p, string tool, string log)
    {
        bool Has(string text) => p.Command.Contains(text, StringComparison.OrdinalIgnoreCase);
        return IsCmd(p) && new[] { Config.Dir, Config.Original }.Any(d => Has(Runner.Mark(d, tool)) || Has($"> \"{d}\\logs\\{log}"));
    }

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
    public static bool IsWrapper(Tool t, Proc p)
    {
        if (!IsOwner(t, p)) return false;
        if (IsShell(p)) return StartedHere(t, p) || Regex.IsMatch(p.Command, @"\s(?:/c|-f(?:ile)?)[\s""]", I); // it runs a script
        if (Regex.IsMatch(p.Name, @"^(pythonw?|py|uv)\.exe$", I)) return true;
        return !p.Path.StartsWith(Native.Windows + "\\", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(p.Path, t.Owner, I);
    }

    static List<int> Matching(string pattern, Dictionary<int, Proc> procs) =>
        procs.Values.Where(p => p.Pid != Environment.ProcessId && p.Path != "" && Regex.IsMatch(p.Text, pattern, I)).Select(p => p.Pid).ToList();

    /// <summary>A process and its ancestors. Windows reuses ids, so a "parent" younger than its child is ignored.</summary>
    public static IEnumerable<Proc> Chain(int pid, Dictionary<int, Proc> procs)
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

    // ---- What Stop has to end ----

    /// <summary>The processes to end, so that the whole tool closes with them.</summary>
    public static HashSet<int> Roots(Tool t)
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
}
