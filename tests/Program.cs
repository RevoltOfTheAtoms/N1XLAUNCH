// Start, stop and port tests with real processes. Run: dotnet run --project tests
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using N1XLaunch;

var temp = Directory.CreateTempSubdirectory("n1x-").FullName;
Environment.SetEnvironmentVariable("N1XLAUNCH_DATA", Path.Combine(temp, "data")); // before Config is first used
var started = new List<Process>();
int failed = 0;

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
    Equal((Kind.Server, @"C:\new", @"C:\\new", "", LanMode.Args), (tool.Kind, tool.WorkDir, tool.Owner, tool.Process, tool.Lan));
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
    Case(" --cpu", false, " --listen 127.0.0.1 --cpu");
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
        var process = Start(tool);
        await Until(() => Check(tool).Online || process.HasExited, id + " to open its port");
        if (process.HasExited) throw new Exception(id + ": " + File.ReadAllText(Runner.LogFile(tool)));
        await Runner.Stop(tool);
        await Until(() => process.HasExited, id + " to end");
    }
    await Case("root-ps", "start.ps1", "$root = $PSScriptRoot\r\nSet-Location $PSScriptRoot\r\n# --host\r\n$list = '--host 127.0.0.1'\r\n& \"$root\\server.ps1\" 127.0.0.1 PORT\r\n");
    await Case("root-bat", "start.bat", "@rem\r\n@set LIST=--host 127.0.0.1\r\n@powershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0server.ps1\" 127.0.0.1 PORT\r\n");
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

foreach (var p in started) if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(); }
try { Directory.Delete(temp, true); } catch (IOException) { } // a log can stay locked for a moment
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
