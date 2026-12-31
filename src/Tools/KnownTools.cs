using System.IO;
using System.Text.RegularExpressions;

namespace N1XLaunch;

/// <summary>
/// The tools that the launcher knows by name. All that is special about one is here, in the method that finds it, so that the
/// other files do not have to know it.
/// </summary>
static class KnownTools
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    // Desktop AI apps, matched by exact Start menu name.
    public static readonly (string Pattern, string About)[] Apps =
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

    // Command-line agents, matched by the command that starts them.
    public static readonly (string Command, string Name, string About)[] Commands =
    {
        ("claude", "Claude Code", "Coding agent"),
        ("codex", "Codex CLI", "Coding agent"),
        ("gemini", "Gemini CLI", "Coding agent"),
        ("opencode", "OpenCode", "Coding agent"),
        ("aider", "Aider", "Coding agent"),
    };

    /// <summary>
    /// A search for each tool with rules of its own, in the order of their cards. A search that finds its tool in a folder
    /// adds that folder to claimed, so that its launch scripts do not get a card too.
    /// </summary>
    public static IEnumerable<Func<Tool?>> Searches(List<string> folders, List<Discovery.StartApp> apps, HashSet<string> claimed)
    {
        foreach (var dir in folders) yield return () => ComfyUi(dir, claimed);
        yield return Ollama;
        foreach (var dir in folders) yield return () => SillyTavern(dir, claimed, apps);
        yield return () => Vllm(apps);
        yield return Unsloth;
        yield return Paperclip;
    }

    static Tool? ComfyUi(string dir, HashSet<string> claimed)
    {
        if (!Files.LocalFile(dir, @"ComfyUI\main.py")) return null;
        var bat = new[] { "launch.bat", "run_nvidia_gpu.bat" }.FirstOrDefault(f => Files.Read(dir, f) != "");
        if (bat == null) return null;
        claimed.Add(dir); claimed.Add(Path.Combine(dir, "ComfyUI"));
        return new()
        {
            Id = "comfyui", Name = "ComfyUI", Description = "Image and video generation",
            Path = Path.Combine(dir, bat), WorkDir = dir, Found = dir, Owner = "ComfyUI",
            Port = Discovery.FindPort(LaunchScript.Code(Files.Read(dir, bat), false)) ?? 8188,
            Lan = LanMode.Script, Ports = PortMode.Script,
            Rules = new()
            {
                OwnerIsName = true,
                Version = () => Regex.Match(Files.Read(dir, @"ComfyUI\comfyui_version.py"), @"__version__\s*=\s*""([^""]+)""").Groups[1].Value,
            },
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
            Id = "ollama", Name = "Ollama", Description = "Local model server", ApiOnly = true,
            Path = exe, WorkDir = folder, Owner = @"\\Ollama\\", Process = @"\\ollama app\.exe|\\ollama\.exe""?\s+serve",
            Icon = new[] { "app.ico", "ollama.exe" }.Select(f => Path.Combine(folder, f)).FirstOrDefault(File.Exists) ?? exe,
            Port = shares == true ? 11434 : port,
            Lan = canSwitch && !variable ? LanMode.Ollama : LanMode.None,
            LanNote = variable ? "Set by OLLAMA_HOST" : canSwitch ? "" : "Set in Ollama's settings",
        };
    }

    static Tool? SillyTavern(string dir, HashSet<string> claimed, List<Discovery.StartApp> apps)
    {
        if (!Files.LocalFile(dir, "server.js") || !Files.LocalFile(dir, "Start.bat") || !Files.LocalFile(dir, @"default\config.yaml")) return null;
        claimed.Add(dir);
        return new()
        {
            Id = "sillytavern", Name = "SillyTavern", Description = "Character chat",
            Path = Path.Combine(dir, "Start.bat"), Args = "--browserLaunchEnabled false", WorkDir = dir, Found = dir, Owner = Discovery.Inside(dir),
            Port = ToolSettings.YamlPort(Path.Combine(dir, "config.yaml")) ?? 8000,
            Lan = LanMode.Args, LanArgs = "--listen {lan}", Ports = PortMode.Args, PortArgs = "--port {port}",
            Icon = apps.FirstOrDefault(a => a.Name == "SillyTavern")?.Parsing ?? "",
            Rules = new() { Shares = () => Regex.IsMatch(Files.Read(dir, "config.yaml"), @"(?m)^listen:\s*true") },
        };
    }

    static Tool? Vllm(List<Discovery.StartApp> apps)
    {
        var app = apps.FirstOrDefault(a => a.Name == "vLLM Monitor");
        if (app == null) return null;
        var profiles = ToolSettings.VllmProfiles().ToList();
        return new()
        {
            Id = "vllm", Name = "vLLM", Description = "Pick a model in vLLM Monitor", OpensManager = true,
            Path = app.Parsing, Icon = app.Parsing, Owner = "vLLM for RTX Spark",
            Port = profiles.Select(ToolSettings.YamlPort).FirstOrDefault(p => p != null) ?? 8000,
            Lan = profiles.Count > 0 ? LanMode.VllmYaml : LanMode.None, LanNote = "Set in the vLLM profile",
            Ports = profiles.Any(p => ToolSettings.YamlPort(p) != null) ? PortMode.VllmYaml : PortMode.None,
            Rules = new()
            {
                Folder = () => ToolSettings.VllmRoot() ?? "",
                Version = () => Path.GetFileName(ToolSettings.VllmRoot()) ?? "",
            },
        };
    }

    static Tool? Unsloth()
    {
        var exe = Path.Combine(Home, @".unsloth\studio\bin\unsloth.exe");
        if (!File.Exists(exe)) return null;
        var folder = Path.Combine(Home, @".unsloth\studio");
        var app = Path.Combine(Local, @"Unsloth Studio (Desktop)\unsloth-studio.exe");
        return new()
        {
            Id = "unsloth", Name = "Unsloth Studio", Description = "Train and run models",
            Path = exe, Args = "studio -p 8888 --no-cloudflare", WorkDir = Home, Owner = "unsloth",
            Port = 8888, Lan = LanMode.Args, LanArgs = "-H {host}", Ports = PortMode.Args, PortArgs = "-p {port}",
            Icon = File.Exists(app) ? app : exe,
            Rules = new() { Folder = () => folder, Version = () => UnslothVersion(folder) },
        };
    }

    /// <summary>The version of the Python package. Null when it is not there, and then the program's own version is used.</summary>
    static string? UnslothVersion(string folder)
    {
        var packages = Path.Combine(folder, @"unsloth_studio\Lib\site-packages");
        if (!Directory.Exists(packages)) return null;
        return Directory.EnumerateDirectories(packages, "unsloth-*.dist-info")
            .Select(d => Path.GetFileName(d)["unsloth-".Length..^".dist-info".Length]).FirstOrDefault() ?? "";
    }

    static Tool? Paperclip()
    {
        if (Docs == "") return null; // Windows gives no path when the folder is missing
        if (!Files.LocalFile(Docs, "Start-Paperclip.ps1")) return null;
        var start = Path.Combine(Docs, "Start-Paperclip.ps1");
        bool canStop = Files.LocalFile(Docs, "Stop-Paperclip.ps1");
        return new()
        {
            Id = "paperclip", Name = "Paperclip", Description = "AI company, runs in Linux",
            Path = start, Args = "-NoBrowser", WorkDir = Docs, Owner = "wslrelay|wslhost",
            StopScript = canStop ? Path.Combine(Docs, "Stop-Paperclip.ps1") : "",
            Port = 3100, LanNote = "Set up for this PC only",
            Rules = new() { Place = canStop ? () => PaperclipPlace() : null },
        };
    }

    static string PaperclipPlace()
    {
        var distro = Regex.Match(Files.Read(Docs, "Start-Paperclip.ps1"), @"\$distro\s*=\s*'([^']+)'");
        return distro.Success ? $"Linux (WSL), {distro.Groups[1].Value}" : "Linux (WSL)";
    }
}
