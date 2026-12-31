using System.Globalization;
using System.IO;
using System.Net;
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

    /// <summary>A pre-release, such as 1.1.0-beta.3.</summary>
    public static bool IsBeta(string version) => version.Contains('-');

    /// <summary>Null when this version is the latest. The beta channel gets betas and full releases, stable only full releases.</summary>
    public static async Task<Update?> Check(string current, bool beta)
    {
        var list = beta ? "?per_page=20" : "/latest"; // GitHub leaves pre-releases out of "latest"
        var processor = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return Read(await Http.GetStringAsync(Releases + list, limit.Token), current, processor);
    }

    /// <summary>What went wrong, in words that say what to do about it.</summary>
    public static string Problem(Exception x) => x switch
    {
        OperationCanceledException => "GitHub did not answer in time. Try again.",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } =>
            "GitHub only allows a number of checks per hour from one network. Try again in an hour.",
        HttpRequestException { StatusCode: null } => "GitHub could not be reached. Check your internet connection.",
        _ => x.Message,
    };

    public static Update? Read(string json, string current, string processor)
    {
        using var answer = JsonDocument.Parse(json);
        var (version, newest) = (current, default(JsonElement));
        foreach (var release in answer.RootElement is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().ToArray() : [answer.RootElement])
        {
            var tag = release.GetProperty("tag_name").GetString()!.TrimStart('v');
            if (System.Version.TryParse(tag.Split('-')[0], out _) && Compare(tag, version) > 0) (version, newest) = (tag, release);
        }
        if (version == current) return null;
        foreach (var file in newest.GetProperty("assets").EnumerateArray())
            if (file.GetProperty("name").GetString() == $"{App.Id}-{version}-{processor}-setup.exe")
                return new(version, file.GetProperty("browser_download_url").GetString()!, file.GetProperty("digest").GetString()!);
        throw new InvalidDataException($"Version {version} has no installer for this PC.");
    }

    /// <summary>1.1.0 is newer than 1.1.0-beta.10, which is newer than 1.1.0-beta.2.</summary>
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
