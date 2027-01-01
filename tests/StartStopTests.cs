using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using static N1XLaunch.Tests.Helpers;

namespace N1XLaunch.Tests;

/// <summary>Starting, checking and stopping real processes.</summary>
static class StartStopTests
{
    public static async Task Run()
    {
        await Test("Start passes a changed port as an option, once", async () =>
        {
            var output = Path.Combine(temp, "args.txt");
            var script = Script("args.bat", $"@> \"{output}\" echo %*\r\n");
            async Task<string> Options(string args, int port)
            {
                var tool = new Tool { Id = "args", Path = script, Args = args, Port = port, DefaultPort = 8000, Ports = PortMode.Args, PortArgs = "-p {port}" };
                await Start(tool).WaitForExitAsync();
                return File.ReadAllText(output).Trim();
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
            string flag = Path.Combine(temp, "stop-now"), running = Path.Combine(temp, "running");
            var tool = new Tool
            {
                Id = "scripted",
                Path = Script("start.ps1", $"'' > '{running}'; while (-not (Test-Path '{flag}')) {{ Start-Sleep -Milliseconds 100 }}"),
                StopScript = Script("stop.bat", $"@echo stop> \"{flag}\"\r\n"),
            };
            var process = Start(tool);
            await Until(() => File.Exists(running), "the tool to start");
            await Runner.Stop(tool);
            await Until(() => process.HasExited, "the tool to end");
        });

        await Test("Nothing that a tool or its stop script prints is saved", async () =>
        {
            var data = Directory.CreateDirectory(Config.Dir).FullName;
            string[] Files() => [.. Directory.GetFiles(data, "*", SearchOption.AllDirectories).Order()];
            var before = Files();
            var ran = Path.Combine(temp, "printed");
            var print = $"@echo private chat\r\n@echo private chat 1>&2\r\n@echo x>> \"{ran}\"\r\n";
            var tool = new Tool { Id = "private", Path = Script("private.bat", print), StopScript = Script("private-stop.bat", print) };
            await Start(tool).WaitForExitAsync();
            await Runner.Stop(tool);
            Equal(2, File.ReadAllLines(ran).Length); // both really ran
            Equal(string.Join("\n", before), string.Join("\n", Files()));
            foreach (var file in Files()) Equal((file, false), (file, File.ReadAllText(file).Contains("private chat")));
        });

        await Test("What a tool prints is saved when the user wants it, and deleted when not any more", async () =>
        {
            var tool = new Tool { Id = "logged", Path = Script("logged.bat", "@echo %1\r\n@echo problem 1>&2\r\n@ping -n 60 127.0.0.1 > nul\r\n"), StopScript = Script("logged-stop.bat", "@echo bye\r\n") };
            var log = Runner.LogFile(tool);
            string Saved() { using var r = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return r.ReadToEnd(); }
            foreach (var word in new[] { "first", "second" }) // each start replaces the file
            {
                tool.Args = word;
                var process = Runner.Start(tool, lan: false, saveLog: true)!;
                started.Add(process);
                await Until(() => File.Exists(log) && Saved().Contains(word) && Saved().Contains("problem"), "the log");
                Equal(word + " problem", string.Join(" ", Saved().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
                Equal(true, Check(tool).Online);
                await Runner.Stop(tool);
                Runner.End(process.Id);
                await process.WaitForExitAsync();
            }
            Runner.DeleteLogs(["logged"]);
            Equal(false, Saved().Contains("bye"));
            await Until(() => { Runner.DeleteLogs([]); return !File.Exists(log); }, "the log to go");
        });

        await Test("A tool starts while its log is still in use", async () =>
        {
            var ran = Path.Combine(temp, "ran-unlogged");
            var tool = new Tool { Id = "in-use", Path = Script("in-use.bat", $"@echo x> \"{ran}\"\r\n") };
            var log = Runner.LogFile(tool);
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            using (new FileStream(log, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                var process = Runner.Start(tool, lan: false, saveLog: true)!;
                started.Add(process);
                await process.WaitForExitAsync();
            }
            Equal(true, File.Exists(ran));
            Runner.DeleteLogs([]);
        });

        await Test("A tool that the original N1XLaunch started is recognised", async () =>
        {
            Tool Make(string id) => new() { Id = id, Path = Script("by-original.bat", "@ping -n 60 127.0.0.1\r\n") };
            var mark = $"set \"N1XLAUNCH_TOOL={Config.Original}\\by-original\"";
            var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /s /c \"{mark}&ping -n 60 127.0.0.1 > nul\"") { CreateNoWindow = true })!;
            started.Add(process);
            await Until(() => Check(Make("by-original")).Online, "the tool");
            Equal(false, Check(Make("by-orig")).Online);
            await Runner.Stop(Make("by-original"));
            await Until(() => process.HasExited, "the tool to end");
        });

        await Test("Logs from older versions are deleted, and a tool that still writes one is recognised", async () =>
        {
            var logs = Directory.CreateDirectory(Path.Combine(Config.Dir, "logs")).FullName;
            foreach (var name in new[] { "tool.log", "tool.stop.log", "mine.txt" }) File.WriteAllText(Path.Combine(logs, name), "private chat");
            var tool = new Tool { Id = "older", Path = Script("older.bat", "@ping -n 60 127.0.0.1\r\n") };
            var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{tool.Path}\" > \"{logs}\\older.log\" 2>&1 < nul\"") { CreateNoWindow = true })!;
            started.Add(process);
            await Until(() => File.Exists(Path.Combine(logs, "older.log")) && Check(tool).Online, "the older tool");
            Runner.DeleteLogs([]);
            Equal("mine.txt, older.log", string.Join(", ", Directory.GetFiles(logs).Select(Path.GetFileName).Order())); // one is not the launcher's, one is in use
            await Runner.Stop(tool);
            await Until(() => process.HasExited, "the older tool to end");
            File.Delete(Path.Combine(logs, "mine.txt"));
            await Until(() => { Runner.DeleteLogs([]); return !Directory.Exists(logs); }, "the folder to go");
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
                if (process.HasExited) throw new Exception($"{id} ended with code {process.ExitCode}");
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

        await Test("A program planted next to a script does not run in place of Windows' own", async () =>
        {
            var folder = Directory.CreateDirectory(Path.Combine(temp, "planted")).FullName;
            foreach (var name in new[] { "powershell.exe", "cmd.exe" }) File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), Path.Combine(folder, name));
            var tool = new Tool { Id = "planted", WorkDir = folder, Path = Script(@"planted\start.ps1", "'the real script' > ran.txt") };
            await Start(tool).WaitForExitAsync();
            Equal("the real script", File.ReadAllText(Path.Combine(folder, "ran.txt")).Trim());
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
            var tool = new Tool { Id = "restarts", WorkDir = folder, Port = port, DefaultPort = port, Owner = Tool.Inside(folder),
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
                return new() { Id = name, Name = name, WorkDir = folder, Port = port, DefaultPort = port, Owner = Tool.Inside(folder), Programs = ["powershell.exe"],
                    Path = Script(Path.Combine(folder, "start.bat"), "@powershell -NoProfile -ExecutionPolicy Bypass -File server.ps1\r\n") };
            }
            var tools = new[] { Make("model-a"), Make("model-b") };
            List<Status> All() => Checker.Check(tools, Native.Listeners(), Native.Processes());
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

        await Test("Show brings back the window of a running tool, and does not start it again", async () =>
        {
            if (!Environment.UserInteractive) { Console.WriteLine("      skipped: there is no desktop to show a window on"); return; }
            // The title says whether the window is minimised. It is see-through, so that nobody is disturbed by it.
            var script = Script("window.ps1", """
                Add-Type -AssemblyName System.Windows.Forms
                $form = [Windows.Forms.Form]@{ Text = 'Minimized'; WindowState = 'Minimized'; Opacity = 0 }
                $form.add_Resize({ $form.Text = "$($form.WindowState)" })
                # An overlay above it, which must not be taken for the window.
                $over = [Windows.Forms.Form]@{ Text = 'Overlay'; FormBorderStyle = 'FixedToolWindow'; ShowInTaskbar = $false; TopMost = $true; Opacity = 0 }
                $form.add_Shown({ $over.Show() })
                $null = $form.ShowDialog()
                """);
            // The window belongs to a program that the tool started, as with most scripts.
            var tool = new Tool { Id = "window", Kind = Kind.App, Custom = true, Path = Script("window.bat", $"@powershell -NoProfile -ExecutionPolicy Bypass -File \"{script}\"\r\n") };
            Equal(false, Runner.Show(tool)); // it does not run yet
            var app = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{tool.Path}\"") { CreateNoWindow = true })!;
            started.Add(app);
            string Title() => Native.Processes().Values.Where(p => p.Parent == app.Id && p.Name == "powershell.exe")
                .Select(p => { try { using var w = Process.GetProcessById(p.Pid); return w.MainWindowTitle; } catch (ArgumentException) { return ""; } }).FirstOrDefault() ?? "";
            await Until(() => Title() == "Minimized", "the window");
            Equal(true, Runner.Show(tool));
            await Until(() => Title() == "Normal", "the window to come back");
            // The user's browser is not part of a tool that started it, but it can be a tool by itself.
            Runner.Browser = Native.PowerShell;
            try { Equal((false, true), (Runner.Show(tool), Runner.Show(new Tool { Id = "browser", Kind = Kind.App, Custom = true, Path = script }))); }
            finally { Runner.Browser = null; }
            Equal(1, Check(tool).Pids.Count);
            await Runner.Stop(tool);
        });

        await Test("Show says so when a running tool has no window", async () =>
        {
            var tool = new Tool { Id = "windowless", Path = Script("windowless.bat", "@ping -n 60 127.0.0.1 > nul\r\n") };
            Start(tool);
            await Until(() => Check(tool).Online, "the tool");
            Equal(false, Runner.Show(tool));
            await Runner.Stop(tool);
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
    }
}
