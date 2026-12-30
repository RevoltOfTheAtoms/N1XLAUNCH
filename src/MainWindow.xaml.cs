using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace N1XLaunch;

public partial class MainWindow : Window
{
    /// <summary>The build adds the commit as "version+hash". Without Git there is no hash.</summary>
    static readonly string[] Release = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+');
    readonly Config _config = Config.Load();
    List<ToolVm> _tools = new();
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(nameof(Columns), typeof(int), typeof(MainWindow), new(3));
    public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    TaskCompletionSource<int>? _asking;
    Task? _poll;
    bool _measuring;

    public MainWindow()
    {
        InitializeComponent();
        SetTheme(_config.Theme);
        Boot.IsChecked = SignIn.Enabled;
        Build.Content = "Dev v" + Release[0] + (Release.Length > 1 ? " · " + Release[1][..7] : "");
        Build.ToolTip = $"See what's new\nVersion {Release[0]}" + (Release.Length > 1 ? $"\nCommit {Release[1]}" : "");
        Scan();
        Tick();
        Every(1, Tick);
        Every(2, async () => { if (!_sliding) await Poll(again: false); });
        Every(3, async () => { if (!_sliding) await Gauges(); });
        Every(300, async () => await Addresses());
        NetworkChange.NetworkAddressChanged += (_, _) => Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(2000); // let the new connection settle
            await Addresses();
        });
        Loaded += async (_, _) => await Addresses();
        Loaded += async (_, _) => { Activate(); await Poll(); await Gauges(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { if (_asking != null) Answer(-1); else WindowState = WindowState.Minimized; e.Handled = true; }
            else if (e.Key == Key.F5 && _asking == null) { Scan(); e.Handled = true; }
        };
    }

    public static void Every(double seconds, Action run, bool once = false)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { if (once) t.Stop(); run(); };
        t.Start();
    }

    DateTime _leftFront;
    protected override void OnDeactivated(EventArgs e) { _leftFront = DateTime.UtcNow; base.OnDeactivated(e); }

    /// <summary>The Copilot key: slides the launcher away when it is in front, otherwise slides it up.</summary>
    public void KeyPressed()
    {
        if (_sliding) { TurnAround(); return; }
        // Handling the key can take the focus away a moment before this runs.
        bool inFront = IsActive || DateTime.UtcNow - _leftFront < TimeSpan.FromSeconds(1);
        if (inFront && WindowState != WindowState.Minimized) SlideDown();
        else SlideUp();
    }

    public void BringUp()
    {
        if (_sliding) { EndSlide(); MoveTo(0); }
        WindowState = WindowState.Maximized;
        Show();
        Activate();
    }

    // ---- Tools ----

    void Scan()
    {
        var old = _tools.ToDictionary(t => t.Tool.Id);
        _tools = Discovery.Scan(_config).Select(t =>
        {
            // Keep the card of a tool that is starting or stopping.
            if (old.TryGetValue(t.Id, out var v) && v.State is State.Starting or State.Stopping) return v!;
            var vm = new ToolVm(t, _config);
            vm.Ready += OnReady;
            return vm;
        }).ToList();
        if (_config.Unsaved)
            try { _config.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the next change tries again
        ShowCards();
        _ = Poll();
    }

    void ShowCards()
    {
        var shown = _tools.Where(t => !t.Hidden).ToLookup(t => t.Pinned);
        PinnedCards.ItemsSource = shown[true].ToList();
        Cards.ItemsSource = shown[false].ToList();
        PinnedArea.Visibility = shown[true].Any() ? Visibility.Visible : Visibility.Collapsed;
        RestTitle.Visibility = shown[false].Any() ? Visibility.Visible : Visibility.Collapsed;
        int hidden = _tools.Count(t => t.Hidden);
        HiddenButton.Content = $"Hidden ({hidden})";
        HiddenButton.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Updates what the cards show. A look that is already under way can be too old for the caller; again waits for a new one.</summary>
    async Task Poll(bool again = true)
    {
        while (_poll is { IsCompleted: false } busy)
        {
            await Task.WhenAny(busy);
            if (!again) return;
        }
        await (_poll = Look());
    }

    async Task Look()
    {
        var tools = _tools;
        long now = Environment.TickCount64;
        var found = await Task.Run(() => Runner.Check(tools.Select(t => t.Tool).ToList(), Native.Listeners(), Native.Processes()));
        for (int i = 0; i < tools.Count; i++) tools[i].Apply(found[i], now);
        int online = _tools.Count(t => t.Running), shared = _tools.Count(t => t.Running && t.OnNetwork);
        Summary.Text = $"{online} online, {shared} shared on LAN";
    }

    static ToolVm Vm(object sender) => (ToolVm)((FrameworkElement)sender).DataContext;

    async void MainClick(object sender, RoutedEventArgs e)
    {
        var vm = Vm(sender);
        if (vm.State == State.Online && vm.HasPage && !vm.Tool.OpensManager) { Browse(vm.Tool.OpenUrl); return; }
        if (vm.State == State.Online && vm.Tool.ApiOnly) { if (Copy(vm.ApiUrl)) Tell("API address copied", vm.ApiUrl); return; }
        if (vm.Busy) return; // a double click must not start it twice
        vm.Busy = true;
        vm.OpenWhenReady = vm.HasPage && !vm.Tool.OpensManager;
        try { await StartTool(vm); }
        finally { vm.Busy = false; }
    }

    async Task StartTool(ToolVm vm)
    {
        var t = vm.Tool;
        if (t.Kind == Kind.Server && t.Port > 0)
        {
            await Poll();
            if (vm.State == State.Online && !t.OpensManager) return;
            if (vm.PortTakenBy != "")
            {
                var holder = _tools.FirstOrDefault(o => o != vm && o.Running && o.Tool.Kind == Kind.Server && o.Tool.Port == t.Port);
                int free = t.CanSetPort ? FreePort(t.Port) : 0;
                int a = await Ask($"{holder?.Name ?? vm.PortTakenBy} is using port {t.Port}",
                    free > 0 ? $"{t.Name} is set to the same port. On port {free} both can run. The launcher remembers the new port."
                        : holder != null ? $"{t.Name} needs the same port, so only one of them can run." : $"{t.Name} needs that port. Close the other program first.",
                    free > 0 ? $"Use port {free}" : "", holder != null ? "Stop " + holder.Name : "", t.OpensManager ? "Open anyway" : "Cancel");
                if (a == 0) { await ChangePort(vm, free, start: true); return; }
                if (a == 1) { if (!await StopTool(holder!)) return; }
                else if (a < 0 || !t.OpensManager) return;
            }
        }
        if (!vm.Trusted && await Task.Run(() => Discovery.Doubt(t)) is { } doubt)
        {
            if (await Ask($"Start {t.Name}?", doubt + " Starting it runs it with your permissions, so only do that when you trust it.", "Cancel", "Start anyway") != 1) return;
            vm.Prefs.Trusted = true;
            _config.Save();
        }
        try
        {
            var p = Runner.Start(t, vm.LanWanted);
            if (vm.HasStatus && !(t.OpensManager || vm.Running)) vm.Begin(p); else p?.Dispose();
        }
        catch (Exception x) when (x is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            vm.Set(State.Failed);
            Tell($"{t.Name} did not start", x.Message);
        }
    }

    /// <summary>The next port that is neither open nor set for another tool, and that Windows does not keep for itself.</summary>
    int FreePort(int after)
    {
        var used = Native.Listeners().Select(l => l.Port).Concat(_tools.Select(t => t.Tool.Port)).ToHashSet();
        static bool Opens(int port)
        {
            try { using var l = new TcpListener(IPAddress.Loopback, port); l.Start(); return true; }
            catch (SocketException) { return false; }
        }
        return Enumerable.Range(after + 1, 200).FirstOrDefault(p => p < 65536 && !used.Contains(p) && Opens(p));
    }

    /// <summary>Saves a port. A running tool is restarted, or it would no longer be found on its old port.</summary>
    async Task ChangePort(ToolVm vm, int port, bool start = false)
    {
        var t = vm.Tool;
        if (port != t.Port && t.CanSetPort && (vm.Running || vm.State == State.Starting))
        {
            var note = t.OpensManager ? " Start the model again in vLLM Monitor afterwards." : "";
            if (await Ask($"Restart {vm.Name} on port {port}?", "Anything it is working on now will be interrupted." + note,
                t.OpensManager ? "Stop it now" : "Restart now", "Cancel") != 0) return;
            if (!await StopTool(vm)) return;
            start = true;
        }
        try
        {
            vm.SetPort(port);
            _config.Save();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Tell("The port was not changed", x.Message); return; }
        if (start) await StartTool(vm);
        else await Poll();
    }

    async Task AskPort(ToolVm vm)
    {
        var t = vm.Tool;
        var port = Field("Port", t.Port.ToString());
        while (true)
        {
            var note = t.Ports == PortMode.VllmYaml ? "This changes every profile in vLLM Monitor. Programs that connect to vLLM need the new port too."
                : (t.Port != t.DefaultPort ? $"Normally {t.DefaultPort}. " : "") + "Programs that connect to it need the new port too.";
            if (await Ask($"Change the port of {t.Name}", note, "Save", "Cancel") != 0) { Fields.Children.Clear(); return; }
            if (ReadPort(port, out int p) && p > 0)
            {
                Fields.Children.Clear();
                if (p != t.Port) await ChangePort(vm, p);
                return;
            }
            PortError(port);
        }
    }

    void OnReady(ToolVm vm)
    {
        if (vm.OpenWhenReady) Browse(vm.Tool.OpenUrl);
        vm.OpenWhenReady = false;
        if (vm.Exposed) Tell($"{vm.Name} is open to your network", "It was started as Local only, but other computers can reach it anyway, so another setting " +
            "in the tool itself decides that. Stop it if you do not want this.");
    }

    async void StopClick(object sender, RoutedEventArgs e) => await StopTool(Vm(sender));

    async Task<bool> StopTool(ToolVm vm)
    {
        vm.OpenWhenReady = false;
        bool starting = vm.State == State.Starting;
        vm.Set(State.Stopping);
        try
        {
            if (starting) await Task.Run(vm.KillStart);
            await Task.Run(() => Runner.Stop(vm.Tool));
            vm.Set(State.Offline);
            return true;
        }
        catch (Exception x) // whatever it is, the card must not stay on Stopping
        {
            vm.Set(State.Offline);
            Tell($"Could not stop {vm.Name}", x.Message);
            return false;
        }
        finally { await Poll(); }
    }

    // Checked and Unchecked, not Click, so that screen readers can use the switch too.
    async void LanToggled(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        if (box.DataContext is not ToolVm vm) return;
        bool lan = box.IsChecked == true;
        if (lan == vm.LanWanted || _asking != null) return; // the card was updated, not switched by the user
        try
        {
            if (vm.Running && lan != vm.OnNetwork)
            {
                var what = lan ? "share it on your LAN" : "stop sharing it";
                var note = vm.Tool.OpensManager ? " Start the model again in vLLM Monitor afterwards." : "";
                int a = await Ask($"Restart {vm.Name} to {what}?", "Anything it is working on now will be interrupted." + note,
                    vm.Tool.OpensManager ? "Stop it now" : "Restart now",
                    vm.Tool.Lan == LanMode.Ollama ? "" : "At next start", "Cancel"); // Ollama only accepts the change while stopped
                if (a is < 0 or 2) return;
                if (a == 0)
                {
                    if (!await StopTool(vm)) return;
                    vm.SetLan(lan);
                    _config.Save();
                    await StartTool(vm);
                    return;
                }
            }
            vm.SetLan(lan);
            _config.Save();
        }
        catch (Exception x) when (x is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Tell("The network setting was not changed", x.Message);
        }
        finally
        {
            // After a cancel or an error, put the switch back to the real setting.
            box.SetCurrentValue(ToggleButton.IsCheckedProperty, vm.LanWanted);
        }
    }

    void MoreClick(object sender, RoutedEventArgs e)
    {
        var vm = Vm(sender);
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender };
        void Item(string text, Action run, bool enabled = true)
        {
            var i = new MenuItem { Header = Plain(text), IsEnabled = enabled };
            i.Click += (_, _) => run();
            menu.Items.Add(i);
        }
        if (vm.Running && vm.OnNetwork && Runner.LanAddress() is { Length: > 0 } ip)
        {
            var url = $"http://{ip}:{vm.Tool.Port}";
            Item("Copy LAN address  " + url, () => Copy(url));
        }
        if (vm.HasPage) Item("Open in browser", () => Browse(vm.Tool.OpenUrl), vm.Running);
        if (vm.Tool.Kind == Kind.Server) Item("View log", () => Shell(Runner.LogFile(vm.Tool)), File.Exists(Runner.LogFile(vm.Tool)));
        if (Directory.Exists(vm.Tool.WorkDir)) Item("Open folder", () => OpenFolder(vm.Tool.WorkDir));
        menu.Items.Add(new Separator());
        Item(vm.Pinned ? "Unpin" : "Pin to top", () => { vm.Prefs.Pinned = !vm.Pinned; _config.Save(); ShowCards(); });
        if (vm.Tool.Kind == Kind.Server && vm.Tool.CanSetPort) Item("Change port", () => _ = AskPort(vm));
        Item("Edit", () => _ = Edit(vm), vm.State != State.Stopping); // stopping still needs the old settings
        if (vm.Tool.Custom) Item("Remove from launcher", () => { _config.Custom.RemoveAll(t => t.Id == vm.Tool.Id); _config.Tools.Remove(vm.Tool.Id); _config.Save(); Scan(); });
        else Item("Hide", () => { vm.Prefs.Hidden = true; _config.Save(); ShowCards(); });
        menu.IsOpen = true;
    }

    async void InfoClick(object sender, RoutedEventArgs e) => await ShowInfo(Vm(sender));

    async Task ShowInfo(ToolVm vm)
    {
        var (folder, rows) = await Task.Run(() =>
            Info.For(vm.Tool, Runner.Check(vm.Tool, Native.Listeners(), Native.Processes()), vm.LanWanted));
        if (_asking != null) return;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(118) });
        grid.ColumnDefinitions.Add(new());
        foreach (var (label, value) in rows)
        {
            var name = new TextBlock { Text = label, Foreground = (Brush)FindResource("Dim"), Margin = new(0, 5, 0, 5) };
            // Read-only boxes so that any value can be selected and copied.
            var text = new TextBox { Text = value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(0), Margin = new(0, 5, 0, 5) };
            System.Windows.Automation.AutomationProperties.SetName(text, label);
            Grid.SetColumn(text, 1);
            Grid.SetRow(name, grid.RowDefinitions.Count); Grid.SetRow(text, grid.RowDefinitions.Count);
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            grid.Children.Add(name); grid.Children.Add(text);
        }
        Fields.Children.Add(grid);
        AskBox.Width = 620;
        int a = await Ask(vm.Name, vm.Description, "Close", folder != "" ? "Open folder" : "");
        Fields.Children.Clear();
        AskBox.Width = 460;
        if (a == 1) OpenFolder(folder);
    }

    void HiddenClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = HiddenButton };
        foreach (var vm in _tools.Where(t => t.Hidden))
        {
            var i = new MenuItem { Header = Plain("Show " + vm.Name) };
            i.Click += (_, _) => { vm.Prefs.Hidden = false; _config.Save(); ShowCards(); };
            menu.Items.Add(i);
        }
        menu.IsOpen = true;
    }

    // ---- Add and edit ----

    async Task Edit(ToolVm vm)
    {
        var t = vm.Tool;
        if (t.Custom) { await EditCustom(vm); return; }
        bool takesArgs = t.Kind == Kind.Server && !t.OpensManager && !t.Path.StartsWith("shell:") && TakesArgs(t.Path);
        var name = Field("Name", t.Name);
        var port = t.Kind == Kind.Server ? Field(t.CanSetPort ? "Port" : "Port the launcher checks and opens (change it in the tool itself too)", t.Port > 0 ? t.Port.ToString() : "") : null;
        var args = takesArgs ? Field("Extra start options", t.Args) : null;
        int newPort = t.Port;
        while (true)
        {
            int a = await Ask("Edit " + t.Name, "", "Save", "Use detected values", "Cancel");
            if (a == 1) { var o = vm.Prefs; o.Name = null; o.Args = null; newPort = t.DefaultPort; }
            else if (a == 0)
            {
                if (!ReadPort(port, out int p)) continue;
                if (port != null) newPort = p > 0 ? p : t.DefaultPort;
                // Store only what differs, so later changes to the tool are still detected.
                var o = vm.Prefs;
                if (name.Text.Trim() is { Length: > 0 } n && n != t.Name) o.Name = n;
                if (args != null && args.Text.Trim() != t.Args) o.Args = args.Text.Trim();
            }
            break;
        }
        Fields.Children.Clear();
        if (newPort != t.Port) await ChangePort(vm, newPort);
        _config.Save();
        Scan();
    }

    /// <summary>A batch file that never uses %* would silently ignore extra options.</summary>
    static bool TakesArgs(string file) => !Regex.IsMatch(file, @"\.(bat|cmd)$", RegexOptions.IgnoreCase) || File.Exists(file) && File.ReadAllText(file).Contains("%*");

    async Task EditCustom(ToolVm vm)
    {
        var t = vm.Tool;
        if (await AskCustom("Edit " + t.Name, "Save", t, t.Path) is not { } n) return;
        bool moved = n.File != t.Path, restart = (moved || n.Port != t.Port) && (vm.Running || vm.State == State.Starting);
        // Stop it with its old settings, or it would no longer be found.
        if (restart && (await Ask($"Restart {t.Name} with the new settings?", "Anything it is working on now will be interrupted.", "Restart now", "Cancel") != 0
            || !await StopTool(vm))) return;
        if (moved) vm.Prefs.Trusted = false; // that answer was about the old folder
        t.SetUp(n.Name, n.File, n.Port, n.Args, n.Lan);
        try { _config.Save(); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { await Ask("The changes were not saved", x.Message + " They last until the launcher closes.", "OK"); }
        Scan(); // makes a new card, so a check still running with the old settings cannot change it
        if (restart && _tools.FirstOrDefault(v => v.Tool.Id == t.Id) is { } now) await StartTool(now);
    }

    async void AddClick(object sender, RoutedEventArgs e)
    {
        if (PickFile() is not { } file) return;
        var t = new Tool { Id = "custom-" + Guid.NewGuid().ToString("N")[..8], Custom = true, Name = Path.GetFileNameWithoutExtension(file), Description = "Added by you" };
        if (await AskCustom("Add a tool", "Add", t, file) is not { } n) return;
        t.SetUp(n.Name, n.File, n.Port, n.Args, n.Lan);
        _config.Custom.Add(t);
        _config.Save();
        Scan();
    }

    string? PickFile(string current = "")
    {
        var pick = new OpenFileDialog { Title = "Choose the program or script that starts the tool", Filter = "Programs and scripts|*.exe;*.bat;*.cmd;*.ps1;*.lnk|All files|*.*" };
        if (Path.GetDirectoryName(current) is { Length: > 0 } dir && Directory.Exists(dir)) pick.InitialDirectory = dir;
        return pick.ShowDialog(this) == true ? pick.FileName : null;
    }

    /// <summary>The settings of a tool added by hand. Null when cancelled.</summary>
    async Task<(string Name, string File, int Port, string Args, string Lan)?> AskCustom(string title, string save, Tool t, string file)
    {
        var name = Field("Name", t.Name);
        var path = Field("Location of the program or script", file);
        var browse = new Button { Content = "Browse", HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 6, 0, 0) };
        browse.Click += (_, _) => { if (PickFile(path.Text) is { } f) path.Text = f; };
        Fields.Children.Add(browse);
        var port = Field("Port, if it opens in the browser (leave empty for a normal app)", t.Port > 0 ? t.Port.ToString() : "");
        var args = Field("Start options (optional). {port} is replaced with the port above, for example --port {port}", t.Args);
        var lan = Field("Option that sets its network address (optional), for example --host {host}", t.LanArgs);
        try
        {
            while (await Ask(title, File.Exists(file) && !TakesArgs(file) ? "This script ignores start options, because it never uses %*." : "", save, "Cancel") == 0)
            {
                var shown = file;
                file = path.Text.Trim().Trim('"'); // "Copy as path" adds quotes
                bool found = file != "" && (file == t.Path || Path.IsPathFullyQualified(file) && File.Exists(file));
                if (found && file != t.Path) file = Path.GetFullPath(file); // running programs are matched by their exact path
                if (!found) { path.BorderBrush = (Brush)FindResource("Bad"); path.ToolTip = "There is no such file"; }
                // Another script that ignores the options: ask once more, now with the note about it.
                bool ignored = found && file != shown && args.Text.Trim() + lan.Text.Trim() != "" && !TakesArgs(file);
                if (ReadPort(port, out int p) && found && !ignored) return (name.Text.Trim() is { Length: > 0 } n ? n : t.Name, file, p, args.Text.Trim(), lan.Text.Trim());
            }
            return null;
        }
        finally { Fields.Children.Clear(); }
    }

    TextBox Field(string label, string value)
    {
        var box = new TextBox { Text = value };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        Fields.Children.Add(new TextBlock { Text = label, Foreground = (Brush)FindResource("Dim"), Margin = new(0, 10, 0, 4), TextWrapping = TextWrapping.Wrap });
        Fields.Children.Add(box);
        return box;
    }

    static bool ReadPort(TextBox? box, out int port)
    {
        port = 0;
        if (box == null || box.Text.Trim() == "") return true;
        if (int.TryParse(box.Text, out port) && port is > 0 and < 65536) return true;
        PortError(box);
        return false;
    }

    static void PortError(TextBox box)
    {
        box.BorderBrush = (Brush)App.Current.Resources["Bad"];
        box.ToolTip = "Enter a number from 1 to 65535";
    }

    // ---- Questions ----

    public void Tell(string title, string text) { if (_asking == null) _ = Ask(title, text, "OK"); }

    /// <summary>Shows a question and returns the index of the button used, or -1 for Esc.</summary>
    Task<int> Ask(string title, string text, params string[] buttons)
    {
        if (_asking != null) return Task.FromResult(-1);
        AskTitle.Text = title; AskText.Text = text;
        AskText.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        AskButtons.Children.Clear();
        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i] == "") continue;
            int n = i;
            var b = new Button { Content = buttons[i], Margin = new(8, 0, 0, 0), IsDefault = i == 0 };
            if (i == 0) b.Style = (Style)FindResource("Primary");
            b.Click += (_, _) => Answer(n);
            AskButtons.Children.Add(b);
        }
        Overlay.Visibility = Visibility.Visible;
        UIElement first = Fields.Children.OfType<TextBox>().FirstOrDefault() ?? (UIElement)AskButtons.Children[0];
        Dispatcher.BeginInvoke(() => first.Focus(), DispatcherPriority.Input);
        return (_asking = new()).Task;
    }

    void Answer(int n) { var a = _asking; _asking = null; Overlay.Visibility = Visibility.Collapsed; a?.SetResult(n); }

    // ---- Header and footer ----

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
                using var p = Process.Start(new ProcessStartInfo(Native.NvidiaSmi, "--id=0 --query-gpu=memory.used,memory.total --format=csv,noheader,nounits") { RedirectStandardOutput = true, CreateNoWindow = true, UseShellExecute = false })!;
                if (!p.WaitForExit(5000)) { p.Kill(); return ""; }
                return p.StandardOutput.ReadLine() ?? "";
            }
            catch (Exception) { return ""; } // no NVIDIA driver
        });
        _measuring = false;
        var v = line.Split(',');
        if (v.Length == 2 && double.TryParse(v[0], CultureInfo.InvariantCulture, out var used) && double.TryParse(v[1], CultureInfo.InvariantCulture, out var all) && all > 0)
        {
            GpuText.Text = $"{used / 1024:0.0} of {all / 1024:0} GB";
            GpuBar.Width = 190 * used / all;
        }
        else GpuText.Text = "Not available";
    }

    async Task Addresses() =>
        InternalIp.Content = await Task.Run(Runner.LanAddress) is { Length: > 0 } ip ? ip : "Not connected";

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
            UpdateButton.Content = "Checking...";
            var current = Release[0];
            if (await Update.Check(current) is not { } update) { Tell("You have the latest version", "Version " + current); return; }
            if (await Ask($"Version {update.Version} is available", $"You have version {current}. This downloads the installer from GitHub and opens it. " +
                "The launcher closes while it installs; your tools keep running.", "Update", "Cancel") != 0) return;
            UpdateButton.Content = "Downloading...";
            Process.Start(await update.Download())?.Dispose();
        }
        catch (Exception x) when (x is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Tell("Could not update", x is OperationCanceledException ? "GitHub did not answer in time. Try again." : x.Message);
        }
        finally { UpdateButton.Content = normal; UpdateButton.IsEnabled = true; }
    }

    async void NewsClick(object s, RoutedEventArgs e) => await ShowNews();

    /// <summary>Shows What's new by itself the first time a version opens.</summary>
    public async void ShowNewsOnce()
    {
        if (_config.NewsSeen == Release[0] || _asking != null) return;
        await ShowNews();
        _config.NewsSeen = Release[0];
        try { _config.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it shows once more next time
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

    // ---- Theme ----

    void SetTheme(Theme theme)
    {
        App.Current.Resources.MergedDictionaries[0] = new() { Source = new($"Themes/{theme}.xaml", UriKind.Relative) };
        ThemeButton.Content = "Theme: " + theme;
        foreach (var t in _tools) t.Refresh(); // the status colours are looked up by the cards
    }

    void ThemeClick(object s, RoutedEventArgs e)
    {
        _config.Theme = _config.Theme == Theme.N1X ? Theme.KickRoCSS : Theme.N1X;
        SetTheme(_config.Theme);
        _config.Save();
    }

    void CardsResized(object s, SizeChangedEventArgs e) => Columns = Math.Max(1, (int)(e.NewSize.Width / 285));

    static void Browse(string url) => Shell(url);
    static void OpenFolder(string folder) => Shell(FolderPath(folder));
    /// <summary>Ends in a backslash, or Windows would run ComfyUI.bat when asked to open a folder called ComfyUI next to it.</summary>
    public static string FolderPath(string folder) => folder.TrimEnd('\\') + "\\";
    static void Shell(string what) => Process.Start(new ProcessStartInfo(what) { UseShellExecute = true })?.Dispose();
    /// <summary>In a menu, one underscore only marks the next letter as a shortcut.</summary>
    static string Plain(string text) => text.Replace("_", "__");
    bool Copy(string text)
    {
        try { Clipboard.SetText(text); return true; }
        catch (System.Runtime.InteropServices.ExternalException) { Tell("Could not copy", "Another program is using the clipboard. Try again."); return false; }
    }

    /// <summary>Saves a picture of the window without taking over the screen. For checking the layout.</summary>
    public async Task Shoot(string file, bool edit, bool news, string? info)
    {
        WindowState = WindowState.Normal; ShowInTaskbar = false; ShowActivated = false;
        Left = -5000; Top = 0; Width = 960; Height = 600;
        Show();
        await Poll(); await Gauges();
        if (edit) _ = Edit(_tools[0]);
        if (news) _ = ShowNews();
        if (info != null) _ = ShowInfo(_tools.First(t => t.Tool.Id == info));
        await Task.Delay(2500);
        var bmp = new RenderTargetBitmap(1920, 1200, 192, 192, PixelFormats.Pbgra32);
        bmp.Render(Root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var s = File.Create(file);
        png.Save(s);
    }
}
