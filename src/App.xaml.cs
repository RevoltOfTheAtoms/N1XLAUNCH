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
        if (Cli.Has(a))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await Cli.Run(a));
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
        if (shot < 0) _ = Task.Run(() => Runner.DeleteLogs(Config.Load()));
        if (a.Contains("--boot")) await SignIn.Desktop();
        MainWindow w;
        try { w = new MainWindow(); }
        catch (Exception x) // without this, a launcher without a window would stay behind and keep others from opening
        {
            Log(x);
            var text = $"{Title} could not open.\n\n{x.GetBaseException().Message}\n\nThe details are in {ErrorLog}";
            if (shot < 0) MessageBox.Show(text, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        MainWindow = w;
        if (shot >= 0)
        {
            int info = Array.IndexOf(a, "--info");
            await w.Shoot(a[shot + 1], a.Contains("--edit"), a.Contains("--news"), info > 0 ? a[info + 1] : null);
            Shutdown();
            return;
        }
        AddToTray(w, a.Contains("--boot"));
        w.Loaded += (_, _) => w.ShowNewsOnce(); // at sign-in that is when it is first opened from the tray
        if (a.Contains("--boot")) w.StayInTray(); else w.ShowSliding();
        new Thread(() => Listen(w)) { IsBackground = true }.Start();
    }

    /// <summary>Waits for the Copilot key, and for a second start of the launcher.</summary>
    void Listen(MainWindow w)
    {
        var signals = new WaitHandle[] { _key!, _open! };
        while (true)
        {
            int i = WaitHandle.WaitAny(signals);
            Dispatcher.Invoke(i == 0 ? w.KeyPressed : w.BringUp);
        }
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
}
