using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace N1XLaunch;

/// <summary>Finds installed AI tools. Read-only: nothing is started or changed.</summary>
public static class Discovery
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    const RegexOptions I = RegexOptions.IgnoreCase;

    // Desktop AI apps, matched by exact Start menu name.
    static readonly (string Pattern, string About)[] KnownApps =
    {
        ("Pinokio", "Installs and runs AI apps"),
        ("Hermes Agent", "AI agent"),
        ("OpenClaw", "Personal AI assistant"),
        ("LM Studio", "Local model runner"),
        ("Jan", "Local model chat"),
        ("GPT4All", "Local model chat"),
        ("AnythingLLM", "Chat with documents"),
        ("Msty.*", "Local model chat"),
        ("Cherry Studio", "Model chat"),
        ("Open WebUI", "Model chat"),
        ("Stability Matrix", "Image generation manager"),
        ("Invoke( Community Edition)?|InvokeAI", "Image generation"),
        ("Claude", "Claude desktop app"),
        ("ChatGPT", "ChatGPT desktop app"),
        ("Codex", "Coding agent"),
        ("(Microsoft )?Copilot", "Microsoft assistant"),
        ("Cursor", "AI code editor"),
        ("Windsurf", "AI code editor"),
        ("OpenCode", "Coding agent"),
    };

    static readonly (string Command, string Name, string About)[] KnownCommands =
    {
        ("claude", "Claude Code", "Coding agent"),
        ("codex", "Codex CLI", "Coding agent"),
        ("gemini", "Gemini CLI", "Coding agent"),
        ("opencode", "OpenCode", "Coding agent"),
        ("aider", "Aider", "Coding agent"),
    };

    static readonly Regex ScriptName = new(@"^(start|launch|run|webui)([-_ ].*)?\.(bat|cmd|ps1)$", I);
    static readonly Regex AiWords = new(@"llama[-.]?(server|cpp)|\bvllm\b|\bollama\b|comfyui|\bLLMs?\b|language model|stable.?diffusion|text-generation|gradio|transformers|openai[- ]compatible|\bcuda\b|\bpaperclip\b", LaunchScript.Safe);
    static readonly Regex ExeName = new(@"[\w.-]+\.exe", LaunchScript.Safe);

    public static List<Tool> Scan(Config config)
    {
        var tools = new List<Tool>();
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // folders already covered
        void Add(Tool? t)
        {
            // A folder that has the id of an app does not replace it; TellApart gives it another one.
            if (t != null && !tools.Any(x => x.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase) && !t.Custom || x.Id == t.Id && x.Found == "" && t.Found == "")) tools.Add(t);
        }
        // Whatever is wrong with one tool or folder, the others must still show up and the launcher must open.
        static void Try(Action a) { try { a(); } catch (Exception) { } }

        List<StartApp> apps = StartApps();
        List<string> folders = [];
        Try(() => folders = SearchFolders(config));

        foreach (var dir in folders) Try(() => Add(ComfyUi(dir, claimed)));
        Try(() => Add(Ollama()));
        foreach (var dir in folders) Try(() => Add(SillyTavern(dir, claimed, apps)));
        Try(() => Add(Vllm(apps)));
        Try(() => Add(Unsloth()));
        Try(() => Add(Paperclip()));
        foreach (var dir in folders)
            Try(() =>
            {
                if (claimed.Contains(dir)) return;
                foreach (var t in Scripts(dir)) Add(t);
            });
        foreach (var (pattern, about) in KnownApps)
            foreach (var a in apps.Where(a => Regex.IsMatch(a.Name, $"^({pattern})$", I)))
                Add(App(a, about));
        foreach (var (cmd, name, about) in KnownCommands)
            if (OnPath(cmd) is { } exe)
                Add(new() { Id = cmd + "-cli", Name = name, Description = about, Kind = Kind.Terminal, Path = exe, WorkDir = Home, Icon = exe, LanNote = "Runs in a terminal" });
        foreach (var t in config.Custom) Add(t);
        TellApart(tools, config);
        return tools;
    }

    /// <summary>
    /// Gives each tool from a folder its own id and name. Anyone can publish a folder that looks like a well-known tool or
    /// app, so it must not take that one's card, name or settings.
    /// </summary>
    static void TellApart(List<Tool> tools, Config config)
    {
        var taken = tools.Where(t => t.Found == "").Select(t => t.Id).ToHashSet();
        foreach (var t in tools.Where(t => t.Found != ""))
        {
            // Settings stay with the tool they were made for, as long as it is still there.
            bool another = taken.Contains(t.Id) || config.Tools.TryGetValue(t.Id, out var o) && o.Found is { } place
                && !place.Equals(t.Found, StringComparison.OrdinalIgnoreCase) && Path.Exists(place);
            var own = t.Id + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(t.Found.ToLowerInvariant())))[..8].ToLowerInvariant();
            if (another || config.Tools.ContainsKey(own)) t.Id = own;
            while (!taken.Add(t.Id)) t.Id += "-2"; // a folder can be called what another one is given here
        }
        foreach (var same in tools.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            var found = same.Where(t => t.Found != "").ToList();
            bool shortName = found.DistinctBy(t => Path.GetFileName(t.Found), StringComparer.OrdinalIgnoreCase).Count() == found.Count;
            foreach (var t in found) t.Name += $" ({(shortName ? Path.GetFileName(t.Found) : t.Found)})";
        }
        // The name is enough to recognise the only ComfyUI, however it was started. Several need their folder too.
        if (tools.Where(t => t.Known == "comfyui").ToList() is { Count: > 1 } several)
            foreach (var t in several) t.Owner = Inside(t.WorkDir);
    }

    /// <summary>
    /// A pattern for paths in a folder, or the folder itself as the last word or before an option. Not for "C:\Tool - Copy"
    /// when the folder is C:\Tool.
    /// </summary>
    public static string Inside(string folder) => Regex.Escape(folder.TrimEnd('\\')).Replace(@"\\", @"[\\/]") + @"(?:[\\/""']|\s*$|\s+(?:--?\w|/\w|""))";

    // ---- Tools that need specific handling ----

    static Tool? ComfyUi(string dir, HashSet<string> claimed)
    {
        if (!LocalFile(dir, @"ComfyUI\main.py")) return null;
        var bat = new[] { "launch.bat", "run_nvidia_gpu.bat" }.FirstOrDefault(f => Read(dir, f) != "");
        if (bat == null) return null;
        claimed.Add(dir); claimed.Add(Path.Combine(dir, "ComfyUI"));
        return new()
        {
            Id = "comfyui", Known = "comfyui", Found = dir, Name = "ComfyUI", Description = "Image and video generation", Path = Path.Combine(dir, bat), WorkDir = dir,
            Port = FindPort(LaunchScript.Code(Read(dir, bat), false)) ?? 8188, Owner = "ComfyUI", Lan = LanMode.Script, Ports = PortMode.Script,
        };
    }

    static Tool? Ollama()
    {
        var exe = Path.Combine(Local, @"Programs\Ollama\ollama app.exe");
        if (!File.Exists(exe)) return null;
        bool canSwitch = false, on = false;
        try { on = Native.Sql(OllamaDb, "select expose from settings") == 1; canSwitch = File.Exists(OllamaDb); } catch (InvalidOperationException) { }
        // Ollama follows this Windows variable whenever its own network setting is off, so then the switch could not keep it local.
        var (shared, port) = OllamaHost(Environment.GetEnvironmentVariable("OLLAMA_HOST"));
        bool variable = shared || port != 11434;
        return new()
        {
            Id = "ollama", Known = "ollama", Name = "Ollama", Description = "Local model server", Path = exe, WorkDir = Path.GetDirectoryName(exe)!,
            Port = on ? 11434 : port, Owner = @"\\Ollama\\", Process = @"\\ollama app\.exe|\\ollama\.exe""?\s+serve", ApiOnly = true,
            Icon = new[] { "app.ico", "ollama.exe" }.Select(f => Path.Combine(Path.GetDirectoryName(exe)!, f)).FirstOrDefault(File.Exists) ?? exe,
            Lan = canSwitch && !variable ? LanMode.Ollama : LanMode.None, LanNote = variable ? "Set by OLLAMA_HOST" : canSwitch ? "" : "Set in Ollama's settings",
        };
    }

    /// <summary>What OLLAMA_HOST says, read the way Ollama does: [scheme://]host[:port][/path]. Without a host it means every address.</summary>
    public static (bool Shared, int Port) OllamaHost(string? value)
    {
        int port = 11434;
        var s = (value ?? "").Trim();
        if (s.Split("://", 2) is [var scheme, var rest]) { s = rest; port = scheme == "https" ? 443 : 80; }
        s = s.Split('/')[0];
        if (s == "") return (false, port);
        // An IPv6 address has colons of its own, and needs brackets when a port follows.
        int colon = s.LastIndexOf(':');
        if (colon >= 0 && (s.IndexOf(':') == colon || s[..colon].EndsWith(']')))
        {
            if (int.TryParse(s[(colon + 1)..], out int p) && p is > 0 and < 65536) port = p;
            s = s[..colon];
        }
        return (!LaunchScript.IsLocal(s), port);
    }

    public static string OllamaDb => Path.Combine(Local, @"Ollama\db.sqlite");

    static Tool? SillyTavern(string dir, HashSet<string> claimed, List<StartApp> apps)
    {
        if (!LocalFile(dir, "server.js") || !LocalFile(dir, "Start.bat") || !LocalFile(dir, @"default\config.yaml")) return null;
        claimed.Add(dir);
        return new()
        {
            Id = "sillytavern", Known = "sillytavern", Found = dir, Name = "SillyTavern", Description = "Character chat", Path = Path.Combine(dir, "Start.bat"),
            Args = "--browserLaunchEnabled false", WorkDir = dir, Port = YamlPort(Path.Combine(dir, "config.yaml")) ?? 8000,
            Owner = Inside(dir), Lan = LanMode.Args, LanArgs = "--listen {lan}", Ports = PortMode.Args, PortArgs = "--port {port}",
            Icon = apps.FirstOrDefault(a => a.Name == "SillyTavern")?.Parsing ?? "",
        };
    }

    static Tool? Vllm(List<StartApp> apps)
    {
        var app = apps.FirstOrDefault(a => a.Name == "vLLM Monitor");
        if (app == null) return null;
        var profiles = VllmProfiles().ToList();
        return new()
        {
            Id = "vllm", Known = "vllm", Name = "vLLM", Description = "Pick a model in vLLM Monitor", Path = app.Parsing, Icon = app.Parsing, OpensManager = true,
            Port = profiles.Select(YamlPort).FirstOrDefault(p => p != null) ?? 8000,
            Owner = @"vLLM for RTX Spark", Lan = profiles.Count > 0 ? LanMode.VllmYaml : LanMode.None, LanNote = "Set in the vLLM profile",
            Ports = profiles.Any(p => YamlPort(p) != null) ? PortMode.VllmYaml : PortMode.None,
        };
    }
    /// <summary>The newest installed version's folder.</summary>
    public static string? VllmRoot()
    {
        var root = Path.Combine(Local, @"Programs\vLLM for RTX Spark");
        return !Directory.Exists(root) ? null : Directory.GetDirectories(root).Where(d => Version.TryParse(Path.GetFileName(d), out _))
            .MaxBy(d => Version.Parse(Path.GetFileName(d)));
    }
    /// <summary>Profiles of the newest installed version that already name a host.</summary>
    public static IEnumerable<string> VllmProfiles()
    {
        var newest = VllmRoot();
        var configs = newest == null ? "" : Path.Combine(newest, "configs");
        return !Directory.Exists(configs) ? [] :
            Directory.EnumerateFiles(configs, "*.yaml", SearchOption.AllDirectories).Where(f => Regex.IsMatch(File.ReadAllText(f), @"(?m)^host:")).Order();
    }

    static Tool? Unsloth()
    {
        var exe = Path.Combine(Home, @".unsloth\studio\bin\unsloth.exe");
        if (!File.Exists(exe)) return null;
        var app = Path.Combine(Local, @"Unsloth Studio (Desktop)\unsloth-studio.exe");
        return new()
        {
            Id = "unsloth", Known = "unsloth", Name = "Unsloth Studio", Description = "Train and run models", Path = exe, WorkDir = Home,
            Args = "studio -p 8888 --no-cloudflare", Port = 8888, Owner = "unsloth", Lan = LanMode.Args, LanArgs = "-H {host}", Ports = PortMode.Args, PortArgs = "-p {port}",
            Icon = File.Exists(app) ? app : exe,
        };
    }

    static Tool? Paperclip()
    {
        var start = Path.Combine(Docs, "Start-Paperclip.ps1");
        if (!File.Exists(start)) return null;
        var stop = Path.Combine(Docs, "Stop-Paperclip.ps1");
        return new()
        {
            Id = "paperclip", Known = "paperclip", Name = "Paperclip", Description = "AI company, runs in Linux", Path = start, Args = "-NoBrowser", WorkDir = Docs,
            Port = 3100, Owner = "wslrelay|wslhost", StopScript = File.Exists(stop) ? stop : "",
            LanNote = "Set up for this laptop only",
        };
    }

    // ---- Launch scripts in the user's own folders ----

    static IEnumerable<Tool> Scripts(string dir)
    {
        bool shared = dir.Equals(Docs, StringComparison.OrdinalIgnoreCase); // many unrelated scripts live here
        var files = Directory.GetFiles(dir).Where(f => ScriptName.IsMatch(Path.GetFileName(f)) && LocalFile(dir, Path.GetFileName(f))).Order().ToList();
        if (files.Count == 0) yield break;
        var readme = shared ? "" : ReadStart(dir, "README.md");
        if (!shared) files = files.OrderBy(f => Path.GetFileNameWithoutExtension(f).Length).Take(1).ToList();
        foreach (var file in files)
        {
            if (!AiWords.IsMatch(ReadStart(dir, Path.GetFileName(file))) && !AiWords.IsMatch(readme)) continue;
            var text = Read(dir, Path.GetFileName(file));
            var code = LaunchScript.Code(text, file.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase));
            var folder = Visible(Path.GetFileName(dir));
            var plain = Visible(Path.GetFileNameWithoutExtension(file));
            var name = shared
                ? Regex.Replace(plain, @"^(start|launch|run)[-_ ]*", "", I) is { Length: > 0 } rest ? rest : plain
                : Title(Regex.Match(readme, @"(?m)^#[ \t]+(.*)$").Groups[1].Value) is { Length: > 0 } title ? title : folder;
            static string Letters(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();
            var tool = new Tool
            {
                Id = Regex.Replace((shared ? name : folder).ToLowerInvariant(), "[^a-z0-9]+", "-"),
                Name = name, Path = file, WorkDir = dir, Found = shared ? file : dir, Port = FindPort(code) ?? FindPort(text) ?? FindPort(readme) ?? 0,
                // The name comes from a README, which can say anything. The folder shows what it really is.
                Description = (Regex.IsMatch(code, @"llama-server|\bvllm\b", I) ? "Local model server" : "Local app") + (shared || Letters(name) == Letters(folder) ? "" : " in " + folder),
                Owner = shared ? @"(?<![\w.-])" + Regex.Escape(Path.GetFileName(file)) : Inside(dir),
                Programs = ExeName.Matches(code).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(e => !Regex.IsMatch(e, @"^(python|pythonw|node|cmd|powershell|pwsh|wsl)\.exe$", I)).ToList(),
                LanNote = "No network option found",
            };
            var vllm = LaunchScript.VllmFile(code) != null;
            tool.ApiOnly = vllm;
            var stop = Path.Combine(dir, Regex.Replace(Path.GetFileName(file), "^(start|launch|run)", "Stop", I));
            if (!stop.Equals(file, StringComparison.OrdinalIgnoreCase) && LocalFile(dir, Path.GetFileName(stop))) tool.StopScript = stop;
            var lanScript = Path.GetFileNameWithoutExtension(file) + "-lan" + Path.GetExtension(file);
            if (LaunchScript.NamesAddress(code) || vllm) tool.Lan = LanMode.Script;
            else if (code.Contains("%*") && LaunchScript.NamesAddress(LaunchScript.Code(Read(dir, lanScript), false))) { tool.Lan = LanMode.Args; tool.LanArgs = "--host {host}"; }
            if (LaunchScript.NamesPort(code) || vllm) tool.Ports = PortMode.Script;
            // Scripts that take a network address this way take a port too.
            else if (tool.Lan == LanMode.Args && tool.Port > 0) { tool.Ports = PortMode.Args; tool.PortArgs = "--port {port}"; }
            yield return tool;
        }
    }

    /// <summary>A heading from a README as a name, without markup.</summary>
    public static string Title(string heading)
    {
        var s = heading[..Math.Min(heading.Length, 400)];
        s = Regex.Replace(s, @"<[^>]*>|!\[[^\]]*\]\([^)]*\)|\*\*|`", "");
        s = Regex.Replace(s, @"\[([^\]]*)\]\([^)]*\)", "$1");
        return Visible(Regex.Replace(s, @"\s#+\s*$", ""));
    }

    /// <summary>A name without characters that are invisible or change the direction of the text, and not endless.</summary>
    static string Visible(string name)
    {
        var s = string.Concat(name.EnumerateRunes().Where(r => Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned)));
        s = Regex.Replace(s, @"\s+", " ").Trim();
        var info = new StringInfo(s);
        return info.LengthInTextElements > 60 ? info.SubstringByTextElements(0, 59).TrimEnd() + "\u2026" : s;
    }

    /// <summary>The port a pattern found. Null when it found none, or a number that cannot be a port.</summary>
    static int? ValidPort(Match m) => m.Success && int.TryParse(m.Groups[1].Value, out int port) && port is > 0 and < 65536 ? port : null;

    static int? FindPort(string text)
    {
        foreach (var p in new[] { @"\$Port\s*=\s*(\d{2,5})(?!\d)", @"--port['"" ,=]+(\d{2,5})(?!\d)", @"https?://(?:127\.0\.0\.1|localhost|0\.0\.0\.0):(\d{2,5})(?!\d)" })
            if (ValidPort(Regex.Match(text, p, I)) is { } port) return port;
        return null;
    }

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
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    static string ReadStart(string folder, string path)
    {
        if (!LocalFile(folder, path)) return "";
        using var r = new StreamReader(Path.Combine(folder, path), Encoding.UTF8);
        var buf = new char[8192];
        return new string(buf, 0, r.ReadBlock(buf));
    }

    static readonly SecurityIdentifier Me = CurrentUser();
    static SecurityIdentifier CurrentUser() { using var id = WindowsIdentity.GetCurrent(); return id.User!; }

    /// <summary>Everyone else who has ever signed in to this PC.</summary>
    static List<string> Others()
    {
        using var all = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        return (all?.GetSubKeyNames() ?? []).Where(sid =>
        {
            if (!IsPerson(sid) || sid == Me.Value) return false;
            using var k = all!.OpenSubKey(sid);
            return k?.GetValue("ProfileImagePath") is string folder && Directory.Exists(folder);
        }).ToList();
    }
    /// <summary>A local, domain or Microsoft Entra account, not one that belongs to Windows.</summary>
    static bool IsPerson(string sid) => sid.StartsWith("S-1-5-21-") || sid.StartsWith("S-1-12-1-");

    /// <summary>
    /// Why the user should think twice before the first start of a tool. Null when there is no reason, or when Windows asks
    /// by itself.
    /// </summary>
    public static string? Doubt(Tool t)
    {
        if (!Path.IsPathFullyQualified(t.Path)) return null; // a Start menu entry
        if (Others().Count > 0 && OthersCanChange(t))
            return $"Other users of this PC can change its files, which are in {Path.GetDirectoryName(t.Path)}. Moving it to your own user folder prevents that.";
        bool windowsAsks = t.Kind == Kind.App && !t.Path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
        return !windowsAsks && Downloaded(t.Path) ? $"Windows marked {Path.GetFileName(t.Path)} as downloaded from the internet, and would normally warn before it runs." : null;
    }

    public static bool Downloaded(string file)
    {
        try { return Regex.IsMatch(File.ReadAllText(file + ":Zone.Identifier"), @"(?m)^ZoneId=[34]"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Whether other users can change the file that starts a tool, or add files next to it. Windows allows that by default
    /// for folders directly on C:\, whoever made them. False when the permissions cannot be read.
    /// </summary>
    public static bool OthersCanChange(Tool t)
    {
        const int write = 0x2 | 0x4 | 0x40 | 0x10000 | 0x40000 | 0x80000 | 0x10000000 | 0x40000000; // add, delete, change permissions or owner
        // Everyone, anyone signed in, the Users and Guests groups, or another person. 500 and 512 are administrators.
        static bool Other(string who) => who is "S-1-1-0" or "S-1-5-4" or "S-1-5-11" or "S-1-5-32-545" or "S-1-5-32-546"
            || IsPerson(who) && who != Me.Value && !who.EndsWith("-500") && !who.EndsWith("-512");
        static bool Open(FileSystemSecurity s) => s.GetOwner(typeof(SecurityIdentifier)) is { } owner && Other(owner.Value) // an owner can always get access
            || s.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(r => r.AccessControlType == AccessControlType.Allow
                && (r.PropagationFlags & PropagationFlags.InheritOnly) == 0 && ((int)r.FileSystemRights & write) != 0 && Other(r.IdentityReference.Value));
        const AccessControlSections parts = AccessControlSections.Access | AccessControlSections.Owner;
        try
        {
            return Open(new FileInfo(t.Path).GetAccessControl(parts)) || Open(new DirectoryInfo(Path.GetDirectoryName(t.Path)!).GetAccessControl(parts));
        }
        catch (SystemException) { return false; } // such as a drive that has no permissions
    }

    static IEnumerable<string> ScriptFiles(string dir) =>
        // Scripts that link to another computer are left out of the search anyway, and must not be opened here.
        Directory.GetFiles(dir).Where(f => Regex.IsMatch(f, @"\.(bat|cmd|ps1)$", I) && LocalFile(dir, Path.GetFileName(f)));

    /// <summary>
    /// Whether someone else who uses this PC made a folder or a script in it. For folders outside C:\ and the user's own,
    /// such as Documents on a second drive, where files may well have come from another PC.
    /// </summary>
    static bool Theirs(string dir, List<string> others)
    {
        bool Made(FileSystemSecurity s) => s.GetOwner(typeof(SecurityIdentifier)) is { } o && others.Contains(o.Value);
        try
        {
            return Made(new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Owner)) ||
                ScriptFiles(dir).Any(f => Made(new FileInfo(f).GetAccessControl(AccessControlSections.Owner)));
        }
        catch (SystemException) { return false; }
    }

    /// <summary>
    /// Whether a folder and the scripts in it belong to this user, Windows or an administrator. Every user of a PC can add
    /// folders to C:\ and files to most folders there, and Start would run their scripts as this user.
    /// </summary>
    static bool Ours(string dir)
    {
        static bool Trusted(FileSystemSecurity s) => s.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier o &&
            (o == Me || o.IsWellKnown(WellKnownSidType.LocalSystemSid) || o.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
        try
        {
            return Trusted(new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Owner)) &&
                ScriptFiles(dir).All(f => Trusted(new FileInfo(f).GetAccessControl(AccessControlSections.Owner)));
        }
        catch (SystemException) { return false; }
    }

    /// <summary>Documents, its subfolders and their GitHub projects, plus top-level folders on C: and in the profile.</summary>
    static List<string> SearchFolders(Config config)
    {
        var list = new List<string>();
        static IEnumerable<string> Sub(string d)
        {
            try { return Directory.Exists(d) ? Directory.GetDirectories(d).Where(x => (File.GetAttributes(x) & (FileAttributes.System | FileAttributes.ReparsePoint)) == 0) : []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }
        if (Docs != "") // Windows gives no path when the folder is missing
        {
            list.Add(Docs);
            list.AddRange(Sub(Docs));
            list.AddRange(Sub(Path.Combine(Docs, "GitHub")));
        }
        list.AddRange(Sub(Home).Where(d => !Path.GetFileName(d).StartsWith('.')));
        foreach (var d in Sub(@"C:\").Where(d => !Regex.IsMatch(Path.GetFileName(d), @"^(Windows|Users|Program.*|\$.*|PerfLogs|Recovery|inetpub)$", I)))
        {
            if (Ours(d)) list.Add(d);
            if (Regex.IsMatch(Path.GetFileName(d), "tavern|comfy|^AI$|pinokio$", I)) list.AddRange(Sub(d).Where(Ours));
        }
        foreach (var d in config.Folders) { list.Add(d); list.AddRange(Sub(d)); }
        var others = Others();
        return list.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(d => !Path.GetFileName(d).Equals("N1XLAUNCH", StringComparison.OrdinalIgnoreCase))
            .Where(d => others.Count == 0 || d.StartsWith(Home + "\\", StringComparison.OrdinalIgnoreCase) || !Theirs(d, others)).ToList();
    }

    // ---- Start menu ----

    record StartApp(string Name, string Id, string Target) { public string Parsing => @"shell:AppsFolder\" + Id; }

    static List<StartApp> StartApps()
    {
        var list = new List<StartApp>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
                list.Add(new((string)item.Name, (string)item.Path, item.ExtendedProperty("System.Link.TargetParsingPath") as string ?? ""));
        }
        catch (Exception) { } // keep the ones found so far
        return list;
    }

    static Tool App(StartApp a, string about)
    {
        // Packaged apps: Name_publisher!App lives in WindowsApps\Name_version_arch__publisher.
        var pkg = Regex.Match(a.Id, @"^(.+)_([a-z0-9]{13})!", I);
        var match = pkg.Success ? $@"\\WindowsApps\\{Regex.Escape(pkg.Groups[1].Value)}_[^\\]*_{pkg.Groups[2].Value}\\"
            : a.Target != "" ? "^" + Regex.Escape(a.Target) + @"\n" : "";
        return new()
        {
            Id = Regex.Replace(a.Name.ToLowerInvariant(), "[^a-z0-9]+", "-"), Name = a.Name, Description = about, Kind = Kind.App,
            Path = a.Parsing, Icon = a.Parsing, Target = a.Target, Process = match, LanNote = "Managed inside the app",
        };
    }

    static string? OnPath(string cmd) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Append(Path.Combine(Home, @".local\bin"))
            .SelectMany(d => new[] { ".exe", ".cmd" }.Select(x => Path.Combine(d.Trim('"'), cmd + x))).FirstOrDefault(f => Path.IsPathFullyQualified(f) && File.Exists(f));

    public static int? YamlPort(string file) =>
        ValidPort(Regex.Match(Read(Path.GetDirectoryName(file)!, Path.GetFileName(file)), @"(?m)^port:\s*(\d+)"));
}
