using System.IO;
using System.Windows;

namespace N1XLaunch;

public partial class App : Application
{
    /// <summary>This version is installed next to the original N1XLaunch, so nothing that Windows keeps by name may be shared.</summary>
    public const string Id = "N1XLaunchDev", Title = "N1XLaunch Dev";
    static Mutex? _single;
    static EventWaitHandle? _key, _open;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var a = e.Args;
        if (a.Length > 0 && a[0] is "--scan" or "--info" or "--start" or "--stop" or "--lan" or "--port" or "--signin")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = 0;
            try { await Cli(a); } catch (Exception x) { Console.WriteLine("ERROR " + x.Message); code = 1; }
            Console.Out.Flush();
            Shutdown(code);
            return;
        }

        int shot = Array.IndexOf(a, "--shot");
        if (shot < 0)
        {
            _single = new Mutex(true, Id + ".Single", out bool first);
            // The installed Copilot key helper knows the first name, so changing it means signing a new helper.
            _key = new EventWaitHandle(false, EventResetMode.AutoReset, Id + ".Show");
            _open = new EventWaitHandle(false, EventResetMode.AutoReset, Id + ".Open");
            if (!first) { _open.Set(); Shutdown(); return; }
        }
        DispatcherUnhandledException += (_, x) =>
        {
            if (Log(x.Exception)) (MainWindow as MainWindow)?.Tell("Something went wrong", x.Exception.Message);
            x.Handled = true;
        };
        if (a.Contains("--boot")) await SignIn.Desktop();
        MainWindow w;
        try { w = new MainWindow(); }
        catch (Exception x) // without this, a launcher without a window would stay behind and keep others from opening
        {
            Log(x);
            if (shot < 0) MessageBox.Show($"{Title} could not open.\n\n{x.GetBaseException().Message}\n\nThe details are in {ErrorLog}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        MainWindow = w;
        if (shot >= 0)
        {
            await w.Shoot(a[shot + 1], a.Contains("--edit"), a.Contains("--news"), Array.IndexOf(a, "--info") is > 0 and var n ? a[n + 1] : null);
            Shutdown();
            return;
        }
        AddToTray(w, a.Contains("--boot"));
        w.Loaded += (_, _) => w.ShowNewsOnce(); // at sign-in that is when it is first opened from the tray
        if (a.Contains("--boot")) w.StayInTray(); else w.ShowSliding();
        new Thread(() =>
        {
            var signals = new WaitHandle[] { _key!, _open! };
            while (true)
            {
                int i = WaitHandle.WaitAny(signals);
                Dispatcher.Invoke(i == 0 ? w.KeyPressed : w.BringUp);
            }
        }) { IsBackground = true }.Start();
    }

    static string ErrorLog => Path.Combine(Config.Dir, "errors.log");
    static string _logged = "";

    /// <summary>Saves an error. False when it is the same as the last one: a timer can repeat it every few seconds.</summary>
    static bool Log(Exception x)
    {
        var text = x.ToString();
        if (text == _logged) return false;
        _logged = text;
        try
        {
            Directory.CreateDirectory(Config.Dir);
            File.AppendAllText(ErrorLog, $"{DateTime.Now:s} {text}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return true;
    }

    static void AddToTray(MainWindow w, bool boot)
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => w.BringUp());
        menu.Items.Add("Close", null, (_, _) => w.Close());
        var tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractIcon(Environment.ProcessPath!, 0, smallIcon: true),
            Text = Title, ContextMenuStrip = menu, Visible = true,
        };
        tray.MouseClick += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) w.KeyPressed(); };
        w.Closed += (_, _) => tray.Dispose(); // or the icon stays until the mouse moves over it
        // At sign-in Windows can be too busy to add the icon, and does not say so. Add it again.
        if (boot) N1XLaunch.MainWindow.Every(20, () => { tray.Visible = false; tray.Visible = true; }, once: true);
    }

    /// <summary>--scan | --info | --start ID | --stop ID | --lan ID on|off | --port ID NUMBER | --signin on|off. Pipe the output to see it.</summary>
    static async Task Cli(string[] a)
    {
        if (a[0] == "--signin") { SignIn.Set(a[1] == "on"); Console.WriteLine("ok"); return; }
        var config = Config.Load();
        var vms = Discovery.Scan(config).Select(t => new ToolVm(t, config)).ToList();
        if (a[0] == "--info")
        {
            var l = Native.Listeners(); var p = Native.Processes();
            foreach (var v in vms)
            {
                Console.WriteLine("== " + v.Name);
                foreach (var (label, value) in Info.For(v.Tool, Runner.Check(v.Tool, l, p), v.LanWanted).Rows) Console.WriteLine($"   {label}: {value.Replace("\n", " ; ")}");
            }
            return;
        }
        if (a[0] == "--scan")
        {
            foreach (var (v, s) in vms.Zip(Runner.Check(vms.Select(v => v.Tool).ToList(), Native.Listeners(), Native.Processes())))
            {
                Console.WriteLine($"{v.Tool.Id,-22}{v.Tool.Kind,-9}{(v.Tool.Port > 0 ? v.Tool.Port : ""),-6}{(s.Online ? "online" : "offline"),-8} " +
                    $"network={s.OnNetwork,-6}lan={v.Tool.Lan}:{v.LanWanted,-6}{(s.PortTakenBy != "" ? "port held by " + s.PortTakenBy : "")} pids={string.Join(",", s.Pids)} {v.Tool.Path}");
            }
            return;
        }
        var vm = vms.FirstOrDefault(v => v.Tool.Id == a[1]) ?? throw new ArgumentException("No tool called " + a[1]);
        if (a[0] == "--start")
        {
            if (!vm.Trusted && Discovery.Doubt(vm.Tool) is { } doubt) throw new InvalidOperationException(doubt + " To start it anyway, use its card in the launcher once.");
            Runner.Start(vm.Tool, vm.LanWanted)?.Dispose();
        }
        if (a[0] == "--stop") await Runner.Stop(vm.Tool);
        if (a[0] == "--lan") { vm.SetLan(a[2] == "on"); config.Save(); }
        if (a[0] == "--port")
        {
            if (!vm.Tool.CanSetPort) throw new InvalidOperationException($"The port of {vm.Name} cannot be changed from here.");
            if (!int.TryParse(a[2], out int port) || port is < 1 or > 65535) throw new ArgumentException("The port must be from 1 to 65535.");
            vm.SetPort(port); config.Save();
        }
        Console.WriteLine("ok");
    }
}
