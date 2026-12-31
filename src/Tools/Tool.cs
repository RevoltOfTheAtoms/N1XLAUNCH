using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace N1XLaunch;

public enum Kind { Server, App, Terminal }

/// <summary>How a tool is told which network address to listen on.</summary>
public enum LanMode
{
    None,       // cannot be switched from here; LanNote says why
    Args,       // add LanArgs to the command, with {host} filled in
    Script,     // run a copy of the launch script with its address replaced
    Ollama,     // Ollama's own "expose to the network" setting
    VllmYaml,   // the host: line in vLLM Monitor's profiles
}

/// <summary>How a tool is told which port to use.</summary>
public enum PortMode
{
    None,       // cannot be changed from here
    Args,       // add PortArgs to the command, with {port} filled in
    Script,     // run a copy of the launch script with its port replaced
    VllmYaml,   // the port: line in vLLM Monitor's profiles
}

/// <summary>What is different about one tool. A rule that is left out works as for any other tool.</summary>
public record ToolRules
{
    /// <summary>The folder it is installed in, when that is not the folder of its program.</summary>
    public Func<string>? Folder { get; init; }
    /// <summary>Where it is installed in words, when that is not a folder on Windows.</summary>
    public Func<string>? Place { get; init; }
    /// <summary>Its version. Null to look for it as for any other tool.</summary>
    public Func<string?>? Version { get; init; }
    /// <summary>Whether its own settings share it on the network, for a tool that takes its address as an option.</summary>
    public Func<bool>? Shares { get; init; }
    /// <summary>Tool.Owner is only a name. That is enough for one such tool, but does not tell two apart.</summary>
    public bool OwnerIsName { get; init; }
}

public class Tool
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public Kind Kind { get; set; } = Kind.Server;
    /// <summary>Script, program, command, or shell:AppsFolder\ID.</summary>
    public string Path { get; set; } = "";
    /// <summary>The program behind a Start menu entry, when Windows knows it.</summary>
    public string Target { get; set; } = "";
    public string Args { get; set; } = "";
    public string WorkDir { get; set; } = "";
    public int Port { get; set; }
    public string Url { get; set; } = "";
    /// <summary>Regex matched against the program path or command line of whatever holds the port.</summary>
    public string Owner { get; set; } = "";
    /// <summary>Regex for processes that belong to this tool besides the one holding the port.</summary>
    public string Process { get; set; } = "";
    public LanMode Lan { get; set; }
    public string LanArgs { get; set; } = "";
    public string LanNote { get; set; } = "";
    public PortMode Ports { get; set; }
    public string PortArgs { get; set; } = "";
    public string StopScript { get; set; } = "";
    public string Icon { get; set; } = "";
    /// <summary>The start action opens the tool's own window, where the server is started by hand.</summary>
    public bool OpensManager { get; set; }
    /// <summary>Has an API but no page worth opening in a browser.</summary>
    public bool ApiOnly { get; set; }
    public bool Custom { get; set; }

    /// <summary>What is special about a known tool. Never set for other folders, whatever they are called.</summary>
    [JsonIgnore] public ToolRules Rules { get; set; } = new();
    /// <summary>The folder or script that a search found. Empty for apps, commands and tools added by hand.</summary>
    [JsonIgnore] public string Found { get; set; } = "";
    /// <summary>Programs that the launch script names. One of them can hold the port without any sign of the script.</summary>
    [JsonIgnore] public List<string> Programs { get; set; } = [];
    /// <summary>The port the tool uses when nothing is changed.</summary>
    [JsonIgnore] public int DefaultPort { get; set; }
    /// <summary>Start options with the port filled in, for tools added by hand.</summary>
    [JsonIgnore] public string FullArgs => Args.Replace("{port}", Port.ToString());
    [JsonIgnore] public bool CanSetPort => Ports != PortMode.None || Args.Contains("{port}");
    /// <summary>A Start menu entry, which only Windows can open. Its Path is no file.</summary>
    [JsonIgnore] public bool InStartMenu => Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public string OpenUrl => Url != "" ? Url : Port > 0 ? $"http://127.0.0.1:{Port}" : "";

    /// <summary>A port as text. Null when it is empty or not a number from 1 to 65535.</summary>
    public static int? ParsePort(string text) => int.TryParse(text, out int port) && port is > 0 and < 65536 ? port : null;

    /// <summary>
    /// A pattern for paths in a folder, or the folder itself as the last word or before an option. Not for "C:\Tool - Copy"
    /// when the folder is C:\Tool.
    /// </summary>
    public static string Inside(string folder) =>
        Regex.Escape(folder.TrimEnd('\\')).Replace(@"\\", @"[\\/]") + @"(?:[\\/""']|\s*$|\s+(?:--?\w|/\w|""))";

    /// <summary>Applies the settings of a tool added by hand. What did not change stays, because config.json can hold more than the window shows.</summary>
    public void SetUp(string name, string file, int port, string args, string lan)
    {
        bool added = Path == "", server = port > 0, kind = added || server != Port > 0;
        if (kind) Kind = server ? Kind.Server : Kind.App;
        if (kind || file != Path)
        {
            var folder = System.IO.Path.GetDirectoryName(file)!;
            if (file != Path)
            {
                WorkDir = folder;
                // A stop script in the old folder is for the old copy. Without one, the tool is stopped by its processes.
                if (!added && System.IO.Path.GetDirectoryName(Path) is { } old && !old.Equals(folder, StringComparison.OrdinalIgnoreCase)
                    && StopScript.StartsWith(old.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) StopScript = "";
            }
            Owner = server ? Inside(folder) : "";
            Process = server ? "" : Regex.Escape(file);
            Icon = file;
        }
        if (kind || lan != LanArgs)
        {
            Lan = server && lan.Contains("{host}") ? LanMode.Args : LanMode.None;
            LanNote = server ? "No network option set" : "Managed inside the app";
        }
        (Name, Path, Port, Args, LanArgs) = (name, file, port, args, lan);
    }
}
