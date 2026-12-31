using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace N1XLaunch;

/// <summary>The bars at the top and bottom: clock, memory, address, updates, What's new and theme.</summary>
public partial class MainWindow
{
    void Tick()
    {
        Clock.Text = DateTime.Now.ToString("HH:mm");
        Date.Text = DateTime.Now.ToString("dddd d MMMM", CultureInfo.CurrentCulture);
    }

    async Task Gauges()
    {
        if (WindowState == WindowState.Minimized || _measuring) return;
        var (free, total) = Native.Commit();
        RamText.Text = $"{free:0.0} GB free";
        RamBar.Width = 190 * (1 - free / total);
        RamBar.SetResourceReference(Border.BackgroundProperty, free < 8 ? "Wait" : "Gauge");
        _measuring = true;
        var line = await Task.Run(() =>
        {
            try
            {
                var query = new ProcessStartInfo(Native.NvidiaSmi, "--id=0 --query-gpu=memory.used,memory.total --format=csv,noheader,nounits")
                {
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                };
                using var p = Process.Start(query)!;
                if (!p.WaitForExit(5000)) { p.Kill(); return ""; }
                return p.StandardOutput.ReadLine() ?? "";
            }
            catch (Exception) { return ""; } // no NVIDIA driver
        });
        _measuring = false;
        static bool Number(string text, out double value) => double.TryParse(text, CultureInfo.InvariantCulture, out value);
        var values = line.Split(',');
        if (values.Length == 2 && Number(values[0], out var used) && Number(values[1], out var all) && all > 0)
        {
            GpuText.Text = $"{used / 1024:0.0} of {all / 1024:0} GB";
            GpuBar.Width = 190 * used / all;
        }
        else
        {
            GpuText.Text = "Not available";
            GpuBar.Width = 0;
        }
    }

    async Task Addresses() =>
        InternalIp.Content = await Task.Run(Native.LanAddress) is { Length: > 0 } ip ? ip : "Not connected";

    async void IpClick(object s, RoutedEventArgs e)
    {
        var b = (Button)s;
        if (b.Content is not string ip || !IPAddress.TryParse(ip, out _)) return;
        if (!Copy(ip)) return;
        b.Content = "Copied";
        await Task.Delay(900);
        if (b.Content is "Copied") b.Content = ip;
    }

    void ScanClick(object s, RoutedEventArgs e) => Scan();

    async void UpdateClick(object s, RoutedEventArgs e)
    {
        var normal = UpdateButton.Content;
        UpdateButton.IsEnabled = false;
        try
        {
            if (await AskAboutUpdate() is not { } update) return;
            UpdateButton.Content = "Downloading...";
            Process.Start(await update.Download())?.Dispose();
        }
        catch (Exception x) when (x is HttpRequestException or OperationCanceledException or IOException or InvalidDataException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Tell("Could not update", x is OperationCanceledException ? "GitHub did not answer in time. Try again." : x.Message);
        }
        finally { UpdateButton.Content = normal; UpdateButton.IsEnabled = true; }
    }

    /// <summary>
    /// Looks for an update and asks about it. The question can also switch between stable and rolling, and then it looks again.
    /// Null when there is nothing to install.
    /// </summary>
    async Task<Update?> AskAboutUpdate()
    {
        var current = Release[0];
        while (true)
        {
            UpdateButton.Content = "Checking...";
            bool rolling = _config.Rolling ?? Update.IsRolling(current);
            var update = await Update.Check(current, rolling);
            var channel = rolling
                ? "You get rolling builds: every change, as soon as it passes the tests."
                : "You get stable releases. Rolling builds have every change sooner, but more can go wrong.";
            var change = rolling ? "Switch to stable" : "Switch to rolling";

            int answer = update == null
                ? await Ask("You have the latest version", $"Version {current}. {channel}", "OK", change)
                : await Ask($"Version {update.Version} is available", $"You have version {current}. This downloads the installer from GitHub " +
                    $"and opens it. The launcher closes while it installs; your tools keep running.\n\n{channel}", "Update", change, "Cancel");
            if (answer != 1) return answer == 0 ? update : null;
            _config.Rolling = !rolling;
            await SaveOrTell();
        }
    }

    async void NewsClick(object s, RoutedEventArgs e) => await ShowNews();

    /// <summary>
    /// Shows What's new by itself the first time a version opens. Rolling builds of the same version count as one, because
    /// there can be several a day.
    /// </summary>
    public async void ShowNewsOnce()
    {
        var version = Update.IsRolling(Release[0]) ? News()[0] + "-rolling" : Release[0];
        if (_config.NewsSeen == version || _asking != null) return;
        await ShowNews();
        _config.NewsSeen = version;
        try { _config.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it shows once more next time
    }

    /// <summary>The first line of whats-new.txt is the version, and every other line is one change.</summary>
    public static string[] News()
    {
        using var file = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("whats-new.txt")!);
        return file.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    async Task ShowNews()
    {
        if (_asking != null) return;
        var news = News();
        foreach (var change in news.Skip(1))
            Fields.Children.Add(new BulletDecorator
            {
                Bullet = new TextBlock { Text = "•", Foreground = (Brush)FindResource("Dim") },
                Child = new TextBlock { Text = change, TextWrapping = TextWrapping.Wrap, Margin = new(10, 0, 0, 0) },
                Margin = new(0, 8, 0, 0),
            });
        int a = await Ask("What's new in " + news[0], "", "Close", "Full release notes");
        Fields.Children.Clear();
        // The page of a rolling build is deleted after a few newer ones, but its commits stay.
        var page = Update.IsRolling(Release[0]) ? "commits/" + Release[^1] : "releases/tag/v" + Release[0];
        if (a == 1) Browse("https://github.com/RevoltOfTheAtoms/N1XLAUNCH/" + page);
    }

    void DesktopClick(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void CloseClick(object s, RoutedEventArgs e) => Close();

    void BootToggled(object s, RoutedEventArgs e)
    {
        bool on = Boot.IsChecked == true;
        if (!IsLoaded || on == SignIn.Enabled) return; // set by the constructor, or put back below
        try { SignIn.Set(on); }
        catch (Exception x) // from the Windows task scheduler
        {
            Boot.IsChecked = !on;
            Tell("Opening at sign-in was not changed", x.Message);
        }
    }

    void SetTheme()
    {
        // The name of a theme whose file is gone is kept, because the file can come back.
        var name = Themes.Names().Find(n => n == _config.OwnTheme) ?? _config.Theme.ToString();
        var (look, mistakes) = Themes.Load(name);
        App.Current.Resources.MergedDictionaries[0] = look;
        ThemeButton.Content = "Theme: " + name;
        foreach (var t in _tools) t.Refresh(); // the status colours are looked up by the cards
        if (mistakes.Count > 0) Tell($"The theme {name} has mistakes", string.Join("\n", mistakes));
    }

    void ThemeClick(object s, RoutedEventArgs e)
    {
        var names = Themes.Names();
        int now = names.FindIndex(n => n == _config.OwnTheme);
        int next = ((now < 0 ? (int)_config.Theme : now) + 1) % names.Count;
        bool builtIn = next < Themes.BuiltIn.Length;
        _config.OwnTheme = builtIn ? null : names[next];
        if (builtIn) _config.Theme = (Theme)next;
        SetTheme();
        _config.Save();
    }
}
