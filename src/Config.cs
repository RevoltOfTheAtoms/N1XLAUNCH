using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace N1XLaunch;

/// <summary>Each has a file with the same name in the Themes folder.</summary>
public enum Theme { N1X, KickRoCSS }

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

/// <summary>Everything the launcher remembers, and the file it is in.</summary>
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

    public Override For(string id) => Tools.TryGetValue(id, out var o) ? o : Tools[id] = new();

    public static Config Load()
    {
        if (!File.Exists(Saved))
        {
            var original = Path.Combine(Original, "config.json");
            if (!File.Exists(original)) return new();
            Directory.CreateDirectory(Dir);
            File.Copy(original, Saved); // once; after this the two have their own settings
        }
        try { return JsonSerializer.Deserialize<Config>(File.ReadAllText(Saved), Json) ?? new(); }
        catch (JsonException)
        {
            // Keep the unreadable file so nothing the user set is lost.
            File.Copy(Saved, Saved + ".broken", true);
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = Saved + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, Saved, true);
        Unsaved = false;
    }
}
