using System.IO;
using static N1XLaunch.Tests.Helpers;

namespace N1XLaunch.Tests;

/// <summary>What is saved, and what a card shows of it.</summary>
static class SettingsTests
{
    public static async Task Run()
    {
        await Test("A changed port is saved, and the normal port clears it", () =>
        {
            var config = new Config();
            var vm = new ToolVm(new() { Id = "detected", Port = 8000, Ports = PortMode.Args }, config);
            vm.SetPort(8123);
            config.Save();
            Equal(8123, new ToolVm(new() { Id = "detected", Port = 8000 }, Config.Load()).Tool.Port);
            vm.SetPort(8000);
            config.Save();
            Equal(null, Config.Load().For("detected").Port);
            return Task.CompletedTask;
        });

        await Test("A changed name and start options are used at once, and can go back to the detected ones", async () =>
        {
            var config = new Config();
            var output = Path.Combine(temp, "renamed.txt");
            var script = Script("renamed.bat", $"@> \"{output}\" echo %*\r\n");
            var vm = new ToolVm(new() { Id = "renamed", Name = "Found", Args = "--found", Path = script }, config);
            vm.Edit(" Found ", null);
            Equal((null, null), (config.For("renamed").Name, config.For("renamed").Args)); // nothing differs, so nothing is stored
            vm.Edit("Mine ", " --mine");
            // Editing a running tool restarts it with this same card, before a new search.
            await Start(vm.Tool).WaitForExitAsync();
            Equal("--mine", File.ReadAllText(output).Trim());
            Equal("Mine", vm.Name);

            // A card made later starts from the saved settings, and still knows what was detected.
            vm = new ToolVm(new() { Id = "renamed", Name = "Found", Args = "--found" }, config);
            Equal(("Mine", "--mine"), (vm.Name, vm.Tool.Args));
            vm.Edit("", "--mine"); // a tool cannot be without a name
            Equal("Mine", vm.Name);
            vm.UseDetected();
            Equal(("Found", "--found"), (vm.Name, vm.Tool.Args));
            Equal((null, null), (config.For("renamed").Name, config.For("renamed").Args));
        });

        await Test("Two that save settings at the same time keep each other's changes", async () =>
        {
            var start = new Config { Folders = { @"C:\AI" } };
            start.For("both").Name = "Old";
            start.For("both").Lan = true;
            start.Save();

            Config one = Config.Load(), two = Config.Load();
            one.For("both").Name = "New";
            one.For("both").Lan = null; // back to what was detected
            one.For("one").Port = 1;
            two.For("both").Port = 8123;
            two.Folders.Clear();
            two.Save();
            one.Save();
            two.For("two").Port = 2; // it still does not know what the other one saved
            two.Save();
            var now = Config.Load();
            now.For("new").Hidden = true; // both know nothing of this tool yet
            now.Save();
            one.For("new").Lan = true;
            one.Save();
            now = Config.Load();
            Equal((true, true), (now.For("new").Hidden, now.For("new").Lan));
            now.For("new").Hidden = false;
            now.Save();
            Equal(false, Config.Load().For("new").Hidden);
            Equal(("New", null, 8123), (now.For("both").Name, now.For("both").Lan, now.For("both").Port));
            Equal((1, 2, 0), (now.For("one").Port, now.For("two").Port, now.Folders.Count));

            await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() =>
            {
                var config = Config.Load();
                config.For("same-time-" + i).Port = 9000 + i;
                config.Save();
            })));
            now = Config.Load();
            Equal(20, Enumerable.Range(0, 20).Count(i => now.For("same-time-" + i).Port == 9000 + i));
        });

        await Test("Settings that cannot be read are replaced, and kept in a file of their own", () =>
        {
            var file = Path.Combine(Config.Dir, "config.json");
            File.WriteAllText(file, """{"Folders":["C:\\AI"],"Theme":"Unknown"}""");
            var config = Config.Load();
            config.For("after").Port = 1;
            config.Save();
            Equal((1, 0), (Config.Load().For("after").Port, Config.Load().Folders.Count));
            Equal(true, File.ReadAllText(file + ".broken").Contains("Unknown"));

            // A mistake made by hand while the launcher is open does not get in the way of what it knows.
            config = Config.Load();
            File.WriteAllText(file, """{"Folders":["C:\\AI"],"Theme":"Wrong"}""");
            config.For("after").Port = 2;
            config.Save();
            Equal(2, Config.Load().For("after").Port);
            Equal(true, File.ReadAllText(file + ".broken").Contains("Unknown")); // the first one had all settings, so it stays

            File.WriteAllText(file, """{"Folders":[],"Folders":["C:\\AI"]}"""); // the last one counts
            config = Config.Load();
            config.For("after").Port = 3;
            config.Save();
            Equal((3, @"C:\AI"), (Config.Load().For("after").Port, Config.Load().Folders.Single()));

            File.Delete(file);
            Config.Load().Save(); // a first start, with nothing changed yet
            Equal(true, File.Exists(file));
            return Task.CompletedTask;
        });

        await Test("The port of a tool added by hand is saved and used in its options", async () =>
        {
            var config = new Config();
            config.Custom.Add(new() { Id = "custom", Custom = true, Port = 8000, Args = "--port {port}" });
            var output = Path.Combine(temp, "custom.txt");
            var script = Script("custom.bat", $"@> \"{output}\" echo %*\r\n");
            var vm = new ToolVm(new() { Id = "custom", Custom = true, Path = script, Port = 8000, Args = "--port {port}" }, config);
            vm.SetPort(8123);
            config.Save();
            Equal(8123, Config.Load().Custom[0].Port);
            await Start(vm.Tool).WaitForExitAsync();
            Equal("--port 8123", File.ReadAllText(output).Trim());
        });

        await Test("The command for LAN sharing only takes on or off, and only for a tool that can be shared", async () =>
        {
            var config = new Config();
            var script = Script("shared.bat", "");
            config.Custom.Add(new() { Id = "shared", Custom = true, Path = script, Port = 8000, Lan = LanMode.Args, LanArgs = "--host {host}" });
            config.Custom.Add(new() { Id = "unshared", Custom = true, Path = script, Port = 8001 });
            config.Save();
            async Task<(int, bool?)> Lan(string id, string value)
            {
                var output = Console.Out;
                Console.SetOut(TextWriter.Null);
                try { return (await Cli.Run(["--lan", id, value]), Config.Load().For(id).Lan); }
                finally { Console.SetOut(output); }
            }
            Equal((0, true), await Lan("shared", "on"));
            Equal((1, true), await Lan("shared", "Off")); // a typo must not count as off
            Equal((0, false), await Lan("shared", "off"));
            Equal((1, null), await Lan("unshared", "on"));
        });

        await Test("Editing a tool added by hand moves it, and keeps what the window does not show", () =>
        {
            var tool = new Tool { Id = "edited", Custom = true };
            tool.SetUp("App", @"C:\old\app.exe", 0, "", "");
            Equal(Kind.App, tool.Kind);
            tool.StopScript = @"C:\old\stop.bat";
            tool.SetUp("App", @"C:\old\other.exe", 0, "", "");
            Equal(@"C:\old\stop.bat", tool.StopScript);
            tool.SetUp("Server", @"C:\new\run.bat", 8000, "--port {port}", "--host {host}");
            Equal("", tool.StopScript);
            Equal((Kind.Server, @"C:\new", Tool.Inside(@"C:\new"), "", LanMode.Args), (tool.Kind, tool.WorkDir, tool.Owner, tool.Process, tool.Lan));
            tool.Owner = tool.WorkDir = "set in config.json";
            tool.SetUp("Renamed", @"C:\new\run.bat", 8001, "", "--host {host}");
            Equal(("Renamed", 8001, "", "set in config.json"), (tool.Name, tool.Port, tool.Args, tool.Owner));
            tool.SetUp("App", @"C:\new\run.bat", 0, "", "--host {host}");
            Equal((Kind.App, "", LanMode.None, "set in config.json"), (tool.Kind, tool.Owner, tool.Lan, tool.WorkDir));
            return Task.CompletedTask;
        });

        await Test("Opening a folder never means a script with the same name", () =>
        {
            Equal(@"C:\tools\ComfyUI\", MainWindow.FolderPath(@"C:\tools\ComfyUI"));
            Equal(@"C:\", MainWindow.FolderPath(@"C:\"));
            return Task.CompletedTask;
        });

        await Test("The original's settings are copied once, and never changed", () =>
        {
            Directory.CreateDirectory(Config.Original);
            var (theirs, mine) = (Path.Combine(Config.Original, "config.json"), Path.Combine(Config.Dir, "config.json"));
            var kept = File.Exists(mine) ? File.ReadAllText(mine) : null;
            File.Delete(mine);
            File.WriteAllText(theirs, """{"Folders":["C:\\AI"]}""");
            var before = File.ReadAllText(theirs);
            var config = Config.Load();
            Equal(@"C:\AI", config.Folders.Single());
            config.Folders.Clear();
            config.Save();
            Equal(before, File.ReadAllText(theirs));
            Equal(0, Config.Load().Folders.Count);
            File.Delete(theirs);
            if (kept != null) File.WriteAllText(mine, kept); else File.Delete(mine);
            return Task.CompletedTask;
        });

        await Test("A card ignores what was measured before its last change, and notices a tool that did not stay local", () =>
        {
            var vm = new ToolVm(new() { Id = "card", Port = 8000, Lan = LanMode.Script, Path = Script("card.bat", "x --host 127.0.0.1\r\n") }, new());
            var running = new Status(true, true, [1], "");
            int ready = 0;
            vm.Ready += _ => ready++;
            vm.Begin(null);
            vm.Apply(running, Environment.TickCount64 - 5000); // from before the start, so of an earlier run
            Equal((State.Starting, 0), (vm.State, ready));
            vm.Apply(running, Environment.TickCount64);
            Equal((State.Online, 1, true), (vm.State, ready, vm.Exposed));
            Equal("Online, port 8000, open to your LAN", vm.StatusText);
            return Task.CompletedTask;
        });
    }
}
