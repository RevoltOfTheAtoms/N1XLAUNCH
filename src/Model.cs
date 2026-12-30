using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    [JsonIgnore] public string OpenUrl => Url != "" ? Url : Port > 0 ? $"http://127.0.0.1:{Port}" : "";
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
    /// <summary>A scan noted something that is worth saving.</summary>
    [JsonIgnore] public bool Unsaved { get; set; }

    public static readonly string Dir = System.IO.Path.Combine(
        Environment.GetEnvironmentVariable("N1XLAUNCH_DATA")
        ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "N1XLaunch"));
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
        if (!System.IO.File.Exists(File)) return new();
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
