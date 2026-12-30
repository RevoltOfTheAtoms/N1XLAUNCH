using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace N1XLaunch;

/// <summary>A newer release on GitHub, with its installer for this PC's processor.</summary>
public record Update(string Version, string Url, string Hash)
{
    const string Latest = "https://api.github.com/repos/RevoltOfTheAtoms/N1XLAUNCH/releases/latest";
    static readonly HttpClient Http = new() { DefaultRequestHeaders = { { "User-Agent", "N1XLaunch" } } }; // GitHub refuses requests without one

    /// <summary>Null when this version is the latest.</summary>
    public static async Task<Update?> Check(string current)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return Read(await Http.GetStringAsync(Latest, limit.Token), current, RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");
    }

    public static Update? Read(string json, string current, string processor)
    {
        using var release = JsonDocument.Parse(json);
        var version = release.RootElement.GetProperty("tag_name").GetString()!.TrimStart('v');
        var have = current.Split('-');
        int newer = System.Version.Parse(version).CompareTo(System.Version.Parse(have[0]));
        if (newer < 0 || newer == 0 && have.Length == 1) return null; // 1.1.0 is newer than 1.1.0-beta.1
        foreach (var file in release.RootElement.GetProperty("assets").EnumerateArray())
            if (file.GetProperty("name").GetString() == $"N1XLaunch-{version}-{processor}-setup.exe")
                return new(version, file.GetProperty("browser_download_url").GetString()!, file.GetProperty("digest").GetString()!);
        throw new InvalidDataException($"Version {version} has no installer for this PC.");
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
