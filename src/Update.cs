using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace N1XLaunch;

/// <summary>A newer release on GitHub, with its installer for this PC's processor.</summary>
public record Update(string Version, string Url, string Hash)
{
    const string Releases = "https://api.github.com/repos/RevoltOfTheAtoms/N1XLAUNCH/releases";
    static readonly HttpClient Http = new() { DefaultRequestHeaders = { { "User-Agent", "N1XLaunch" } } }; // GitHub refuses requests without one

    /// <summary>A build that GitHub publishes by itself after a push to dev, such as 1.1.0-rolling.57.</summary>
    public static bool IsRolling(string version) => version.Contains("-rolling.");

    /// <summary>Null when this version is the latest. Rolling also gets rolling builds and betas, and a beta gets newer betas.</summary>
    public static async Task<Update?> Check(string current, bool rolling)
    {
        var list = rolling || current.Contains('-') ? "?per_page=20" : "/latest"; // GitHub leaves pre-releases out of "latest"
        var processor = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return Read(await Http.GetStringAsync(Releases + list, limit.Token), current, processor, rolling);
    }

    public static Update? Read(string json, string current, string processor, bool rolling)
    {
        using var answer = JsonDocument.Parse(json);
        var (version, newest) = (current, default(JsonElement));
        foreach (var release in answer.RootElement is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().ToArray() : [answer.RootElement])
        {
            // Rolling builds have an r in front. Versions that do not know about them only read tags with a v.
            var tag = release.GetProperty("tag_name").GetString()!.TrimStart('v', 'r');
            if (IsRolling(tag) && !rolling) continue;
            if (System.Version.TryParse(tag.Split('-')[0], out _) && Compare(tag, version) > 0) (version, newest) = (tag, release);
        }
        if (version == current) return null;
        foreach (var file in newest.GetProperty("assets").EnumerateArray())
            if (file.GetProperty("name").GetString() == $"{App.Id}-{version}-{processor}-setup.exe")
                return new(version, file.GetProperty("browser_download_url").GetString()!, file.GetProperty("digest").GetString()!);
        throw new InvalidDataException($"Version {version} has no installer for this PC.");
    }

    /// <summary>1.1.0 is newer than 1.1.0-rolling.1, which is newer than 1.1.0-beta.10, which is newer than 1.1.0-beta.2.</summary>
    static int Compare(string a, string b)
    {
        var (x, y) = (a.Split('-', 2), b.Split('-', 2));
        int newer = System.Version.Parse(x[0]).CompareTo(System.Version.Parse(y[0]));
        if (newer == 0) newer = y.Length - x.Length;
        return newer != 0 || x.Length == 1 ? newer : string.Compare(x[1], y[1], CultureInfo.InvariantCulture, CompareOptions.NumericOrdering);
    }

    /// <summary>Returns the path of the installer. Each download replaces the last one.</summary>
    public async Task<string> Download()
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(Config.Dir, "update")).FullName, "N1XLaunch-setup.exe");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        await using (var from = await Http.GetStreamAsync(Url, limit.Token))
        await using (var to = File.Create(path)) await from.CopyToAsync(to, limit.Token);
        await using (var file = File.OpenRead(path))
            if ("sha256:" + Convert.ToHexStringLower(await SHA256.HashDataAsync(file, limit.Token)) == Hash) return path;
        File.Delete(path);
        throw new InvalidDataException("The download is damaged. Try again.");
    }
}
