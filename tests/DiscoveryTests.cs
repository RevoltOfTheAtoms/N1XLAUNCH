using System.Diagnostics;
using System.IO;
using static N1XLaunch.Tests.Helpers;

namespace N1XLaunch.Tests;

/// <summary>Finding tools, also when their files are broken or hostile.</summary>
static class DiscoveryTests
{
    public static async Task Run()
    {
        await Test("A link to another computer is refused, however its target is written", () =>
        {
            // Only looks at the links, so nothing contacts localhost.
            var folder = Path.GetFullPath(Directory.CreateDirectory(Path.Combine(temp, "links", "real")).Parent!.FullName);
            File.WriteAllText(Path.Combine(folder, "real", "file.txt"), "");
            int n = 0;
            bool Local(string target, string inside = "")
            {
                var link = "link" + n++;
                if (inside == "") File.CreateSymbolicLink(Path.Combine(folder, link), target); else Directory.CreateSymbolicLink(Path.Combine(folder, link), target);
                return Files.StaysLocal(folder, Path.Combine(link, inside));
            }
            try { Local("real"); }
            catch (IOException) { Console.WriteLine("      skipped: making links needs Developer Mode or an administrator"); return Task.CompletedTask; }
            foreach (var server in new[] { @"\\localhost\", @"\\?\UNC\localhost\", @"\\?\unc\localhost\", @"\\?\GLOBALROOT\Device\Mup\localhost\", @"\\?\Global\UNC\localhost\" })
            {
                Equal((server, false), (server, Local(server + @"c$\file.txt")));
                Equal((server, false), (server, Local(server + "c$", "file.txt")));
            }
            Equal(true, Local(@"real\file.txt"));
            Equal(true, Local("real", "file.txt"));
            Equal(true, Local(Path.Combine(folder, "real", "file.txt")));
            Equal(true, Local(Path.Combine(folder, "real"), "file.txt"));
            using var junction = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{folder}\\junction\" \"{folder}\\real\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
            junction.WaitForExit();
            Equal(true, Files.StaysLocal(folder, @"junction\file.txt"));
            Directory.Delete(Path.Combine(folder, "junction")); // the clean-up at the end cannot remove it
            return Task.CompletedTask;
        });

        await Test("A tool that other users can change is noticed", () =>
        {
            var folder = Directory.CreateDirectory(Path.Combine(temp, "shared folder"));
            var tool = new Tool { Path = Script(@"shared folder\start.bat", "") };
            Equal(false, Trust.OthersCanChange(tool.Path));
            void Allow(System.Security.AccessControl.FileSystemRights rights)
            {
                var security = folder.GetAccessControl();
                security.SetAccessRule(new(new System.Security.Principal.SecurityIdentifier("S-1-5-11"), rights, // anyone signed in
                    System.Security.AccessControl.InheritanceFlags.ObjectInherit, System.Security.AccessControl.PropagationFlags.InheritOnly, System.Security.AccessControl.AccessControlType.Allow));
                folder.SetAccessControl(security);
            }
            Allow(System.Security.AccessControl.FileSystemRights.ReadAndExecute);
            Equal(false, Trust.OthersCanChange(tool.Path));
            Allow(System.Security.AccessControl.FileSystemRights.Modify); // the default on C:\
            Equal(true, Trust.OthersCanChange(tool.Path));
            return Task.CompletedTask;
        });

        await Test("A nonsense port in a script does not stop the launcher from opening", () =>
        {
            var folder = Directory.CreateDirectory(Path.Combine(temp, "bad", "ComfyUI")).Parent!.FullName;
            File.WriteAllText(Path.Combine(folder, "ComfyUI", "main.py"), "");
            File.WriteAllText(Path.Combine(folder, "launch.bat"), "python ComfyUI\\main.py --port 99999999999");
            Discovery.Scan(new() { Folders = { folder } });
            return Task.CompletedTask;
        });

        await Test("No script can keep the launcher from opening", async () =>
        {
            var root = Path.Combine(temp, "hard");
            int n = 0;
            foreach (var text in new[] { "x --host" + new string(' ', 200_000), string.Concat(Enumerable.Repeat("serve ", 40_000)), new string('a', 250_000), "x " + new string('^', 200_000), new string('"', 200_000), new string('#', 200_000) })
                foreach (var file in new[] { "start.bat", "start.ps1" })
                    File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "tool" + n++)).FullName, file), $"# llama.cpp\r\nx --host 127.0.0.1 --port 80\r\n{text}");
            var cards = Task.Run(() => Discovery.Scan(new() { Folders = { root } }).Where(t => t.WorkDir.StartsWith(root)).Select(t => new ToolVm(t, new())).Count());
            Equal(true, await Task.WhenAny(cards, Task.Delay(TimeSpan.FromSeconds(20))) == cards);
            Equal(n, await cards);
        });

        await Test("A cloned folder does not take over another tool's card or settings", () =>
        {
            string Make(string parent, string name)
            {
                var folder = Directory.CreateDirectory(Path.Combine(temp, parent, name)).FullName;
                File.WriteAllText(Path.Combine(folder, "start.bat"), "llama-server.exe --host 127.0.0.1 --port 8001\r\n");
                return folder;
            }
            string mine = Make("own", "n1x.test-tool"), clone = Make("cloned", "n1x-test-tool");
            ToolVm Card(string folder, Config config) => new(Discovery.Scan(config).Single(t => t.WorkDir == folder), config);

            var config = new Config { Folders = { Path.GetDirectoryName(mine)! } };
            var card = Card(mine, config);
            var id = card.Tool.Id;
            card.SetLan(true);
            card.Prefs.Trusted = card.Prefs.StopTrusted = true;
            config.Save();

            config = Config.Load();
            config.Folders.Insert(0, Path.GetDirectoryName(clone)!); // the search now meets the clone first
            Equal((id, true, true), (Card(mine, config).Tool.Id, Card(mine, config).LanWanted, Card(mine, config).Trusted));
            var other = Card(clone, config);
            Equal((false, false, false), (other.Tool.Id == id, other.LanWanted, other.Trusted));
            Equal(false, other.Name == Card(mine, config).Name);

            // When the tool moved, its settings come along, except that the new place was never trusted.
            Directory.Delete(mine, true);
            Equal((id, true, false, false), (Card(clone, config).Tool.Id, Card(clone, config).LanWanted, Card(clone, config).Trusted, Card(clone, config).StopTrusted));
            return Task.CompletedTask;
        });

        await Test("What is special about a known tool reaches its card, and two of them are told apart", () =>
        {
            string Make(string parent, params (string File, string Text)[] files)
            {
                var folder = Path.Combine(temp, "known", parent);
                foreach (var (file, text) in files) File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!).FullName, Path.GetFileName(file)), text);
                return folder;
            }
            string Comfy(string parent, string version) => Make(parent, (@"ComfyUI\main.py", ""), ("launch.bat", "python ComfyUI\\main.py --port 8190\r\n"), (@"ComfyUI\comfyui_version.py", $"__version__ = \"{version}\"\n"));
            string one = Comfy("comfy-one", "1.2.3"), two = Comfy("comfy-two", "4.5.6");
            var tavern = Make("tavern", ("server.js", ""), ("Start.bat", "node server.js %*\r\n"), (@"default\config.yaml", ""), ("config.yaml", "listen: true\nport: 8010\n"));

            var tools = Discovery.Scan(new() { Folders = { Path.Combine(temp, "known") } });
            Tool In(string folder) => tools.Single(t => t.WorkDir == folder); // one card each, so none for its launch script
            string? Version(Tool t) => Info.For(t, new(false, false, [], ""), false).Rows.FirstOrDefault(r => r.Label == "Version").Value;
            Equal((8190, "1.2.3", "4.5.6"), (In(one).Port, Version(In(one)), Version(In(two))));
            Equal((Tool.Inside(one), Tool.Inside(two)), (In(one).Owner, In(two).Owner));
            Equal((8010, true), (In(tavern).Port, ToolSettings.ReadLan(In(tavern))));
            File.WriteAllText(Path.Combine(tavern, "config.yaml"), "listen: false\n");
            Equal(false, ToolSettings.ReadLan(In(tavern)));
            return Task.CompletedTask;
        });

        await Test("Every card has an id of its own, whatever folders are called", () =>
        {
            string Folder(string parent, string name) => Path.Combine(temp, "ids", parent, name);
            // The second one is called what the launcher calls the third, to keep it apart from the first.
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Folder("c", "same").ToLowerInvariant())))[..8].ToLowerInvariant();
            foreach (var folder in new[] { Folder("a", "same"), Folder("b", "same-" + hash), Folder("c", "same") })
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(folder).FullName, "start.bat"), "llama-server.exe\r\n");
            var ids = Discovery.Scan(new() { Folders = { Folder("a", ""), Folder("b", ""), Folder("c", "") } }).Select(t => t.Id).ToList();
            Equal((true, 3), (ids.Contains("same-" + hash), ids.Where(id => id.StartsWith("same")).Distinct().Count()));
            return Task.CompletedTask;
        });

        await Test("A name from a README cannot hide what a card is", () =>
        {
            Equal("My tool", Discovery.Title("**My** [tool](https://example.com) ##"));
            Equal("evil.exe", Discovery.Title("evil\u202E.exe\u200B")); // text direction and invisible characters
            Equal(60, Discovery.Title(new string('x', 5000)).Length);
            var folder = Directory.CreateDirectory(Path.Combine(temp, "named", "evil-repo")).FullName;
            File.WriteAllText(Path.Combine(folder, "README.md"), "# Ollama\n");
            File.WriteAllText(Path.Combine(folder, "start.bat"), "llama-server.exe\r\n");
            var tool = Discovery.Scan(new() { Folders = { Path.GetDirectoryName(folder)! } }).Single(t => t.WorkDir == folder);
            Equal(true, tool.Description.EndsWith(" in evil-repo"));
            return Task.CompletedTask;
        });

        await Test("A folder is not mistaken for one with a longer name", () =>
        {
            bool Match(string text) => System.Text.RegularExpressions.Regex.IsMatch(text, Tool.Inside(@"C:\Tool"), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            foreach (var text in new[] { @"C:\tool\server.exe", "python C:/Tool/server.py", "serve \"C:\\Tool\" -x", @"serve C:\Tool --port 80", @"serve C:\Tool" }) Equal((text, true), (text, Match(text)));
            foreach (var text in new[] { @"C:\Tool-old\server.exe", @"C:\Tool - Copy\server.exe", @"C:\Tool (2)\server.exe", @"C:\Tools\server.exe", @"C:\Tool.bak\x" }) Equal((text, false), (text, Match(text)));
            Equal(true, System.Text.RegularExpressions.Regex.IsMatch(@"D:\server.exe", Tool.Inside(@"D:\")));
            return Task.CompletedTask;
        });

        await Test("A script from the internet is noticed", () =>
        {
            void Mark(string file) => File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            bool Asks(Tool t, string about, bool start, bool stop) => Trust.Doubt(t, start, stop)?.Contains(about + " as downloaded from the internet") == true;
            var tool = new Tool { Path = Script("downloaded.bat", "@echo hi\r\n") };
            Equal(null, Trust.Doubt(tool, start: true, stop: true));
            Mark(tool.Path);
            Equal(true, Asks(tool, "downloaded.bat", start: true, stop: true));
            Equal(null, Trust.Doubt(tool, start: false, stop: true)); // there is no stop script

            // A stop script runs too, so it counts even when the start script is fine.
            tool = new() { Path = Script("fine.bat", "@echo hi\r\n"), StopScript = Script("downloaded-stop.bat", "@echo bye\r\n") };
            Equal(null, Trust.Doubt(tool, start: true, stop: true));
            Mark(tool.StopScript);
            Equal((true, true), (Asks(tool, "downloaded-stop.bat", start: true, stop: true), Asks(tool, "downloaded-stop.bat", start: false, stop: true)));
            Equal(null, Trust.Doubt(tool, start: true, stop: false)); // the user already said yes to it
            tool.StopScript = "downloaded-stop.bat"; // as written in config.json, so it is in the folder of the tool
            Equal(true, Asks(tool, "downloaded-stop.bat", start: false, stop: true));

            // One yes counts for both, so the question has to name both.
            tool.Path = Path.Combine(temp, "downloaded.bat");
            Equal(true, Asks(tool, "downloaded.bat and downloaded-stop.bat", start: true, stop: true));
            return Task.CompletedTask;
        });

        await Test("OLLAMA_HOST is read the way Ollama reads it", () =>
        {
            foreach (var (value, shared, port) in new (string?, bool, int)[] { (null, false, 11434), ("", false, 11434), ("127.0.0.1", false, 11434), ("localhost:9000", false, 9000), ("0.0.0.0", true, 11434),
                (":11434", true, 11434), ("0.0.0.0:9000", true, 9000), ("http://192.168.1.5", true, 80), ("https://127.0.0.1", false, 443), ("[::1]:9000", false, 9000), ("[::]", true, 11434), ("::1", false, 11434), ("http://0.0.0.0:9000/path", true, 9000) })
                Equal((value, shared, port), (value, ToolSettings.OllamaHost(value).Shared, ToolSettings.OllamaHost(value).Port));
            return Task.CompletedTask;
        });
    }
}
