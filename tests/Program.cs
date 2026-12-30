// Start, stop and port tests with real processes. Run: dotnet run --project tests
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using N1XLaunch;

var temp = Directory.CreateTempSubdirectory("n1x-").FullName;
Environment.SetEnvironmentVariable("N1XLAUNCH_DATA", Path.Combine(temp, "data")); // before Config is first used
Environment.SetEnvironmentVariable("NoDefaultCurrentDirectoryInExePath", null); // some terminals set it, and it hides planted programs
var started = new List<Process>();
int failed = 0;

await Test("What's new is for this version and lists its changes", () =>
{
    var news = MainWindow.News();
    Equal(typeof(MainWindow).Assembly.GetName().Version!.ToString(3), news[0]);
    Equal(true, news.Length > 1);
    return Task.CompletedTask;
});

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

await Test("The port of a tool added by hand is saved and used in its options", async () =>
{
    var config = new Config();
    config.Custom.Add(new() { Id = "custom", Custom = true, Port = 8000, Args = "--port {port}" });
    var vm = new ToolVm(new() { Id = "custom", Custom = true, Path = Script("custom.bat", "@echo %*\r\n"), Port = 8000, Args = "--port {port}" }, config);
    vm.SetPort(8123);
    config.Save();
    Equal(8123, Config.Load().Custom[0].Port);
    await Start(vm.Tool).WaitForExitAsync();
    Equal("--port 8123", File.ReadAllText(Runner.LogFile(vm.Tool)).Trim());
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
    Equal((Kind.Server, @"C:\new", Discovery.Inside(@"C:\new"), "", LanMode.Args), (tool.Kind, tool.WorkDir, tool.Owner, tool.Process, tool.Lan));
    tool.Owner = tool.WorkDir = "set in config.json";
    tool.SetUp("Renamed", @"C:\new\run.bat", 8001, "", "--host {host}");
    Equal(("Renamed", 8001, "", "set in config.json"), (tool.Name, tool.Port, tool.Args, tool.Owner));
    tool.SetUp("App", @"C:\new\run.bat", 0, "", "--host {host}");
    Equal((Kind.App, "", LanMode.None, "set in config.json"), (tool.Kind, tool.Owner, tool.Lan, tool.WorkDir));
    return Task.CompletedTask;
});

await Test("A script copy gets the new port and address, and the original stays as it is", () =>
{
    const string text = "rem --port 8000\r\nserver.exe --host 127.0.0.1 --port 8000\r\n";
    var tool = new Tool { Id = "copy", Path = Script("copy.bat", text), Port = 8123, DefaultPort = 8000, Lan = LanMode.Script, Ports = PortMode.Script };
    Equal("rem --port 8000\r\nserver.exe --host 0.0.0.0 --port 8123\r\n", File.ReadAllText(Runner.ScriptCopy(tool, lan: true)));
    Equal(text, File.ReadAllText(tool.Path));
    return Task.CompletedTask;
});

await Test("Local only holds for ComfyUI, however its script says --listen", () =>
{
    void Case(string listen, bool shared, string expected)
    {
        var tool = new Tool { Id = "comfy", Path = Script("comfy.bat", $"python ComfyUI\\main.py{listen} --auto-launch\r\npause\r\n"), Lan = LanMode.Script };
        Equal(shared, Runner.ReadLan(tool));
        Equal($"python ComfyUI\\main.py{expected} --auto-launch\r\npause\r\n", File.ReadAllText(Runner.ScriptCopy(tool, lan: false)));
    }
    Case(" --cpu --listen", true, " --cpu --listen=127.0.0.1");
    Case(" --cpu --listen 0.0.0.0,::", true, " --cpu --listen 127.0.0.1");
    Case(" --cpu --listen=192.168.1.5", true, " --cpu --listen=127.0.0.1");
    Case(" --listen 127.0.0.1 --listen", true, " --listen 127.0.0.1 --listen=127.0.0.1");
    Case(" --cpu --listen 127.0.0.1", false, " --cpu --listen 127.0.0.1");
    Case(" --listen \"x --listen 0.0.0.0\"", true, " --listen \"127.0.0.1\"");
    Case(" --cpu", false, " --cpu"); // local by itself
    return Task.CompletedTask;
});

await Test("Looking at a script never opens a network path it names", () =>
{
    // The \\?\ form also starts like a network path, and works without a second PC.
    var config = Script("model.yaml", "host: 0.0.0.0\n");
    bool? Lan(string path) => Runner.ReadLan(new() { Path = Script("vllm.bat", $"vllm serve --config \"{path}\"\r\n"), Lan = LanMode.Script });
    Equal(true, Lan("model.yaml"));
    Equal(false, Lan(@"\\?\" + config));
    Equal(false, Lan("//?/" + config));
    return Task.CompletedTask;
});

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
        return Discovery.StaysLocal(folder, Path.Combine(link, inside));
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
    Equal(true, Discovery.StaysLocal(folder, @"junction\file.txt"));
    Directory.Delete(Path.Combine(folder, "junction")); // the clean-up at the end cannot remove it
    return Task.CompletedTask;
});

await Test("A tool that other users can change is noticed", () =>
{
    var folder = Directory.CreateDirectory(Path.Combine(temp, "shared folder"));
    var tool = new Tool { Path = Script(@"shared folder\start.bat", "") };
    Equal(false, Discovery.OthersCanChange(tool));
    void Allow(System.Security.AccessControl.FileSystemRights rights)
    {
        var security = folder.GetAccessControl();
        security.SetAccessRule(new(new System.Security.Principal.SecurityIdentifier("S-1-5-11"), rights, // anyone signed in
            System.Security.AccessControl.InheritanceFlags.ObjectInherit, System.Security.AccessControl.PropagationFlags.InheritOnly, System.Security.AccessControl.AccessControlType.Allow));
        folder.SetAccessControl(security);
    }
    Allow(System.Security.AccessControl.FileSystemRights.ReadAndExecute);
    Equal(false, Discovery.OthersCanChange(tool));
    Allow(System.Security.AccessControl.FileSystemRights.Modify); // the default on C:\
    Equal(true, Discovery.OthersCanChange(tool));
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

await Test("Start passes a changed port as an option, once", async () =>
{
    var script = Script("args.bat", "@echo %*\r\n");
    async Task<string> Options(string args, int port)
    {
        var tool = new Tool { Id = "args", Path = script, Args = args, Port = port, DefaultPort = 8000, Ports = PortMode.Args, PortArgs = "-p {port}" };
        await Start(tool).WaitForExitAsync();
        return File.ReadAllText(Runner.LogFile(tool)).Trim();
    }
    Equal("run -p 8123 --quiet", await Options("run -p 8000 --quiet", 8123));
    Equal("run -p 8123", await Options("run", 8123));
    Equal("run", await Options("run", 8000));
});

await Test("Start opens the changed port, and Stop closes it", async () =>
{
    var script = Script("server.ps1", """
        $ErrorActionPreference = 'Stop'
        $Port = 8000
        $server = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $Port)
        $server.Start()
        while ($true) { Start-Sleep 1 }
        """);
    // The launcher runs a copy in run\ID, so that folder marks the process as this tool's.
    var vm = new ToolVm(new() { Id = "test-server", Path = script, Port = 8000, Owner = @"\\run\\test-server\\", Ports = PortMode.Script }, new());
    Process process;
    int tries = 0;
    do // Another program can take the free port first. The server then ends, so try another port.
    {
        vm.SetPort(FreePort());
        process = Start(vm.Tool);
        await Until(() => Check(vm.Tool).Online || process.HasExited, "the server to open its port");
    } while (process.HasExited && ++tries < 5);
    Equal(true, Check(vm.Tool).Online);
    Equal(false, Check(vm.Tool).OnNetwork);
    await Runner.Stop(vm.Tool);
    Equal(false, Check(vm.Tool).Online);
    await Until(() => process.HasExited, "the server to end");
});

await Test("A stop script works while the tool is running", async () =>
{
    var flag = Path.Combine(temp, "stop-now");
    var tool = new Tool
    {
        Id = "scripted",
        Path = Script("start.ps1", $"'running'; while (-not (Test-Path '{flag}')) {{ Start-Sleep -Milliseconds 100 }}"),
        StopScript = Script("stop.bat", $"@echo stop> \"{flag}\"\r\n"),
    };
    var process = Start(tool);
    await Until(() => new FileInfo(Runner.LogFile(tool)) is { Exists: true, Length: > 0 }, "the tool to start");
    await Runner.Stop(tool);
    await Until(() => process.HasExited, "the tool to end");
});

await Test("A stop script that fails is reported", async () =>
{
    var ran = Path.Combine(temp, "stop-ran");
    var tool = new Tool { Id = "failing", Path = "unused", WorkDir = temp, StopScript = Script("fail.bat", $"@echo ran> \"{ran}\"\r\n@exit /b 3\r\n") };
    try { await Runner.Stop(tool); }
    catch (InvalidOperationException e) when (e.Message.StartsWith("The stop script failed"))
    {
        Equal(true, File.Exists(ran));
        return;
    }
    throw new Exception("Stop did not report the failure");
});

await Test("Opening a folder never means a script with the same name", () =>
{
    Equal(@"C:\tools\ComfyUI\", MainWindow.FolderPath(@"C:\tools\ComfyUI"));
    Equal(@"C:\", MainWindow.FolderPath(@"C:\"));
    return Task.CompletedTask;
});

await Test("Another program on the port is named and left running", async () =>
{
    using var other = new TcpListener(IPAddress.Loopback, 0);
    other.Start();
    var tool = new Tool { Id = "blocked", Port = ((IPEndPoint)other.LocalEndpoint).Port, Owner = "no-such-program" };
    var status = Check(tool);
    Equal(false, status.Online);
    Equal(Path.GetFileName(Environment.ProcessPath), status.PortTakenBy); // this test program holds the port
    await Runner.Stop(tool);
    using var client = new TcpClient();
    await client.ConnectAsync(IPAddress.Loopback, tool.Port);
});

await Test("A tool without a port is not mistaken for a program that has its folder open", async () =>
{
    var folder = Directory.CreateDirectory(Path.Combine(temp, "no port")).FullName;
    var tool = new Tool
    {
        Id = "no-port", WorkDir = folder, Owner = System.Text.RegularExpressions.Regex.Escape(folder),
        Path = Script(@"no port\start.ps1", "while ($true) { Start-Sleep 1 }"),
    };
    // Stands in for an editor: another program with the folder in its command line.
    var editor = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"Start-Sleep 60 # {folder}\"") { CreateNoWindow = true })!;
    started.Add(editor);
    await Until(() => Native.Processes().Values.Any(p => p.Pid == editor.Id && p.Command.Contains(folder)), "the other program");
    Equal(false, Check(tool).Online);
    var process = Start(tool);
    await Until(() => Check(tool).Online, "the tool to be seen");
    await Runner.Stop(tool);
    await Until(() => process.HasExited, "the tool to end");
    Equal(false, editor.HasExited);
});

await Test("A script copy knows its own folder, and Stop finds a server that does not name the tool", async () =>
{
    var folder = Directory.CreateDirectory(Path.Combine(temp, "Jos\u00e9's (tools)")).FullName;
    File.WriteAllText(Path.Combine(folder, "server.ps1"), """
        param($address, $port)
        $server = [Net.Sockets.TcpListener]::new([Net.IPAddress]$address, $port); $server.Start()
        while ($true) { Start-Sleep 1 }
        """);
    async Task Case(string id, string file, string text)
    {
        int port = FreePort();
        var tool = new Tool { Id = id, WorkDir = folder, Port = port, DefaultPort = port, Owner = "no-such-program", Lan = LanMode.Script,
            Path = Script(Path.Combine(folder, file), text.Replace("PORT", port.ToString())) };
        Equal(false, Runner.ScriptCopy(tool, lan: false) == tool.Path); // it has to be a copy, or this shows nothing
        var process = Start(tool);
        await Until(() => Check(tool).Online || process.HasExited, id + " to open its port");
        if (process.HasExited) throw new Exception(id + ": " + File.ReadAllText(Runner.LogFile(tool)));
        await Runner.Stop(tool);
        await Until(() => process.HasExited, id + " to end");
    }
    await Case("root-ps", "start.ps1", "$root = $PSScriptRoot\r\nSet-Location $PSScriptRoot\r\n# --host\r\n$list = '--host 0.0.0.0'\r\n& \"$root\\server.ps1\" 127.0.0.1 PORT\r\n");
    foreach (var (id, root) in new[] { ("root-path", "Split-Path -Parent $MyInvocation.MyCommand.Path"), ("root-def", "Split-Path $MyInvocation.MyCommand.Definition -Parent"), ("root-command", "Split-Path $PSCommandPath") })
        await Case(id, "start.ps1", $"$root = {root}\r\n$list = '--host 0.0.0.0'\r\n& \"$root\\server.ps1\" 127.0.0.1 PORT\r\n");
    await Case("root-bat", "start.bat", "@rem\r\n@set LIST=--host 0.0.0.0\r\n@powershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0server.ps1\" 127.0.0.1 PORT\r\n");
});

await Test("Sessions of a terminal tool are not counted, so Stop cannot close them", async () =>
{
    var session = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command Start-Sleep 60") { CreateNoWindow = true })!;
    started.Add(session);
    string Program() => Native.Processes().GetValueOrDefault(session.Id)?.Path ?? "";
    await Until(() => Program() != "", "the session");
    var tool = new Tool { Id = "session", Kind = Kind.Terminal, Path = Program() };
    Equal(0, Check(tool).Pids.Count);
    await Runner.Stop(tool);
    Equal(false, session.HasExited);
});

await Test("A script copy keeps the original's bytes", () =>
{
    foreach (var encoding in new[] { System.Text.Encoding.Latin1, new System.Text.UTF8Encoding(true), System.Text.Encoding.Unicode })
    {
        byte[] Bytes(string address) => [.. encoding.GetPreamble(), .. encoding.GetBytes($"# caf\u00e9\r\nserver.exe --host {address}\r\n")];
        var path = Path.Combine(temp, "bytes.ps1");
        File.WriteAllBytes(path, Bytes("127.0.0.1"));
        var copy = File.ReadAllBytes(Runner.ScriptCopy(new() { Id = "bytes", Path = path, Lan = LanMode.Script }, lan: true));
        Equal(Convert.ToHexString(Bytes("0.0.0.0")), Convert.ToHexString(copy));
    }
    return Task.CompletedTask;
});

await Test("A vLLM config with any address but this PC's counts as shared", () =>
{
    foreach (var (host, shared) in new[] { ("127.0.0.1", false), ("localhost", false), ("0.0.0.0", true), ("192.168.1.5", true), ("\"::\" # all", true), ("", true) })
    {
        Script("shared.yaml", $"host: {host}\nport: 8000\n");
        Equal((host, (bool?)shared), (host, Runner.ReadLan(new() { Path = Script("shared.bat", "vllm serve --config shared.yaml\r\n"), Lan = LanMode.Script })));
    }
    return Task.CompletedTask;
});

await Test("Only addresses that a script really uses count, and Local only changes every shared one", () =>
{
    void Case(string file, string text, bool? shared, string? off, string? on)
    {
        bool ps = file == "ps1";
        Equal((text, shared), (text, LaunchScript.Shares(LaunchScript.Code(text, ps), default)));
        Equal((text, off), (text, LaunchScript.SetHost(text, ps, lan: false)));
        Equal((text, on), (text, LaunchScript.SetHost(text, ps, lan: true)));
    }
    Case("bat", "x --host 127.0.0.1 --host ::", true, "x --host 127.0.0.1 --host 127.0.0.1", "x --host 127.0.0.1 --host ::");
    Case("bat", "x --host 0.0.0.0 --host 127.0.0.1", false, "x --host 127.0.0.1 --host 127.0.0.1", "x --host 0.0.0.0 --host 0.0.0.0"); // the last one counts
    Case("bat", "x --host 192.168.1.5", true, "x --host 127.0.0.1", "x --host 192.168.1.5");
    Case("bat", "x ^\r\n --host ^\r\n 0.0.0.0", true, "x ^\r\n --host ^\r\n 127.0.0.1", "x ^\r\n --host ^\r\n 0.0.0.0");
    Case("ps1", "& x @('--host',\r\n '0.0.0.0',\r\n '--port', '80')", true, "& x @('--host',\r\n '127.0.0.1',\r\n '--port', '80')", "& x @('--host',\r\n '0.0.0.0',\r\n '--port', '80')");
    Case("ps1", "x \"--host=0.0.0.0\"", true, "x \"--host=127.0.0.1\"", "x \"--host=0.0.0.0\"");
    // A second server that is meant to stay private does.
    Case("bat", "back --host 127.0.0.1\r\nfront --host 0.0.0.0", true, "back --host 127.0.0.1\r\nfront --host 127.0.0.1", "back --host 127.0.0.1\r\nfront --host 0.0.0.0");
    foreach (var text in new[] { "<#\r\n--host 127.0.0.1\r\n#>\r\nx", "x # --host 127.0.0.1", "Write-Host \"use --host 127.0.0.1\"", "x --host $address" }) Case("ps1", text, null, null, null);
    foreach (var text in new[] { "rem --host 127.0.0.1", "x & rem --host 127.0.0.1", "@echo use --host 127.0.0.1", ":: --host 127.0.0.1" }) Case("bat", text, null, null, null);
    return Task.CompletedTask;
});

await Test("Only the tool's own port changes", () =>
{
    Equal("a --port 81\r\nb --port 9000", LaunchScript.SetPort("a --port 81\r\nb --port 80", false, 80, 9000));
    Equal("$Port = 9000\r\n# --port 80", LaunchScript.SetPort("$Port = 80\r\n# --port 80", true, 80, 9000));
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
    card.Prefs.Trusted = true;
    config.Save();

    config = Config.Load();
    config.Folders.Insert(0, Path.GetDirectoryName(clone)!); // the search now meets the clone first
    Equal((id, true, true), (Card(mine, config).Tool.Id, Card(mine, config).LanWanted, Card(mine, config).Trusted));
    var other = Card(clone, config);
    Equal((false, false, false), (other.Tool.Id == id, other.LanWanted, other.Trusted));
    Equal(false, other.Name == Card(mine, config).Name);

    // When the tool moved, its settings come along, except that the new place was never trusted.
    Directory.Delete(mine, true);
    Equal((id, true, false), (Card(clone, config).Tool.Id, Card(clone, config).LanWanted, Card(clone, config).Trusted));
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
    bool Match(string text) => System.Text.RegularExpressions.Regex.IsMatch(text, Discovery.Inside(@"C:\Tool"), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    foreach (var text in new[] { @"C:\tool\server.exe", "python C:/Tool/server.py", "serve \"C:\\Tool\" -x", @"serve C:\Tool --port 80", @"serve C:\Tool" }) Equal((text, true), (text, Match(text)));
    foreach (var text in new[] { @"C:\Tool-old\server.exe", @"C:\Tool - Copy\server.exe", @"C:\Tool (2)\server.exe", @"C:\Tools\server.exe", @"C:\Tool.bak\x" }) Equal((text, false), (text, Match(text)));
    Equal(true, System.Text.RegularExpressions.Regex.IsMatch(@"D:\server.exe", Discovery.Inside(@"D:\")));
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

await Test("Only a newer release with an installer for this processor is an update", () =>
{
    const string json = """{"tag_name":"v1.10.0","assets":[{"name":"N1XLaunchDev-1.10.0-arm64-setup.exe","browser_download_url":"a","digest":"sha256:1"},{"name":"N1XLaunchDev-1.10.0-x64-setup.exe","browser_download_url":"b","digest":"sha256:2"}]}""";
    Equal(new Update("1.10.0", "b", "sha256:2"), Update.Read(json, "1.9.0", "x64"));
    Equal(new Update("1.10.0", "a", "sha256:1"), Update.Read(json, "1.10.0-beta.1", "arm64"));
    foreach (var current in new[] { "1.10.0", "1.11.0", "2.0.0", "1.11.0-beta.1" }) Equal(null, Update.Read(json, current, "x64"));
    try { Update.Read(json, "1.9.0", "x86"); } catch (InvalidDataException) { return Task.CompletedTask; }
    throw new Exception("A missing installer was not noticed");
});

await Test("A beta is updated to the newest beta or full release", () =>
{
    static string Json(params string[] versions) => "[" + string.Join(",", versions.Select(v =>
        $$"""{"tag_name":"v{{v}}","assets":[{"name":"N1XLaunchDev-{{v}}-x64-setup.exe","browser_download_url":"a","digest":"b"}]}""")) + "]";
    void Finds(string? expected, string current, params string[] versions) => Equal(expected, Update.Read(Json(versions), current, "x64")?.Version);
    Finds("1.1.0-beta.10", "1.1.0-beta.2", "1.0.0", "1.1.0-beta.10", "1.1.0-beta.9", "nightly");
    Finds("1.1.0", "1.1.0-beta.2", "1.1.0-beta.3", "1.1.0", "1.1.0-beta.10");
    Finds("1.2.0-beta.1", "1.1.0-beta.2", "1.1.0", "1.2.0-beta.1");
    Finds(null, "1.1.0-beta.10", "1.1.0-beta.10", "1.1.0-beta.9", "1.0.0");
    Finds(null, "1.1.0-beta.1");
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

await Test("A script from the internet is noticed", () =>
{
    var tool = new Tool { Path = Script("downloaded.bat", "@echo hi\r\n") };
    Equal(null, Discovery.Doubt(tool));
    File.WriteAllText(tool.Path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
    Equal(true, Discovery.Doubt(tool)?.Contains("downloaded from the internet"));
    return Task.CompletedTask;
});

await Test("OLLAMA_HOST is read the way Ollama reads it", () =>
{
    foreach (var (value, shared, port) in new (string?, bool, int)[] { (null, false, 11434), ("", false, 11434), ("127.0.0.1", false, 11434), ("localhost:9000", false, 9000), ("0.0.0.0", true, 11434),
        (":11434", true, 11434), ("0.0.0.0:9000", true, 9000), ("http://192.168.1.5", true, 80), ("https://127.0.0.1", false, 443), ("[::1]:9000", false, 9000), ("[::]", true, 11434), ("::1", false, 11434), ("http://0.0.0.0:9000/path", true, 9000) })
        Equal((value, shared, port), (value, Discovery.OllamaHost(value).Shared, Discovery.OllamaHost(value).Port));
    return Task.CompletedTask;
});

await Test("A program planted next to a script does not run in place of Windows' own", async () =>
{
    var folder = Directory.CreateDirectory(Path.Combine(temp, "planted")).FullName;
    foreach (var name in new[] { "powershell.exe", "cmd.exe" }) File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), Path.Combine(folder, name));
    var tool = new Tool { Id = "planted", WorkDir = folder, Path = Script(@"planted\start.ps1", "'the real script'") };
    await Start(tool).WaitForExitAsync();
    Equal("the real script", File.ReadAllText(Runner.LogFile(tool)).Trim());
});

await Test("Stop leaves the program that a tool was started from, such as Explorer", async () =>
{
    var folder = Directory.CreateDirectory(Path.Combine(temp, "stopped", "tool")).FullName;
    int port = FreePort();
    File.WriteAllText(Path.Combine(folder, "server.ps1"), $"$s = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, {port}); $s.Start(); while ($true) {{ Start-Sleep 1 }}");
    File.WriteAllText(Path.Combine(folder, "start.bat"), $"@rem llama.cpp, --port {port}\r\n@if \"%OPEN%\"==\"1\" explorer.exe \"http://localhost:{port}\"\r\n@powershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0server.ps1\"\r\n@ping -n 60 127.0.0.1 >nul\r\n");
    // Stands in for Explorer. It does not name the folder, but the script names it.
    var parent = Path.Combine(temp, "stopped", "explorer.exe");
    File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), parent);
    var explorer = Process.Start(new ProcessStartInfo(parent, "/d /c start.bat") { WorkingDirectory = folder, CreateNoWindow = true })!;
    started.Add(explorer);
    var tool = Discovery.Scan(new() { Folders = { Path.GetDirectoryName(folder)! } }).Single(t => t.WorkDir == folder);
    await Until(() => Check(tool).Online, "the server to open its port");
    await Runner.Stop(tool);
    Equal(false, Check(tool).Online);
    await Task.Delay(500);
    Equal(false, explorer.HasExited);
});

await Test("Stop leaves the browser that a tool opened, and ends the rest of what it started", async () =>
{
    var folder = Directory.CreateDirectory(Path.Combine(temp, "opens browser")).FullName;
    // Copies of ping stand in for the user's browser, a browser that the tool uses by itself, and another helper.
    string browser = Path.Combine(temp, "browser.exe"), helper = Path.Combine(folder, "helper.exe");
    foreach (var file in new[] { browser, helper }) File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), file);
    int port = FreePort();
    var tool = new Tool { Id = "opens-browser", WorkDir = folder, Port = port, DefaultPort = port, Path = Script(@"opens browser\start.ps1", $$"""
        foreach ($p in '{{browser}}', '{{helper}}') { (Start-Process $p '-n 60 127.0.0.1' -PassThru -WindowStyle Hidden).Id | Out-File -Append pids.txt }
        $s = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, {{port}}); $s.Start(); while ($true) { Start-Sleep 1 }
        """) };
    Runner.Browser = browser;
    Start(tool);
    await Until(() => Check(tool).Online, "the tool");
    var pids = File.ReadAllLines(Path.Combine(folder, "pids.txt")).Select(int.Parse).ToList();
    foreach (var pid in pids) started.Add(Process.GetProcessById(pid));
    await Runner.Stop(tool);
    await Until(() => started[^1].HasExited, "the helper to end");
    Equal(false, started[^2].HasExited);
});

await Test("Stop ends a server that its script would start again", async () =>
{
    var folder = Directory.CreateDirectory(Path.Combine(temp, "restarts")).FullName;
    int port = FreePort();
    File.WriteAllText(Path.Combine(folder, "server.ps1"), $"$s = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, {port}); $s.Start(); while ($true) {{ Start-Sleep 1 }}");
    var tool = new Tool { Id = "restarts", WorkDir = folder, Port = port, DefaultPort = port, Owner = Discovery.Inside(folder),
        Path = Script(@"restarts\start.bat", "@powershell -NoProfile -Command \"while ($true) { powershell -NoProfile -ExecutionPolicy Bypass -File server.ps1 }\"\r\n") };
    var process = Start(tool);
    await Until(() => Check(tool).Online, "the server");
    await Runner.Stop(tool);
    await Until(() => process.HasExited, "the script to end");
    await Task.Delay(1500);
    Equal(false, Check(tool).Online);
});

await Test("Of two tools with the same program and port, only the one that runs is online", async () =>
{
    int port = FreePort();
    Tool Make(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(temp, name)).FullName;
        // The server itself does not name the folder it came from.
        File.WriteAllText(Path.Combine(folder, "server.ps1"), $"$s = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, {port}); $s.Start(); while ($true) {{ Start-Sleep 1 }}");
        return new() { Id = name, Name = name, WorkDir = folder, Port = port, DefaultPort = port, Owner = Discovery.Inside(folder), Programs = ["powershell.exe"],
            Path = Script(Path.Combine(folder, "start.bat"), "@powershell -NoProfile -ExecutionPolicy Bypass -File server.ps1\r\n") };
    }
    var tools = new[] { Make("model-a"), Make("model-b") };
    List<Status> All() => Runner.Check(tools, Native.Listeners(), Native.Processes());
    async Task Case(Process process)
    {
        await Until(() => All()[1].Online || process.HasExited, "the second tool");
        Equal((false, true), (All()[0].Online, All()[1].Online));
        await Runner.Stop(tools[1]);
        await Until(() => process.HasExited, "the server to end");
    }
    await Case(Start(tools[1]));
    var byHand = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{tools[1].Path}\"") { WorkingDirectory = tools[1].WorkDir, CreateNoWindow = true })!;
    started.Add(byHand);
    await Case(byHand);
});

await Test("Stop does not end an app that still shows a window, such as a question about unsaved work", async () =>
{
    if (!Environment.UserInteractive) { Console.WriteLine("      skipped: there is no desktop to show a window on"); return; }
    // A window that does not close when asked. Minimised, so that it stays out of the way.
    var tool = new Tool { Id = "unsaved", Name = "Unsaved", Kind = Kind.App, Custom = true, Path = Script("unsaved.ps1", """
        Add-Type -AssemblyName System.Windows.Forms
        $form = [Windows.Forms.Form]@{ Text = 'N1XLaunch test'; WindowState = 'Minimized' }
        $form.add_FormClosing({ $_.Cancel = $true })
        $null = $form.ShowDialog()
        """) };
    var app = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{tool.Path}\"") { CreateNoWindow = true })!;
    started.Add(app);
    await Until(() => { app.Refresh(); return app.MainWindowTitle == "N1XLaunch test"; }, "the window");
    Equal(1, Check(tool).Pids.Count);
    string? problem = null;
    try { await Runner.Stop(tool); }
    catch (InvalidOperationException e) { problem = e.Message; }
    Equal((false, true), (app.HasExited, problem?.StartsWith("Unsaved is still open")));
});

await Test("A stop script that never ends is reported", async () =>
{
    var flag = Path.Combine(temp, "end-it");
    var tool = new Tool { Id = "endless", Path = "unused", WorkDir = temp, StopScript = Script("endless.bat", $":again\r\n@if exist \"{flag}\" exit /b\r\n@ping -n 2 127.0.0.1 >nul\r\n@goto again\r\n") };
    var limit = Runner.StopLimit;
    Runner.StopLimit = TimeSpan.FromSeconds(1);
    try { await Runner.Stop(tool); throw new Exception("Stop did not give up"); }
    catch (InvalidOperationException e) { Equal(true, e.Message.StartsWith("The stop script is still busy")); }
    finally { Runner.StopLimit = limit; File.WriteAllText(flag, ""); }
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

foreach (var p in started) if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(); }
for (int i = 0; ; i++) // a log can stay locked for a moment
    try { Directory.Delete(temp, true); break; }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (i == 10) break; await Task.Delay(300); }
Console.WriteLine(failed == 0 ? "All tests passed." : $"{failed} failed.");
return failed;

async Task Test(string name, Func<Task> run)
{
    try { await run(); Console.WriteLine("ok    " + name); }
    catch (Exception e) { failed++; Console.WriteLine($"FAIL  {name}\n      {e.Message}"); }
}

static void Equal<T>(T expected, T actual)
{
    if (!Equals(expected, actual)) throw new Exception($"expected {expected?.ToString() ?? "nothing"}, got {actual?.ToString() ?? "nothing"}");
}

string Script(string name, string text)
{
    var file = Path.Combine(temp, name);
    File.WriteAllText(file, text);
    return file;
}

Process Start(Tool tool)
{
    var p = Runner.Start(tool, lan: false)!;
    started.Add(p);
    return p;
}

static Status Check(Tool tool) => Runner.Check(tool, Native.Listeners(), Native.Processes());

static int FreePort()
{
    using var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    return ((IPEndPoint)l.LocalEndpoint).Port;
}

static async Task Until(Func<bool> done, string what)
{
    for (var t = Stopwatch.StartNew(); !done(); await Task.Delay(100))
        if (t.Elapsed.TotalSeconds > 20) throw new Exception("Gave up waiting for " + what);
}
