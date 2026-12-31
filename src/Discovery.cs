using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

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
    static readonly Regex AiWords = new(@"llama[-.]?(server|cpp)|\bvllm\b|\bollama\b|comfyui|\bLLMs?\b|language model|stable.?diffusion|" +
        @"text-generation|gradio|transformers|openai[- ]compatible|\bcuda\b|\bpaperclip\b", LaunchScript.Safe);
    static readonly Regex ExeName = new(@"[\w.-]+\.exe", LaunchScript.Safe);

    public static List<Tool> Scan(Config config)
    {
        var tools = new List<Tool>();
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // folders already covered
        void Add(Tool? t)
        {
            if (t == null) return;
            bool samePath = !t.Custom && tools.Any(x => x.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase));
            // A folder that has the id of an app does not replace it; TellApart gives it another one.
            bool sameId = t.Found == "" && tools.Any(x => x.Id == t.Id && x.Found == "");
            if (!samePath && !sameId) tools.Add(t);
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
                Add(new()
                {
                    Id = cmd + "-cli", Name = name, Description = about, Kind = Kind.Terminal,
                    Path = exe, WorkDir = Home, Icon = exe, LanNote = "Runs in a terminal",
                });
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
            bool madeForAnother = config.Tools.TryGetValue(t.Id, out var o) && o.Found is { } place
                && !place.Equals(t.Found, StringComparison.OrdinalIgnoreCase) && Path.Exists(place);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(t.Found.ToLowerInvariant()));
            var own = t.Id + "-" + Convert.ToHexStringLower(hash)[..8];
            if (taken.Contains(t.Id) || madeForAnother || config.Tools.ContainsKey(own)) t.Id = own;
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
    public static string Inside(string folder) =>
        Regex.Escape(folder.TrimEnd('\\')).Replace(@"\\", @"[\\/]") + @"(?:[\\/""']|\s*$|\s+(?:--?\w|/\w|""))";

    // ---- Tools that need specific handling ----

    static Tool? ComfyUi(string dir, HashSet<string> claimed)
    {
        if (!Files.LocalFile(dir, @"ComfyUI\main.py")) return null;
        var bat = new[] { "launch.bat", "run_nvidia_gpu.bat" }.FirstOrDefault(f => Files.Read(dir, f) != "");
        if (bat == null) return null;
        claimed.Add(dir); claimed.Add(Path.Combine(dir, "ComfyUI"));
        return new()
        {
            Id = "comfyui", Known = "comfyui", Name = "ComfyUI", Description = "Image and video generation",
            Path = Path.Combine(dir, bat), WorkDir = dir, Found = dir, Owner = "ComfyUI",
            Port = FindPort(LaunchScript.Code(Files.Read(dir, bat), false)) ?? 8188,
            Lan = LanMode.Script, Ports = PortMode.Script,
        };
    }

    static Tool? Ollama()
    {
        var exe = Path.Combine(Local, @"Programs\Ollama\ollama app.exe");
        if (!File.Exists(exe)) return null;
        var shares = ToolSettings.OllamaShares();
        bool canSwitch = shares != null;
        // Ollama follows this Windows variable whenever its own network setting is off, so then the switch could not keep it local.
        var (shared, port) = ToolSettings.OllamaHost(Environment.GetEnvironmentVariable("OLLAMA_HOST"));
        bool variable = shared || port != 11434;
        var folder = Path.GetDirectoryName(exe)!;
        return new()
        {
            Id = "ollama", Known = "ollama", Name = "Ollama", Description = "Local model server", ApiOnly = true,
            Path = exe, WorkDir = folder, Owner = @"\\Ollama\\", Process = @"\\ollama app\.exe|\\ollama\.exe""?\s+serve",
            Icon = new[] { "app.ico", "ollama.exe" }.Select(f => Path.Combine(folder, f)).FirstOrDefault(File.Exists) ?? exe,
            Port = shares == true ? 11434 : port,
            Lan = canSwitch && !variable ? LanMode.Ollama : LanMode.None,
            LanNote = variable ? "Set by OLLAMA_HOST" : canSwitch ? "" : "Set in Ollama's settings",
        };
    }

    static Tool? SillyTavern(string dir, HashSet<string> claimed, List<StartApp> apps)
    {
        if (!Files.LocalFile(dir, "server.js") || !Files.LocalFile(dir, "Start.bat") || !Files.LocalFile(dir, @"default\config.yaml")) return null;
        claimed.Add(dir);
        return new()
        {
            Id = "sillytavern", Known = "sillytavern", Name = "SillyTavern", Description = "Character chat",
            Path = Path.Combine(dir, "Start.bat"), Args = "--browserLaunchEnabled false", WorkDir = dir, Found = dir, Owner = Inside(dir),
            Port = ToolSettings.YamlPort(Path.Combine(dir, "config.yaml")) ?? 8000,
            Lan = LanMode.Args, LanArgs = "--listen {lan}", Ports = PortMode.Args, PortArgs = "--port {port}",
            Icon = apps.FirstOrDefault(a => a.Name == "SillyTavern")?.Parsing ?? "",
        };
    }

    static Tool? Vllm(List<StartApp> apps)
    {
        var app = apps.FirstOrDefault(a => a.Name == "vLLM Monitor");
        if (app == null) return null;
        var profiles = ToolSettings.VllmProfiles().ToList();
        return new()
        {
            Id = "vllm", Known = "vllm", Name = "vLLM", Description = "Pick a model in vLLM Monitor", OpensManager = true,
            Path = app.Parsing, Icon = app.Parsing, Owner = "vLLM for RTX Spark",
            Port = profiles.Select(ToolSettings.YamlPort).FirstOrDefault(p => p != null) ?? 8000,
            Lan = profiles.Count > 0 ? LanMode.VllmYaml : LanMode.None, LanNote = "Set in the vLLM profile",
            Ports = profiles.Any(p => ToolSettings.YamlPort(p) != null) ? PortMode.VllmYaml : PortMode.None,
        };
    }

    static Tool? Unsloth()
    {
        var exe = Path.Combine(Home, @".unsloth\studio\bin\unsloth.exe");
        if (!File.Exists(exe)) return null;
        var app = Path.Combine(Local, @"Unsloth Studio (Desktop)\unsloth-studio.exe");
        return new()
        {
            Id = "unsloth", Known = "unsloth", Name = "Unsloth Studio", Description = "Train and run models",
            Path = exe, Args = "studio -p 8888 --no-cloudflare", WorkDir = Home, Owner = "unsloth",
            Port = 8888, Lan = LanMode.Args, LanArgs = "-H {host}", Ports = PortMode.Args, PortArgs = "-p {port}",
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
            Id = "paperclip", Known = "paperclip", Name = "Paperclip", Description = "AI company, runs in Linux",
            Path = start, Args = "-NoBrowser", WorkDir = Docs, Owner = "wslrelay|wslhost", StopScript = File.Exists(stop) ? stop : "",
            Port = 3100, LanNote = "Set up for this PC only",
        };
    }

    // ---- Launch scripts in the user's own folders ----

    static IEnumerable<Tool> Scripts(string dir)
    {
        bool shared = dir.Equals(Docs, StringComparison.OrdinalIgnoreCase); // many unrelated scripts live here
        var files = Directory.GetFiles(dir).Where(f => ScriptName.IsMatch(Path.GetFileName(f)) && Files.LocalFile(dir, Path.GetFileName(f)))
            .Order().ToList();
        if (files.Count == 0) yield break;
        var readme = shared ? "" : Files.ReadStart(dir, "README.md");
        if (!shared) files = files.OrderBy(f => Path.GetFileNameWithoutExtension(f).Length).Take(1).ToList();
        foreach (var file in files)
            if (AiWords.IsMatch(Files.ReadStart(dir, Path.GetFileName(file))) || AiWords.IsMatch(readme))
                yield return ScriptTool(dir, file, readme, shared);
    }

    /// <summary>The tool that a launch script starts. In a shared folder the script stands for the tool, elsewhere its folder does.</summary>
    static Tool ScriptTool(string dir, string file, string readme, bool shared)
    {
        var text = Files.Read(dir, Path.GetFileName(file));
        var code = LaunchScript.Code(text, LaunchScript.IsPowerShell(file));
        var folder = Visible(Path.GetFileName(dir));
        var name = shared ? ScriptTitle(file) : ReadmeTitle(readme) is { Length: > 0 } title ? title : folder;
        var tool = new Tool
        {
            Id = Regex.Replace((shared ? name : folder).ToLowerInvariant(), "[^a-z0-9]+", "-"),
            Name = name, Path = file, WorkDir = dir, Found = shared ? file : dir,
            Port = FindPort(code) ?? FindPort(text) ?? FindPort(readme) ?? 0,
            Description = Regex.IsMatch(code, @"llama-server|\bvllm\b", I) ? "Local model server" : "Local app",
            Owner = shared ? @"(?<![\w.-])" + Regex.Escape(Path.GetFileName(file)) : Inside(dir),
            Programs = ExeName.Matches(code).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(e => !Regex.IsMatch(e, @"^(python|pythonw|node|cmd|powershell|pwsh|wsl)\.exe$", I)).ToList(),
            LanNote = "No network option found",
        };
        // The name comes from a README, which can say anything. The folder shows what it really is.
        if (!shared && Letters(name) != Letters(folder)) tool.Description += " in " + folder;

        var stop = Path.Combine(dir, Regex.Replace(Path.GetFileName(file), "^(start|launch|run)", "Stop", I));
        if (!stop.Equals(file, StringComparison.OrdinalIgnoreCase) && Files.LocalFile(dir, Path.GetFileName(stop))) tool.StopScript = stop;

        bool vllm = LaunchScript.VllmFile(code) != null;
        tool.ApiOnly = vllm;
        if (LaunchScript.NamesAddress(code) || vllm) tool.Lan = LanMode.Script;
        else if (code.Contains("%*") && LanScriptNamesAddress(dir, file))
        {
            tool.Lan = LanMode.Args;
            tool.LanArgs = "--host {host}";
        }
        if (LaunchScript.NamesPort(code) || vllm) tool.Ports = PortMode.Script;
        else if (tool.Lan == LanMode.Args && tool.Port > 0) // scripts that take a network address this way take a port too
        {
            tool.Ports = PortMode.Args;
            tool.PortArgs = "--port {port}";
        }
        return tool;
    }

    /// <summary>Whether a second script, such as start-lan.bat for start.bat, passes an address to the first.</summary>
    static bool LanScriptNamesAddress(string dir, string file)
    {
        var lanScript = Path.GetFileNameWithoutExtension(file) + "-lan" + Path.GetExtension(file);
        return LaunchScript.NamesAddress(LaunchScript.Code(Files.Read(dir, lanScript), false));
    }

    static string Letters(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>"start-my-tool.bat" is called my-tool.</summary>
    static string ScriptTitle(string file)
    {
        var plain = Visible(Path.GetFileNameWithoutExtension(file));
        return Regex.Replace(plain, @"^(start|launch|run)[-_ ]*", "", I) is { Length: > 0 } rest ? rest : plain;
    }

    static string ReadmeTitle(string readme) => Title(Regex.Match(readme, @"(?m)^#[ \t]+(.*)$").Groups[1].Value);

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
        static bool Seen(Rune r) => Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned);
        var s = string.Concat(name.EnumerateRunes().Where(Seen));
        s = Regex.Replace(s, @"\s+", " ").Trim();
        var info = new StringInfo(s);
        return info.LengthInTextElements > 60 ? info.SubstringByTextElements(0, 59).TrimEnd() + "\u2026" : s;
    }

    static readonly string[] PortPatterns =
    [
        @"\$Port\s*=\s*(\d{2,5})(?!\d)",
        @"--port['"" ,=]+(\d{2,5})(?!\d)",
        @"https?://(?:127\.0\.0\.1|localhost|0\.0\.0\.0):(\d{2,5})(?!\d)",
    ];

    /// <summary>The port in a script or README, by the pattern that says it most clearly.</summary>
    static int? FindPort(string text)
    {
        foreach (var p in PortPatterns)
            if (Tool.ParsePort(Regex.Match(text, p, I).Groups[1].Value) is { } port) return port;
        return null;
    }

    /// <summary>Documents, its subfolders and their GitHub projects, plus top-level folders on C: and in the profile.</summary>
    static List<string> SearchFolders(Config config)
    {
        var list = new List<string>();
        static bool Ordinary(string d) => (File.GetAttributes(d) & (FileAttributes.System | FileAttributes.ReparsePoint)) == 0;
        static IEnumerable<string> Sub(string d)
        {
            try { return Directory.Exists(d) ? Directory.GetDirectories(d).Where(Ordinary) : []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }
        if (Docs != "") // Windows gives no path when the folder is missing
        {
            list.Add(Docs);
            list.AddRange(Sub(Docs));
            list.AddRange(Sub(Path.Combine(Docs, "GitHub")));
        }
        list.AddRange(Sub(Home).Where(d => !Path.GetFileName(d).StartsWith('.')));
        foreach (var d in Sub(@"C:\"))
        {
            if (Regex.IsMatch(Path.GetFileName(d), @"^(Windows|Users|Program.*|\$.*|PerfLogs|Recovery|inetpub)$", I)) continue;
            if (Trust.Ours(d)) list.Add(d);
            if (Regex.IsMatch(Path.GetFileName(d), "tavern|comfy|^AI$|pinokio$", I)) list.AddRange(Sub(d).Where(Trust.Ours));
        }
        foreach (var d in config.Folders) { list.Add(d); list.AddRange(Sub(d)); }
        var others = Trust.Others();
        bool Safe(string d) => others.Count == 0 || d.StartsWith(Home + "\\", StringComparison.OrdinalIgnoreCase) || !Trust.Theirs(d, others);
        return list.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(d => !Path.GetFileName(d).Equals("N1XLAUNCH", StringComparison.OrdinalIgnoreCase))
            .Where(Safe).ToList();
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
        var match = "";
        if (pkg.Success) match = $@"\\WindowsApps\\{Regex.Escape(pkg.Groups[1].Value)}_[^\\]*_{pkg.Groups[2].Value}\\";
        else if (a.Target != "") match = "^" + Regex.Escape(a.Target) + @"\n";
        return new()
        {
            Id = Regex.Replace(a.Name.ToLowerInvariant(), "[^a-z0-9]+", "-"), Name = a.Name, Description = about, Kind = Kind.App,
            Path = a.Parsing, Icon = a.Parsing, Target = a.Target, Process = match, LanNote = "Managed inside the app",
        };
    }

    /// <summary>The program that a command runs, or null when it is not installed.</summary>
    static string? OnPath(string cmd)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var folders = path.Split(';', StringSplitOptions.RemoveEmptyEntries).Append(Path.Combine(Home, @".local\bin"));
        return folders.SelectMany(d => new[] { ".exe", ".cmd" }.Select(x => Path.Combine(d.Trim('"'), cmd + x)))
            .FirstOrDefault(f => Path.IsPathFullyQualified(f) && File.Exists(f));
    }
}
