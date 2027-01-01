using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace N1XLaunch;

/// <summary>The built-in themes. Each has a file with the same name in src/Themes.</summary>
public enum Theme { N1X, KickRoCSS }

/// <summary>
/// The user's changes to a detected tool. Null means "use what was detected". Null and false are not written, so that a save
/// does not mistake them for a change.
/// </summary>
public class Override
{
    /// <summary>Where the tool was found when these changes were made. Another tool with the same id does not get them.</summary>
    public string? Found { get; set; }
    public string? Name { get; set; }
    public string? Args { get; set; }
    public int? Port { get; set; }
    public bool? Lan { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Hidden { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Pinned { get; set; }
    /// <summary>The user chose to start it after a warning.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Trusted { get; set; }
    /// <summary>The same for its stop script. Trusted alone can be from before that was asked about.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool StopTrusted { get; set; }
    /// <summary>The user wants what it prints in a file. Off by default, because that can be private.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool SaveLog { get; set; }
}

/// <summary>Everything the launcher remembers, and the file it is in.</summary>
public class Config
{
    public Dictionary<string, Override> Tools { get; set; } = new();
    public List<Tool> Custom { get; set; } = new();
    /// <summary>Extra folders to search for launch scripts.</summary>
    public List<string> Folders { get; set; } = new();
    public Theme Theme { get; set; }
    /// <summary>
    /// A theme that the user made, which goes before the built-in one. Null for none. It is a setting of its own because
    /// versions before 1.2 lose all settings when Theme has a name that they do not know.
    /// </summary>
    public string? OwnTheme { get; set; }
    /// <summary>The last version whose What's new was shown.</summary>
    public string? NewsSeen { get; set; }
    /// <summary>Whether Check for updates gets betas. Null until the user chooses: then the installed version decides.</summary>
    public bool? Beta { get; set; }
    /// <summary>A scan noted something that is worth saving.</summary>
    [JsonIgnore] public bool Unsaved { get; set; }

    static readonly string Data = Environment.GetEnvironmentVariable("N1XLAUNCH_DATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static readonly string Dir = Path.Combine(Data, App.Id);
    /// <summary>The folder of the original N1XLaunch. Only read, never changed.</summary>
    public static readonly string Original = Path.Combine(Data, "N1XLaunch");
    static string Saved => Path.Combine(Dir, "config.json");
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>These settings as they were last loaded or saved here. Null when nothing in the file has to be kept.</summary>
    JsonNode? _before;

    public Override For(string id) => Tools.TryGetValue(id, out var o) ? o : Tools[id] = new();

    public static Config Load() => Alone(() =>
    {
        if (!File.Exists(Saved))
        {
            var original = Path.Combine(Original, "config.json");
            if (!File.Exists(original)) return new Config().Noted();
            Directory.CreateDirectory(Dir);
            File.Copy(original, Saved); // once; after this the two have their own settings
        }
        if (Read() is { } config) return config.Noted();
        // Keep the unreadable file so nothing the user set is lost.
        File.Copy(Saved, Saved + ".broken", true);
        return new();
    });

    /// <summary>What is in the file now. Null when it cannot be read.</summary>
    static Config? Read()
    {
        try { return JsonSerializer.Deserialize<Config>(File.ReadAllText(Saved), Json) ?? new(); }
        catch (JsonException) { return null; }
    }

    /// <summary>Saves what changed here since the last time. What another launcher or command saved meanwhile is kept.</summary>
    public void Save() => Alone(() =>
    {
        Directory.CreateDirectory(Dir);
        var mine = ToNode();
        // Read as settings, so that whatever someone typed there, the result can be loaded again.
        var file = _before != null && File.Exists(Saved) ? Read()?.ToNode() : null;
        var all = file == null ? mine : Merge(_before, mine, file) ?? mine;
        var tmp = Saved + ".tmp";
        File.WriteAllText(tmp, all.ToJsonString(Json));
        File.Move(tmp, Saved, true);
        _before = mine;
        Unsaved = false;
        return true;
    });

    Config Noted()
    {
        _before = ToNode();
        return this;
    }

    JsonNode ToNode() => JsonSerializer.SerializeToNode(this, Json)!;

    /// <summary>What changed here goes before what is in the file. A list, such as the tools added by hand, counts as one setting.</summary>
    static JsonNode? Merge(JsonNode? before, JsonNode? mine, JsonNode? file)
    {
        if (JsonNode.DeepEquals(before, mine)) return file?.DeepClone();
        if (mine is not JsonObject here || file is not JsonObject there) return mine?.DeepClone();
        var all = new JsonObject();
        foreach (var name in here.Concat(there).Select(p => p.Key).Distinct())
            if (Merge((before as JsonObject)?[name], here[name], there[name]) is { } value) all[name] = value;
        return all;
    }

    /// <summary>Runs something while no other launcher or command reads or writes the settings.</summary>
    static T Alone<T>(Func<T> run)
    {
        using var turn = new Mutex(false, App.Id + ".Config");
        try
        {
            if (!turn.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("Another program is still saving the settings.");
        }
        catch (AbandonedMutexException) { } // the other one was closed halfway, and now it is our turn
        try { return run(); }
        finally { turn.ReleaseMutex(); }
    }
}
