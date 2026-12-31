using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace N1XLaunch;

/// <summary>Each has a file with the same name in the Themes folder.</summary>
public enum Theme { N1X, KickRoCSS }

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

    /// <summary>Which of the tools with special handling this is. Never set for other folders, whatever they are called.</summary>
    [JsonIgnore] public string Known { get; set; } = "";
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
            Owner = server ? Discovery.Inside(folder) : "";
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

/// <summary>The user's changes to a detected tool. Null means "use what was detected".</summary>
public class Override
{
    /// <summary>Where the tool was found when these changes were made. Another tool with the same id does not get them.</summary>
    public string? Found { get; set; }
    public string? Name { get; set; }
    public string? Args { get; set; }
    public int? Port { get; set; }
    public bool? Lan { get; set; }
    public bool Hidden { get; set; }
    public bool Pinned { get; set; }
    /// <summary>The user chose to start it after a warning.</summary>
    public bool Trusted { get; set; }
}

public class Config
{
    public Dictionary<string, Override> Tools { get; set; } = new();
    public List<Tool> Custom { get; set; } = new();
    /// <summary>Extra folders to search for launch scripts.</summary>
    public List<string> Folders { get; set; } = new();
    public Theme Theme { get; set; }
    /// <summary>The last version whose What's new was shown.</summary>
    public string? NewsSeen { get; set; }
    /// <summary>A scan noted something that is worth saving.</summary>
    [JsonIgnore] public bool Unsaved { get; set; }

    static readonly string Data = Environment.GetEnvironmentVariable("N1XLAUNCH_DATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static readonly string Dir = System.IO.Path.Combine(Data, App.Id);
    /// <summary>The folder of the original N1XLaunch. Only read, never changed.</summary>
    public static readonly string Original = System.IO.Path.Combine(Data, "N1XLaunch");
    static string File => System.IO.Path.Combine(Dir, "config.json");
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public Override For(string id) => Tools.TryGetValue(id, out var o) ? o : Tools[id] = new();

    public static Config Load()
    {
        if (!System.IO.File.Exists(File))
        {
            var original = System.IO.Path.Combine(Original, "config.json");
            if (!System.IO.File.Exists(original)) return new();
            Directory.CreateDirectory(Dir);
            System.IO.File.Copy(original, File); // once; after this the two have their own settings
        }
        try { return JsonSerializer.Deserialize<Config>(System.IO.File.ReadAllText(File), Json) ?? new(); }
        catch (JsonException)
        {
            // Keep the unreadable file so nothing the user set is lost.
            System.IO.File.Copy(File, File + ".broken", true);
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = File + ".tmp";
        System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        System.IO.File.Move(tmp, File, true);
        Unsaved = false;
    }
}
