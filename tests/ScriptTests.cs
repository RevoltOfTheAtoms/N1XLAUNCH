using System.IO;
using static N1XLaunch.Tests.Helpers;

namespace N1XLaunch.Tests;

/// <summary>The address and port in launch scripts, and the changed copies.</summary>
static class ScriptTests
{
    public static async Task Run()
    {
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
                Equal(shared, ToolSettings.ReadLan(tool));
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
            bool? Lan(string path) => ToolSettings.ReadLan(new() { Path = Script("vllm.bat", $"vllm serve --config \"{path}\"\r\n"), Lan = LanMode.Script });
            Equal(true, Lan("model.yaml"));
            Equal(false, Lan(@"\\?\" + config));
            Equal(false, Lan("//?/" + config));
            return Task.CompletedTask;
        });

        await Test("Editing a found tool does not read a script that is too big", () =>
        {
            var normal = Script("takes.bat", "@echo %*\r\n");
            var big = Script("takes-big.bat", "@echo %*\r\n" + new string('x', Files.MaxSize));
            Equal((true, false, true), (MainWindow.TakesArgs(normal, found: true), MainWindow.TakesArgs(big, found: true), MainWindow.TakesArgs(big, found: false)));
            Equal(false, MainWindow.TakesArgs(Script("ignores.bat", "@echo hi\r\n"), found: true));
            Equal(true, MainWindow.TakesArgs(Script("takes.ps1", ""), found: true));
            return Task.CompletedTask;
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
                Equal((host, (bool?)shared), (host, ToolSettings.ReadLan(new() { Path = Script("shared.bat", "vllm serve --config shared.yaml\r\n"), Lan = LanMode.Script })));
            }
            return Task.CompletedTask;
        });

        await Test("A vLLM profile can be a link to a file on this PC, but not to another computer, in a linked folder or too big", () =>
        {
            var configs = Directory.CreateDirectory(Path.Combine(temp, "configs", "more")).Parent!.FullName;
            Directory.CreateDirectory(Path.Combine(temp, "elsewhere"));
            Script(@"elsewhere\other.yaml", "host: 0.0.0.0\n");
            Script(@"configs\more\normal.yaml", "host: 127.0.0.1\n");
            Script(@"configs\no-host.yaml", "port: 8000\n");
            Script(@"configs\big.yaml", "host: 0.0.0.0\n" + new string('#', Files.MaxSize));
            try { File.CreateSymbolicLink(Path.Combine(configs, "link.yaml"), @"..\elsewhere\other.yaml"); }
            catch (IOException) { Console.WriteLine("      skipped: making links needs Developer Mode or an administrator"); return Task.CompletedTask; }
            Directory.CreateSymbolicLink(Path.Combine(configs, "linked"), @"..\elsewhere");
            File.CreateSymbolicLink(Path.Combine(configs, "remote.yaml"), @"\\n1x.invalid\share\x.yaml");
            Equal(@"link.yaml|more\normal.yaml", string.Join("|", ToolSettings.VllmProfiles(configs).Select(f => Path.GetRelativePath(configs, f))));
            return Task.CompletedTask;
        });

        await Test("Several settings files are all changed, or none", () =>
        {
            string one = Script("one.yaml", "\uFEFFport: 1\n"), two = Script("two.yaml", "port: 1\n");
            var before = Convert.ToHexString(File.ReadAllBytes(one));
            File.SetAttributes(two, FileAttributes.ReadOnly);
            var refused = false;
            try { ToolSettings.ChangeAll([one, two], text => text.Replace("1", "2")); }
            catch (UnauthorizedAccessException) { refused = true; }
            Equal((true, before, "port: 1\n"), (refused, Convert.ToHexString(File.ReadAllBytes(one)), File.ReadAllText(two)));
            File.SetAttributes(two, FileAttributes.Normal);
            ToolSettings.ChangeAll([one, two], text => text.Replace("1", "2"));
            Equal(("port: 2\n", "port: 2\n"), (File.ReadAllText(one), File.ReadAllText(two)));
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
            // A # in a text is no comment, also when that text is in code in another text.
            Case("ps1", "\"$(Get-X \"b # c\")\"; x --host 0.0.0.0", true, "\"$(Get-X \"b # c\")\"; x --host 127.0.0.1", "\"$(Get-X \"b # c\")\"; x --host 0.0.0.0");
            Case("ps1", "\"$((1) + \"$(\"# d\")\") # e\"; x --host 0.0.0.0 # --host 127.0.0.1", true, "\"$((1) + \"$(\"# d\")\") # e\"; x --host 127.0.0.1 # --host 127.0.0.1", "\"$((1) + \"$(\"# d\")\") # e\"; x --host 0.0.0.0 # --host 127.0.0.1");
            Case("ps1", "\"a `$(b\" # --host 127.0.0.1", null, null, null);
            Case("ps1", "\"$$(\" # --host 127.0.0.1", null, null, null);
            Case("ps1", "@\"\r\n$(x --host 0.0.0.0)\r\n\"@", true, "@\"\r\n$(x --host 127.0.0.1)\r\n\"@", "@\"\r\n$(x --host 0.0.0.0)\r\n\"@");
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
    }
}
