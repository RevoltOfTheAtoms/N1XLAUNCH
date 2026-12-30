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
