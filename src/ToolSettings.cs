using System.IO;
using System.Text.RegularExpressions;

namespace N1XLaunch;

/// <summary>
/// What a tool's own files say about its network address and port. Ollama and vLLM keep both there, so for them the
/// launcher changes those files. Other tools get their settings when they start.
/// </summary>
public static class ToolSettings
{
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    // ---- Ollama ----

    static string OllamaDb => Path.Combine(Local, @"Ollama\db.sqlite");

    /// <summary>Ollama's own "expose to the network" setting. Null when it cannot be read, such as before Ollama has made it.</summary>
    public static bool? OllamaShares()
    {
        try { return Native.Sql(OllamaDb, "select expose from settings") == 1; }
        catch (InvalidOperationException) { return null; }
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
            port = Tool.ParsePort(s[(colon + 1)..]) ?? port;
            s = s[..colon];
        }
        return (!LaunchScript.IsLocal(s), port);
    }

    // ---- vLLM Monitor ----

    /// <summary>The folder of the newest installed vLLM.</summary>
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

    // ---- Any tool ----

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
                case LanMode.Ollama: return OllamaShares();
                case LanMode.VllmYaml: return VllmProfiles().Any(f => Wide(File.ReadAllText(f)));
                case LanMode.Script:
                    var dir = Path.GetDirectoryName(t.Path)!;
                    var code = LaunchScript.Code(Files.Read(dir, Path.GetFileName(t.Path)), LaunchScript.IsPowerShell(t.Path));
                    // Relative to the script's folder, which is also where the script runs.
                    return LaunchScript.Shares(code, LaunchScript.ProgramIn(code))
                        ?? (LaunchScript.VllmFile(code) is { } yaml && Wide(Files.Read(dir, yaml.Replace("$PSScriptRoot", "."))));
                case LanMode.Args when t.Known == "sillytavern":
                    return Regex.IsMatch(Files.Read(t.WorkDir, "config.yaml"), @"(?m)^listen:\s*true");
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
            Native.Sql(OllamaDb, $"update settings set expose = {(lan ? 1 : 0)}", write: true);
        else if (t.Lan == LanMode.VllmYaml)
            foreach (var f in VllmProfiles().ToList())
                File.WriteAllText(f, Regex.Replace(File.ReadAllText(f), @"(?m)^host:(?:[ \t]+[^\s#]+)?", "host: " + LaunchScript.Host(lan)));
    }

    /// <summary>Sets the port in every vLLM Monitor profile.</summary>
    public static void WritePort(int port)
    {
        foreach (var f in VllmProfiles().ToList())
            File.WriteAllText(f, Regex.Replace(File.ReadAllText(f), @"(?m)^port:[ \t]*\d+", "port: " + port));
    }

    /// <summary>The port: line of a settings file.</summary>
    public static int? YamlPort(string file) =>
        Tool.ParsePort(Regex.Match(Files.Read(Path.GetDirectoryName(file)!, Path.GetFileName(file)), @"(?m)^port:\s*(\d+)").Groups[1].Value);
}
