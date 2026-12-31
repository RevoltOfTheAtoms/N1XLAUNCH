using System.IO;
using System.Net;
using static N1XLaunch.Tests.Helpers;

namespace N1XLaunch.Tests;

/// <summary>What's new and Check for updates.</summary>
static class ReleaseTests
{
    public static async Task Run()
    {
        await Test("What's new is for this version and lists its changes", () =>
        {
            var news = MainWindow.News();
            Equal(typeof(MainWindow).Assembly.GetName().Version!.ToString(3), news[0]);
            Equal(true, news.Length > 1);
            return Task.CompletedTask;
        });

        await Test("Only a newer release with an installer for this processor is an update", () =>
        {
            const string json = """{"tag_name":"v1.10.0","assets":[{"name":"N1XLaunchDev-1.10.0-arm64-setup.exe","browser_download_url":"a","digest":"sha256:1"},{"name":"N1XLaunchDev-1.10.0-x64-setup.exe","browser_download_url":"b","digest":"sha256:2"}]}""";
            Equal(new Update("1.10.0", "b", "sha256:2"), Update.Read(json, "1.9.0", "x64", false));
            Equal(new Update("1.10.0", "a", "sha256:1"), Update.Read(json, "1.10.0-beta.1", "arm64", false));
            foreach (var current in new[] { "1.10.0", "1.11.0", "2.0.0", "1.11.0-beta.1" }) Equal(null, Update.Read(json, current, "x64", false));
            try { Update.Read(json, "1.9.0", "x86", false); } catch (InvalidDataException) { return Task.CompletedTask; }
            throw new Exception("A missing installer was not noticed");
        });

        await Test("A beta gets betas and full releases, and rolling gets everything", () =>
        {
            static string Json(params string[] versions) => "[" + string.Join(",", versions.Select(v =>
                $$"""{"tag_name":"{{(Update.IsRolling(v) ? 'r' : 'v')}}{{v}}","assets":[{"name":"N1XLaunchDev-{{v}}-x64-setup.exe","browser_download_url":"a","digest":"b"}]}""")) + "]";
            bool rolling = false;
            void Finds(string? expected, string current, params string[] versions) => Equal(expected, Update.Read(Json(versions), current, "x64", rolling)?.Version);
            Finds("1.1.0-beta.10", "1.1.0-beta.2", "1.0.0", "1.1.0-beta.10", "1.1.0-beta.9", "nightly");
            Finds("1.1.0", "1.1.0-beta.2", "1.1.0-beta.3", "1.1.0", "1.1.0-beta.10");
            Finds("1.2.0-beta.1", "1.1.0-beta.2", "1.1.0", "1.2.0-beta.1");
            Finds(null, "1.1.0-beta.10", "1.1.0-beta.10", "1.1.0-beta.9", "1.0.0");
            Finds(null, "1.1.0-beta.1");

            // Rolling builds are only for who chose them, or a beta would move to them by itself.
            Finds("1.1.0-beta.3", "1.1.0-beta.2", "1.1.0-rolling.57", "1.1.0-beta.3");
            Finds(null, "1.1.0-rolling.57", "1.1.0-rolling.58", "1.1.0-beta.4", "1.0.0"); // back to stable: wait for the next one
            Finds("1.1.0", "1.1.0-rolling.57", "1.1.0-rolling.58", "1.1.0");
            rolling = true;
            Finds("1.1.0-rolling.100", "1.1.0-rolling.57", "1.1.0-rolling.99", "1.1.0-rolling.100", "1.1.0-beta.4");
            Finds("1.1.0-rolling.57", "1.1.0-beta.3", "1.1.0-rolling.57", "1.1.0-beta.4");
            Finds("1.1.0", "1.1.0-rolling.57", "1.1.0", "1.1.0-rolling.58");
            Finds("1.2.0-rolling.60", "1.1.0", "1.1.0", "1.2.0-rolling.60");
            Finds("1.2.0-beta.1", "1.1.0", "1.2.0-beta.1");
            return Task.CompletedTask;
        });

        await Test("A damaged update is deleted, and a good one is kept", async () =>
        {
            int port = FreePort();
            using var web = new HttpListener { Prefixes = { $"http://localhost:{port}/" } };
            web.Start();
            async Task<string> Get(string hash)
            {
                var download = new Update("1.0.0", $"http://localhost:{port}/", hash).Download();
                var answer = (await web.GetContextAsync()).Response;
                answer.Close("abc"u8.ToArray(), false);
                return await download;
            }
            var path = await Get("sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
            Equal("abc", File.ReadAllText(path));
            try { await Get("sha256:0"); } catch (InvalidDataException) { Equal(false, File.Exists(path)); return; }
            throw new Exception("A damaged download was accepted");
        });
    }
}
