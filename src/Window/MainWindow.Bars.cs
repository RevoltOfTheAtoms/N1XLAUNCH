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
            _ = TellNext("Could not update", Update.Problem(x));
        }
        finally { UpdateButton.Content = normal; UpdateButton.IsEnabled = true; }
    }

    bool GetsBetas => _config.Beta ?? Update.IsBeta(Release[0]);

    void FooterResized(object s, SizeChangedEventArgs e) => ShowVersion();

    /// <summary>Shows the version and the channel. A narrow window only has room for a short text; the tooltips have the rest.</summary>
    void ShowVersion()
    {
        bool narrow = Footer.ActualWidth < 1150;
        foreach (var button in Footer.Children.OfType<Button>()) button.Padding = narrow ? new(6, 5, 6, 5) : new(12, 5, 12, 5);
        Build.Content = $"Dev v{Release[0]}" + (!narrow && Release.Length > 1 ? " · " + Release[1][..7] : "");
        ChannelButton.Content = (narrow ? "" : "Channel: ") + (GetsBetas ? "Beta" : "Stable");
    }

    /// <summary>Looks for an update and asks about it. Null when there is nothing to install.</summary>
    async Task<Update?> AskAboutUpdate()
    {
        var current = Release[0];
        UpdateButton.Content = "Checking...";
        bool beta;
        Update? update;
        do
        {
            update = await Update.Check(current, beta = GetsBetas);
            while (_asking is { } open) await open.Task; // so that the answer is not missed
        } while (beta != GetsBetas); // the channel changed meanwhile
        if (update == null)
        {
            if (!beta && Update.IsBeta(current)) Tell("No newer stable release", $"You keep version {current} until a newer full release comes out.");
            else Tell("You have the latest version", "Version " + current);
            return null;
        }
        if (await Ask($"Version {update.Version} is available", $"You have version {current}. This downloads the installer from GitHub " +
            "and opens it. The launcher closes while it installs; your tools keep running.", "Update", "Cancel") != 0) return null;
        if (beta)
        {
            _config.Beta = true; // or the full release of a beta would bring its user back to stable
            await SaveOrTell();
        }
        return update;
    }

    /// <summary>Lets the user choose between stable and beta. This does not need GitHub, so it also works when a check fails.</summary>
    async void ChannelClick(object s, RoutedEventArgs e)
    {
        if (_asking != null) return;
        var choices = new UniformGrid { Rows = 1 };
        var about = new TextBlock { Foreground = (Brush)FindResource("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
        void Explain() => about.Text = GetsBetas ? "New versions to try before their full release. More can go wrong." : "Full releases only.";
        foreach (var name in new[] { "Stable", "Beta" })
        {
            var choice = new RadioButton { Content = name, IsChecked = GetsBetas == (name == "Beta") };
            choice.Checked += (_, _) =>
            {
                _config.Beta = name == "Beta";
                Explain();
                ShowVersion();
                try { _config.Save(); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } // tried again, and told, when the question closes
            };
            choices.Children.Add(choice);
        }
        Explain();
        var box = new Border { Child = choices, BorderThickness = new(1), Padding = new(3), Margin = new(0, 8, 0, 0) };
        box.SetResourceReference(Border.BackgroundProperty, "FieldBg");
        box.SetResourceReference(Border.BorderBrushProperty, "FieldLine");
        box.SetResourceReference(Border.CornerRadiusProperty, "ButtonRadius");
        Fields.Children.Add(box);
        Fields.Children.Add(about);
        await Ask("Update channel", "", "Close");
        Fields.Children.Clear();
        await SaveOrTell();
    }

    async void NewsClick(object s, RoutedEventArgs e) => await ShowNews();

    /// <summary>Shows What's new by itself the first time a version opens.</summary>
    public async void ShowNewsOnce()
    {
        if (_config.NewsSeen == Release[0] || _asking != null) return;
        await ShowNews();
        _config.NewsSeen = Release[0];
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
        if (a == 1) Browse("https://github.com/RevoltOfTheAtoms/N1XLAUNCH/releases/tag/v" + Release[0]);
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
        var name = Themes.Names().Find(IsOwnTheme) ?? _config.Theme.ToString();
        var (look, mistakes) = Themes.Load(name);
        App.Current.Resources.MergedDictionaries[0] = look;
        ThemeButton.Content = "Theme: " + (name.Length > 20 ? name[..19] + "…" : name); // a long one has no room
        foreach (var t in _tools) t.Refresh(); // the status colours are looked up by the cards
        if (mistakes.Count > 0) Tell($"The theme {name} has mistakes", string.Join("\n", mistakes));
    }

    /// <summary>Whether this is the user's own theme that is in use. Windows does not look at capitals in the name of a file.</summary>
    bool IsOwnTheme(string name) => name.Equals(_config.OwnTheme, StringComparison.OrdinalIgnoreCase);

    async void ThemeClick(object s, RoutedEventArgs e)
    {
        var names = Themes.Names();
        int now = names.FindIndex(IsOwnTheme);
        bool deleted = now < 0 && _config.OwnTheme != null; // the guide promises the last built-in theme then
        int last = Math.Max(0, Array.IndexOf(Themes.BuiltIn, _config.Theme.ToString())); // someone can have typed any number there
        int next = deleted ? last : ((now < 0 ? last : now) + 1) % names.Count;
        bool builtIn = next < Themes.BuiltIn.Length;
        _config.OwnTheme = builtIn ? null : names[next];
        if (builtIn) _config.Theme = (Theme)next;
        SetTheme();
        await SaveOrTell();
    }
}
