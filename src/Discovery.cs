using System.IO;
using System.Security.AccessControl;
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
    static readonly Regex AiWords = new(@"llama[-.]?(server|cpp)|\bvllm\b|\bollama\b|comfyui|\bLLMs?\b|language model|stable.?diffusion|text-generation|gradio|transformers|openai[- ]compatible|\bcuda\b|\bpaperclip\b", I);
    public static readonly Regex HostArg = new(@"(--(?:host|listen)['""]?\s*[,= ]\s*['""]?)((?:0\.0\.0\.0|127\.0\.0\.1|localhost)\b(?:,[\w.:]+)*)", I);
    /// <summary>The same options with any address or none: name, quote, separator, address. Only for programs known to use them this way.</summary>
    public static readonly Regex AnyHostArg = new(@"(--(?:host|listen))(?![\w-])(['""]?)(?:(\s*[,=]\s*|[ \t]+)(?!%\*|[$@]args\b)" +
        @"(""(?!-)[^""]*""|'(?!-)[^']*'|[^\s'""\-,=;&|<>()^`#](?:[^\s'"";&|<>()^`]*[^\s'"";&|<>()^`,])?)|=(?=\s|$))?", I);
    public static readonly Regex VllmConfig = new(@"(\bserve\b.*--config\s+(""[^""]+""|\S+))", I);
    public static readonly Regex PortText = new(@"(\$Port\s*=\s*|--port['""]?\s*[,= ]\s*['""]?)(\d{2,5})\b", I);
    public static readonly Regex ComfyMain = new(@"(ComfyUI\\main\.py)", I);
    public static readonly Regex MainPy = new(@"\bmain\.py\b", I);

    public static List<Tool> Scan(Config config)
    {
        var tools = new List<Tool>();
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // folders already covered
        void Add(Tool? t) { if (t != null && tools.All(x => x.Id != t.Id)) tools.Add(t); }
        void Try(Action a) { try { a(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { } }

        var apps = StartApps();
        var folders = SearchFolders(config);

        Try(() => Add(ComfyUi(folders, claimed)));
        Try(() => Add(Ollama()));
        Try(() => Add(SillyTavern(folders, claimed, apps)));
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
        return tools;
    }

    // ---- Tools that need specific handling ----

    static Tool? ComfyUi(List<string> folders, HashSet<string> claimed)
    {
        foreach (var dir in folders)
        {
            if (!LocalFile(dir, @"ComfyUI\main.py")) continue;
            var bat = new[] { "launch.bat", "run_nvidia_gpu.bat" }.Where(f => LocalFile(dir, f)).Select(f => Path.Combine(dir, f)).FirstOrDefault();
            if (bat == null) continue;
            claimed.Add(dir); claimed.Add(Path.Combine(dir, "ComfyUI"));
            var port = Regex.Match(File.ReadAllText(bat), @"--port[ =](\d+)");
            return new()
            {
                Id = "comfyui", Name = "ComfyUI", Description = "Image and video generation", Path = bat, WorkDir = dir,
                Port = ValidPort(port) ?? 8188, Owner = "ComfyUI", Lan = LanMode.Script, Ports = PortMode.Script,
            };
        }
        return null;
    }

    static Tool? Ollama()
    {
        var exe = Path.Combine(Local, @"Programs\Ollama\ollama app.exe");
        if (!File.Exists(exe)) return null;
        bool canSwitch = false;
        try { Native.Sql(OllamaDb, "select expose from settings"); canSwitch = File.Exists(OllamaDb); } catch (InvalidOperationException) { }
        return new()
        {
            Id = "ollama", Name = "Ollama", Description = "Local model server", Path = exe, WorkDir = Path.GetDirectoryName(exe)!,
            Port = 11434, Owner = @"\\Ollama\\", Process = @"\\ollama app\.exe|\\ollama\.exe""?\s+serve", ApiOnly = true,
            Icon = new[] { "app.ico", "ollama.exe" }.Select(f => Path.Combine(Path.GetDirectoryName(exe)!, f)).FirstOrDefault(File.Exists) ?? exe,
            Lan = canSwitch ? LanMode.Ollama : LanMode.None, LanNote = canSwitch ? "" : "Set in Ollama's settings",
        };
    }
    public static string OllamaDb => Path.Combine(Local, @"Ollama\db.sqlite");

    static Tool? SillyTavern(List<string> folders, HashSet<string> claimed, List<StartApp> apps)
    {
        foreach (var dir in folders)
        {
            if (!LocalFile(dir, "server.js") || !LocalFile(dir, "Start.bat") ||
                !LocalFile(dir, @"default\config.yaml")) continue;
            claimed.Add(dir);
            return new()
            {
                Id = "sillytavern", Name = "SillyTavern", Description = "Character chat", Path = Path.Combine(dir, "Start.bat"),
                Args = "--browserLaunchEnabled false", WorkDir = dir, Port = YamlPort(Path.Combine(dir, "config.yaml")) ?? 8000,
                Owner = Regex.Escape(dir), Lan = LanMode.Args, LanArgs = "--listen {lan}", Ports = PortMode.Args, PortArgs = "--port {port}",
                Icon = apps.FirstOrDefault(a => a.Name == "SillyTavern")?.Parsing ?? "",
            };
        }
        return null;
    }

    static Tool? Vllm(List<StartApp> apps)
    {
        var app = apps.FirstOrDefault(a => a.Name == "vLLM Monitor");
        if (app == null) return null;
        var profiles = VllmProfiles().ToList();
        return new()
        {
            Id = "vllm", Name = "vLLM", Description = "Pick a model in vLLM Monitor", Path = app.Parsing, Icon = app.Parsing, OpensManager = true,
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
            Id = "unsloth", Name = "Unsloth Studio", Description = "Train and run models", Path = exe, WorkDir = Home,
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
            Id = "paperclip", Name = "Paperclip", Description = "AI company, runs in Linux", Path = start, Args = "-NoBrowser", WorkDir = Docs,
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
        var readme = shared ? "" : ReadStart(Path.Combine(dir, "README.md"));
        if (!shared) files = files.OrderBy(f => Path.GetFileNameWithoutExtension(f).Length).Take(1).ToList();
        foreach (var file in files)
        {
            var text = ReadStart(file);
            if (!AiWords.IsMatch(text) && !AiWords.IsMatch(readme)) continue;
            var code = string.Join("\n", text.Split('\n').Where(l => !IsComment(l)));
            var name = shared
                ? Regex.Replace(Path.GetFileNameWithoutExtension(file), @"^(start|launch|run)[-_ ]*", "", I)
                : Regex.Match(readme, @"(?m)^#\s+(.+?)\s*$") is { Success: true } h ? h.Groups[1].Value : Path.GetFileName(dir);
            var exes = Regex.Matches(code, @"([\w.-]+\.exe)", I).Select(m => m.Value)
                .Where(e => !Regex.IsMatch(e, @"^(python|pythonw|node|cmd|powershell|pwsh|wsl)\.exe$", I)).Select(Regex.Escape);
            var tool = new Tool
            {
                Id = Regex.Replace((shared ? name : Path.GetFileName(dir)).ToLowerInvariant(), "[^a-z0-9]+", "-"),
                Name = name, Path = file, WorkDir = dir, Port = FindPort(code) ?? FindPort(text) ?? FindPort(readme) ?? 0,
                Description = Regex.IsMatch(code, @"llama-server|\bvllm\b", I) ? "Local model server" : "Local app",
                Owner = string.Join("|", exes.Prepend(Regex.Escape(shared ? Path.GetFileName(file) : dir)).Distinct()),
                ApiOnly = VllmConfig.IsMatch(code), LanNote = "No network option found",
            };
            var stop = Path.Combine(dir, Regex.Replace(Path.GetFileName(file), "^(start|launch|run)", "Stop", I));
            if (!stop.Equals(file, StringComparison.OrdinalIgnoreCase) && LocalFile(dir, Path.GetFileName(stop))) tool.StopScript = stop;
            var lanScript = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + "-lan" + Path.GetExtension(file));
            if (HostArg.IsMatch(code) || VllmConfig.IsMatch(code)) tool.Lan = LanMode.Script;
            else if (code.Contains("%*") && HostArg.IsMatch(ReadStart(lanScript))) { tool.Lan = LanMode.Args; tool.LanArgs = "--host {host}"; }
            if (PortText.IsMatch(code) || VllmConfig.IsMatch(code)) tool.Ports = PortMode.Script;
            // Scripts that take a network address this way take a port too.
            else if (tool.Lan == LanMode.Args && tool.Port > 0) { tool.Ports = PortMode.Args; tool.PortArgs = "--port {port}"; }
            yield return tool;
        }
    }

    public static bool IsComment(string line) => Regex.IsMatch(line, @"^\s*(#|::|@?rem\b)", I);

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

    static string ReadStart(string file)
    {
        if (!LocalFile(Path.GetDirectoryName(file)!, Path.GetFileName(file))) return "";
        using var r = new StreamReader(file, Encoding.UTF8);
        var buf = new char[8192];
        return new string(buf, 0, r.ReadBlock(buf));
    }

    static readonly SecurityIdentifier Me = CurrentUser();
    static SecurityIdentifier CurrentUser() { using var id = WindowsIdentity.GetCurrent(); return id.User!; }

    /// <summary>Whether anyone else has ever signed in to this PC.</summary>
    public static bool OtherUsers()
    {
        using var all = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        return (all?.GetSubKeyNames() ?? []).Any(sid =>
        {
            if (!IsPerson(sid) || sid == Me.Value) return false;
            using var k = all!.OpenSubKey(sid);
            return k?.GetValue("ProfileImagePath") is string folder && Directory.Exists(folder);
        });
    }
    /// <summary>A local, domain or Microsoft Entra account, not one that belongs to Windows.</summary>
    static bool IsPerson(string sid) => sid.StartsWith("S-1-5-21-") || sid.StartsWith("S-1-12-1-");

    /// <summary>
    /// Whether other users can change the file that starts a tool, or add files next to it. Windows allows that by default
    /// for folders directly on C:\, whoever made them. False when the permissions cannot be read.
    /// </summary>
    public static bool OthersCanChange(Tool t)
    {
        const int write = 0x2 | 0x4 | 0x40 | 0x10000 | 0x40000 | 0x80000 | 0x10000000 | 0x40000000; // add, delete, change permissions or owner
        static bool Open(FileSystemSecurity s) => s.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(r =>
            r.AccessControlType == AccessControlType.Allow && (r.PropagationFlags & PropagationFlags.InheritOnly) == 0 && ((int)r.FileSystemRights & write) != 0
            // Everyone, anyone signed in, the Users and Guests groups, or another person. 500 and 512 are administrators.
            && r.IdentityReference.Value is var who && (who is "S-1-1-0" or "S-1-5-4" or "S-1-5-11" or "S-1-5-32-545" or "S-1-5-32-546"
                || IsPerson(who) && who != Me.Value && !who.EndsWith("-500") && !who.EndsWith("-512")));
        if (t.Kind == Kind.Terminal || !Path.IsPathFullyQualified(t.Path)) return false;
        try
        {
            return Open(new FileInfo(t.Path).GetAccessControl(AccessControlSections.Access))
                || Open(new DirectoryInfo(Path.GetDirectoryName(t.Path)!).GetAccessControl(AccessControlSections.Access));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { return false; }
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
            // Scripts that link to another computer are left out of the search anyway, and must not be opened here.
            return Trusted(new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Owner)) &&
                Directory.GetFiles(dir).Where(f => Regex.IsMatch(f, @"\.(bat|cmd|ps1)$", I) && LocalFile(dir, Path.GetFileName(f)))
                    .All(f => Trusted(new FileInfo(f).GetAccessControl(AccessControlSections.Owner)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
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
        list.Add(Docs);
        list.AddRange(Sub(Docs));
        list.AddRange(Sub(Path.Combine(Docs, "GitHub")));
        list.AddRange(Sub(Home).Where(d => !Path.GetFileName(d).StartsWith('.')));
        foreach (var d in Sub(@"C:\").Where(d => !Regex.IsMatch(Path.GetFileName(d), @"^(Windows|Users|Program.*|\$.*|PerfLogs|Recovery|inetpub)$", I)))
        {
            if (Ours(d)) list.Add(d);
            if (Regex.IsMatch(Path.GetFileName(d), "tavern|comfy|^AI$|pinokio$", I)) list.AddRange(Sub(d).Where(Ours));
        }
        foreach (var d in config.Folders) { list.Add(d); list.AddRange(Sub(d)); }
        return list.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(d => !Path.GetFileName(d).Equals("N1XLAUNCH", StringComparison.OrdinalIgnoreCase)).ToList();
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
        catch (System.Runtime.InteropServices.COMException) { }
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
            .SelectMany(d => new[] { ".exe", ".cmd" }.Select(x => Path.Combine(d.Trim('"'), cmd + x))).FirstOrDefault(File.Exists);

    public static int? YamlPort(string file) =>
        LocalFile(Path.GetDirectoryName(file)!, Path.GetFileName(file)) ? ValidPort(Regex.Match(File.ReadAllText(file), @"(?m)^port:\s*(\d+)")) : null;
}
