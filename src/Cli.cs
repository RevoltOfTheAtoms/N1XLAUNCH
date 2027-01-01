namespace N1XLaunch;

/// <summary>The commands for testing. docs/development.md lists them. Pipe the output to see it.</summary>
public static class Cli
{
    public static bool Has(string[] args) =>
        args.Length > 0 && args[0] is "--scan" or "--info" or "--start" or "--stop" or "--lan" or "--port" or "--signin";

    /// <summary>Runs one command and returns the exit code.</summary>
    public static async Task<int> Run(string[] args)
    {
        int code = 0;
        try { await Command(args); }
        catch (Exception x)
        {
            Console.WriteLine("ERROR " + x.Message);
            code = 1;
        }
        Console.Out.Flush();
        return code;
    }

    static async Task Command(string[] args)
    {
        if (args[0] == "--signin")
        {
            SignIn.Set(On(args[1]));
            Console.WriteLine("ok");
            return;
        }
        var config = Config.Load();
        var vms = Discovery.Scan(config).Select(t => new ToolVm(t, config)).ToList();
        if (args[0] == "--info") { PrintInfo(vms); return; }
        if (args[0] == "--scan") { PrintTools(vms); return; }

        var vm = vms.FirstOrDefault(v => v.Tool.Id == args[1]) ?? throw new ArgumentException("No tool called " + args[1]);
        switch (args[0])
        {
            case "--start":
                if (!vm.Trusted && Trust.Doubt(vm.Tool, start: true, stop: !vm.StopTrusted) is { } doubt)
                    throw new InvalidOperationException(doubt + " To start it anyway, use its card in the launcher once.");
                Runner.Start(vm.Tool, vm.LanWanted, vm.SavesLog)?.Dispose();
                break;
            case "--stop":
                if (!vm.StopTrusted && Trust.Doubt(vm.Tool, start: false, stop: true) is { } stopDoubt)
                    throw new InvalidOperationException(stopDoubt + " To stop it anyway, use its card in the launcher once.");
                await Runner.Stop(vm.Tool);
                break;
            case "--lan":
                if (!vm.CanLan) throw new InvalidOperationException($"{vm.Name} cannot be shared from here.");
                vm.SetLan(On(args[2]));
                config.Save();
                break;
            case "--port":
                if (!vm.Tool.CanSetPort) throw new InvalidOperationException($"The port of {vm.Name} cannot be changed from here.");
                if (Tool.ParsePort(args[2]) is not { } port) throw new ArgumentException("The port must be from 1 to 65535.");
                vm.SetPort(port);
                config.Save();
                break;
        }
        Console.WriteLine("ok");
    }

    static bool On(string text) => text switch { "on" => true, "off" => false, _ => throw new ArgumentException("Use on or off.") };

    static void PrintInfo(List<ToolVm> vms)
    {
        var listeners = Native.Listeners();
        var procs = Native.Processes();
        foreach (var vm in vms)
        {
            Console.WriteLine("== " + vm.Name);
            var status = Checker.Check(vm.Tool, listeners, procs);
            foreach (var (label, value) in Info.For(vm.Tool, status, vm.LanWanted).Rows)
                Console.WriteLine($"   {label}: {value.Replace("\n", " ; ")}");
        }
    }

    static void PrintTools(List<ToolVm> vms)
    {
        var all = Checker.Check(vms.Select(v => v.Tool).ToList(), Native.Listeners(), Native.Processes());
        foreach (var (vm, status) in vms.Zip(all))
        {
            var t = vm.Tool;
            var port = t.Port > 0 ? t.Port.ToString() : "";
            var online = status.Online ? "online" : "offline";
            var holder = status.PortTakenBy != "" ? "port held by " + status.PortTakenBy : "";
            Console.WriteLine($"{t.Id,-22}{t.Kind,-9}{port,-6}{online,-8} network={status.OnNetwork,-6}" +
                $"lan={t.Lan}:{vm.LanWanted,-6}{holder} pids={string.Join(",", status.Pids)} {t.Path}");
        }
    }
}
