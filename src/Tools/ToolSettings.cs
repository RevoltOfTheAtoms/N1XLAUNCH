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
        const string programs = @"Programs\vLLM for RTX Spark";
        var root = Path.Combine(Local, programs);
        if (!Files.StaysLocal(Local, programs) || !Directory.Exists(root)) return null;
        return Directory.GetDirectories(root).Where(d => Version.TryParse(Path.GetFileName(d), out _))
            .MaxBy(d => Version.Parse(Path.GetFileName(d)));
    }

    /// <summary>Profiles of the newest installed version that already name a host.</summary>
    public static IEnumerable<string> VllmProfiles()
    {
        if (VllmRoot() is not { } newest) return [];
        var configs = Path.Combine(newest, "configs");
        return Files.StaysLocal(Local, Path.GetRelativePath(Local, configs)) ? VllmProfiles(configs) : [];
    }

    /// <summary>The profiles in a folder and its subfolders. One can be a link to a file elsewhere on this PC.</summary>
    public static IEnumerable<string> VllmProfiles(string configs) =>
        !Directory.Exists(configs) ? [] : YamlFiles(configs).Where(f => Regex.IsMatch(ReadYaml(f), @"(?m)^host:")).Order();

    /// <summary>Does not enter linked folders. They can lead to another computer or back here, or hold settings of other programs.</summary>
    static IEnumerable<string> YamlFiles(string folder)
    {
        var inside = Directory.GetDirectories(folder).Where(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0);
        return Directory.GetFiles(folder, "*.yaml").Concat(inside.SelectMany(YamlFiles));
    }

    static string ReadYaml(string file) => Files.Read(Path.GetDirectoryName(file)!, Path.GetFileName(file));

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
                case LanMode.VllmYaml: return VllmProfiles().Any(f => Wide(ReadYaml(f)));
                case LanMode.Script:
                    var dir = Path.GetDirectoryName(t.Path)!;
                    var code = LaunchScript.Code(Files.Read(dir, Path.GetFileName(t.Path)), LaunchScript.IsPowerShell(t.Path));
                    // Relative to the script's folder, which is also where the script runs.
                    return LaunchScript.Shares(code, LaunchScript.ProgramIn(code))
                        ?? (LaunchScript.VllmFile(code) is { } yaml && Wide(Files.Read(dir, yaml.Replace("$PSScriptRoot", "."))));
                case LanMode.Args: return t.Rules.Shares?.Invoke();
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
            ChangeAll(VllmProfiles(), yaml => Regex.Replace(yaml, @"(?m)^host:(?:[ \t]+[^\s#]+)?", "host: " + LaunchScript.Host(lan)));
    }

    /// <summary>Sets the port in every vLLM Monitor profile.</summary>
    public static void WritePort(int port) =>
        ChangeAll(VllmProfiles(), yaml => Regex.Replace(yaml, @"(?m)^port:[ \t]*\d+", "port: " + port));

    /// <summary>Changes all files or none: when one cannot be written, the ones before it get their old text back.</summary>
    public static void ChangeAll(IEnumerable<string> files, Func<string, string> change)
    {
        var old = files.Select(f => (File: f, Bytes: File.ReadAllBytes(f), Text: File.ReadAllText(f))).ToList();
        int tried = 0;
        try
        {
            foreach (var (file, _, text) in old)
            {
                tried++;
                File.WriteAllText(file, change(text));
            }
        }
        catch (Exception)
        {
            foreach (var (file, bytes, _) in old.Take(tried))
                try { File.WriteAllBytes(file, bytes); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // most likely the one that failed
            throw;
        }
    }

    /// <summary>The port: line of a settings file.</summary>
    public static int? YamlPort(string file) =>
        Tool.ParsePort(Regex.Match(ReadYaml(file), @"(?m)^port:\s*(\d+)").Groups[1].Value);
}
