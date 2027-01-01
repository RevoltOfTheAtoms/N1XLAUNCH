using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace N1XLaunch;

/// <summary>
/// The built-in themes, and the user's own: a JSON file for each in the Themes folder next to the settings. Such a file only
/// lists what it changes in a built-in theme. People share them, so a file can only hold values, and none may lead elsewhere.
/// </summary>
public static class Themes
{
    public static readonly string[] BuiltIn = Enum.GetNames<Theme>();
    public static string Folder => Path.Combine(Config.Dir, "Themes");

    static string? FindBuiltIn(string name) => BuiltIn.FirstOrDefault(b => b.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>All themes, the built-in ones first. A file cannot take the name of a built-in theme.</summary>
    public static List<string> Names()
    {
        string[] files = [];
        try { if (Files.StaysLocal(Config.Dir, "Themes") && Directory.Exists(Folder)) files = Directory.GetFiles(Folder, "*.json"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the built-in ones always work
        var own = files.Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => FindBuiltIn(n) == null);
        return [.. BuiltIn, .. own.Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The theme to show. When the file of the user's own theme is gone, that is the built-in one used last.</summary>
    public static string InUse(Config config, List<string>? names = null)
    {
        // Windows does not look at capitals in the name of a file. Someone can have typed any number for a built-in theme.
        var own = (names ?? Names()).Find(name => name.Equals(config.OwnTheme, StringComparison.OrdinalIgnoreCase));
        return own ?? (Enum.IsDefined(config.Theme) ? config.Theme.ToString() : BuiltIn[0]);
    }

    /// <summary>Remembers a theme. The built-in one stays noted next to the user's own, for when that is deleted.</summary>
    public static void Use(Config config, string name)
    {
        bool builtIn = Enum.TryParse<Theme>(FindBuiltIn(name), out var theme);
        if (builtIn) config.Theme = theme;
        config.OwnTheme = builtIn ? null : name;
    }

    /// <summary>The theme's colours, fonts and shapes, and what is wrong with its file. Anything wrong keeps the value of its base.</summary>
    public static (ResourceDictionary Look, List<string> Mistakes) Load(string name)
    {
        if (FindBuiltIn(name) is { } builtIn) return (LoadBuiltIn(builtIn), []);
        try
        {
            var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
            var text = Files.Read(Config.Dir, Path.Combine("Themes", name + ".json"));
            if (text == "") return (LoadBuiltIn(BuiltIn[0]), [$"The file is empty, larger than {Files.MaxSize / 1024} KB, on another computer or has ~ in its name."]);
            using var file = JsonDocument.Parse(text, options);
            if (file.RootElement.ValueKind == JsonValueKind.Object) return Apply(file.RootElement);
            return (LoadBuiltIn(BuiltIn[0]), ["The file has to start with { and end with }."]);
        }
        catch (JsonException e) { return (LoadBuiltIn(BuiltIn[0]), [$"Line {e.LineNumber + 1} cannot be read. Look for a missing comma or quote."]); }
        // InvalidOperationException: a text in the file has half a character
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (LoadBuiltIn(BuiltIn[0]), ["The file cannot be read: " + e.Message]);
        }
    }

    static ResourceDictionary LoadBuiltIn(string name) => new() { Source = new($"/N1XLaunch;component/Themes/{name}.xaml", UriKind.Relative) };

    static (ResourceDictionary, List<string>) Apply(JsonElement file)
    {
        var mistakes = new List<string>();
        var start = BuiltIn[0];
        if (file.TryGetProperty("Base", out var wanted))
        {
            if (FindBuiltIn(Text(wanted)) is { } found) start = found;
            else mistakes.Add($"Base has to be {string.Join(" or ", BuiltIn)}.");
        }
        var look = LoadBuiltIn(start);
        foreach (var setting in file.EnumerateObject().Where(s => s.Name != "Base"))
        {
            if (!look.Contains(setting.Name)) mistakes.Add($"There is no setting called {setting.Name}.");
            else if (Read(Text(setting.Value), look[setting.Name], setting.Name.EndsWith("Edge") ? 10 : 40) is { } value) look[setting.Name] = value;
            else mistakes.Add($"{setting.Name} cannot be {setting.Value.GetRawText()}.");
        }
        return (look, mistakes);
    }

    static string Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!.Trim(),
        JsonValueKind.Number => value.GetRawText(),
        _ => "",
    };

    /// <summary>
    /// Reads a value of the same type as the one it replaces. Null when it is not one, or a size above most: large ones push
    /// the buttons off the window, also the one that goes to another theme.
    /// </summary>
    static object? Read(string text, object old, int most)
    {
        try
        {
            return old switch
            {
                SolidColorBrush => Colour(text),
                CornerRadius => Sizes(text, most) is [var a, var b, var c, var d] ? new CornerRadius(a, b, c, d) : null,
                Thickness => Sizes(text, most) is [var a, var b, var c, var d] ? new Thickness(a, b, c, d) : null,
                FontWeight => new FontWeightConverter().ConvertFromInvariantString(text),
                // A font can also be the address of a file, even on another computer. The name of a font has none of these.
                FontFamily => text != "" && text.IndexOfAny(['/', '\\', ':', '#']) < 0 ? new FontFamily(text) : null,
                _ => null,
            };
        }
        catch (Exception) { return null; } // the converters throw many kinds for a wrong value
    }

    static SolidColorBrush? Colour(string text)
    {
        // Only #1A2B3C or a name. WPF also reads "ContextColor" with a file, which can be on another computer.
        if (!Regex.IsMatch(text, "^(#[0-9a-fA-F]+|[a-zA-Z]+)$")) return null;
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(text));
        brush.Freeze();
        return brush;
    }

    /// <summary>One size for all four sides or corners, or four. WPF refuses negative ones.</summary>
    static double[]? Sizes(string text, int most)
    {
        var sizes = text.Split(',').Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : -1).ToArray();
        if (!sizes.All(n => n >= 0 && n <= most)) return null; // also refuses "NaN"
        return sizes.Length switch { 1 => [sizes[0], sizes[0], sizes[0], sizes[0]], 4 => sizes, _ => null };
    }
}
