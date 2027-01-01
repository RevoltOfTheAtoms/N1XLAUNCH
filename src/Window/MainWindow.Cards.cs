using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace N1XLaunch;

/// <summary>The cards: what they show and what their buttons do.</summary>
public partial class MainWindow
{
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
        {
            try { _config.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the next change tries again
        }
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
        Nothing.Text = hidden > 0 ? "All tools are hidden. To show one again, use Hidden at the bottom."
            : "No AI tools found. Install one and press F5, or use Add a tool at the bottom.";
        Nothing.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Updates what the cards show. A look that is already under way can be too old for the caller; again waits for a new one.
    /// </summary>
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
        var found = await Task.Run(() =>
            Checker.Check(tools.Select(t => t.Tool).ToList(), Native.Listeners(), Native.Processes()));
        for (int i = 0; i < tools.Count; i++) tools[i].Apply(found[i], now);
        // Here, so that it also happens once a tool has stopped, was uninstalled or is not to be logged any more.
        Runner.DeleteLogs(_tools.Where(t => t.SavesLog).Select(t => t.Tool.Id));
        int online = _tools.Count(t => t.Running), shared = _tools.Count(t => t.Running && t.OnNetwork);
        Summary.Text = $"{online} online, {shared} shared on LAN";
    }

    static ToolVm Vm(object sender) => (ToolVm)((FrameworkElement)sender).DataContext;

    async void MainClick(object sender, RoutedEventArgs e)
    {
        var vm = Vm(sender);
        if (vm.State == State.Online && vm.HasPage && !vm.Tool.OpensManager)
        {
            Browse(vm.Tool.OpenUrl);
            return;
        }
        if (vm.State == State.Online && vm.Tool.ApiOnly)
        {
            if (Copy(vm.ApiUrl)) Tell("API address copied", vm.ApiUrl);
            return;
        }
        if (vm.Busy) return; // a double click must not start it twice
        vm.Busy = true;
        vm.OpenWhenReady = vm.HasPage && !vm.Tool.OpensManager;
        try { await StartTool(vm); }
        finally { vm.Busy = false; }
    }

    async Task StartTool(ToolVm vm)
    {
        var t = vm.Tool;
        if (vm.HasStatus) await Poll();
        if (t.Kind == Kind.Server && t.Port > 0)
        {
            if (vm.State == State.Online && !t.OpensManager) return;
            if (vm.PortTakenBy != "" && !await AskAboutTakenPort(vm)) return;
        }
        if ((vm.Running || t.OpensManager) && await ShowOpen(vm)) return;
        if (!vm.Trusted && !await MayRun(vm, start: true)) return;
        try
        {
            var p = Runner.Start(t, vm.LanWanted, vm.SavesLog);
            if (vm.HasStatus && !(t.OpensManager || vm.Running)) vm.Begin(p);
            else p?.Dispose();
        }
        catch (Exception x) when (x is IOException or InvalidOperationException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception)
        {
            vm.Set(State.Failed);
            Tell($"{t.Name} did not start", x.Message);
        }
    }

    /// <summary>Shows the window of a tool that is already open. False means that it can be started.</summary>
    async Task<bool> ShowOpen(ToolVm vm)
    {
        if (await Task.Run(() => Runner.Show(vm.Tool))) return true;
        if (vm.Tool.OpensManager) return false; // its server can run while the manager is closed
        if (vm.Tool.InStartMenu) return false; // opening such an app again brings it back from the system tray
        Tell($"{vm.Name} is running", "It works in the background, so it has no window to show.");
        return true;
    }

    /// <summary>
    /// Asks what to do when another program has the tool's port. True means that the tool can be started now. After
    /// "Use port" it is false, because changing the port already starts the tool.
    /// </summary>
    async Task<bool> AskAboutTakenPort(ToolVm vm)
    {
        var t = vm.Tool;
        while (_asking is { } open) await open.Task; // first, because its answer can change who has which port
        var holder = _tools.FirstOrDefault(o => o != vm && o.Running && o.Tool.Kind == Kind.Server && o.Tool.Port == t.Port);
        int free = t.CanSetPort ? FreePort(t.Port) : 0;

        string text;
        if (free > 0) text = $"{t.Name} is set to the same port. On port {free} both can run. The launcher remembers the new port.";
        else if (holder != null) text = $"{t.Name} needs the same port, so only one of them can run.";
        else text = $"{t.Name} needs that port. Close the other program first.";

        // A button without a text is left out, and the others keep their numbers.
        int answer = await Ask($"{holder?.Name ?? vm.PortTakenBy} is using port {t.Port}", text,
            free > 0 ? $"Use port {free}" : "",
            holder != null ? "Stop " + holder.Name : "",
            t.OpensManager ? "Open anyway" : "Cancel");
        switch (answer)
        {
            case 0:
                await ChangePort(vm, free, start: true);
                return false;
            case 1:
                return await StopTool(holder!);
            case 2:
                return t.OpensManager;
            default: // Esc
                return false;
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

    /// <summary>
    /// Saves a port. A running tool is restarted, or it would no longer be found on its old port. couldSetPort says that the
    /// launcher chose that port, when the start options have changed since.
    /// </summary>
    async Task ChangePort(ToolVm vm, int port, bool start = false, bool couldSetPort = false)
    {
        var t = vm.Tool;
        if (port != t.Port && (t.CanSetPort || couldSetPort) && (vm.Running || vm.State == State.Starting))
        {
            var note = t.OpensManager ? " Start the model again in vLLM Monitor afterwards." : "";
            if (await AskNext($"Restart {vm.Name} on port {port}?", "Anything it is working on now will be interrupted." + note,
                t.OpensManager ? "Stop it now" : "Restart now", "Cancel") != 0) return;
            if (!await StopTool(vm)) return;
            start = true;
        }
        try
        {
            vm.SetPort(port);
            _config.Save();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            Tell("The port was not changed", x.Message);
            return;
        }
        if (start) await StartTool(vm);
        else await Poll();
    }

    async Task AskPort(ToolVm vm)
    {
        var t = vm.Tool;
        var port = Field("Port", t.Port.ToString());
        while (true)
        {
            var normally = t.Port != t.DefaultPort ? $"Normally {t.DefaultPort}. " : "";
            var note = t.Ports == PortMode.VllmYaml
                ? "This changes every profile in vLLM Monitor. Programs that connect to vLLM need the new port too."
                : normally + "Programs that connect to it need the new port too.";
            if (await Ask($"Change the port of {t.Name}", note, "Save", "Cancel") != 0)
            {
                Fields.Children.Clear();
                return;
            }
            if (ReadPort(port, out int p, required: true))
            {
                Fields.Children.Clear();
                if (p != t.Port) await ChangePort(vm, p);
                return;
            }
        }
    }

    async void OnReady(ToolVm vm)
    {
        if (vm.OpenWhenReady) Browse(vm.Tool.OpenUrl);
        vm.OpenWhenReady = false;
        if (!vm.Exposed) return;
        while (_asking is { } open) await open.Task;
        if (vm.Running && vm.OnNetwork) // its answer can have stopped the tool
            Tell($"{vm.Name} is open to your network", "It was started as Local only, but other computers can reach it anyway, " +
                "so another setting in the tool itself decides that. Stop it if you do not want this.");
    }

    async void StopClick(object sender, RoutedEventArgs e)
    {
        var vm = Vm(sender);
        if (vm.Busy) return; // a double click must not stop it twice
        vm.Busy = true;
        try { await StopTool(vm); }
        finally { vm.Busy = false; }
    }

    /// <summary>
    /// Asks before the first time that a doubtful script runs. The question before a start is about both scripts, the one
    /// before a stop only about the stop script. A yes is remembered for the scripts that it named, and no others.
    /// </summary>
    async Task<bool> MayRun(ToolVm vm, bool start)
    {
        var t = vm.Tool;
        var (first, last, doubt) = await Task.Run(() =>
        {
            bool first = start && Trust.Doubt(t, start: true, stop: false) != null;
            bool last = !vm.StopTrusted && Trust.Doubt(t, start: false, stop: true) != null;
            return (first, last, Trust.Doubt(t, start: first, stop: last));
        });
        if (doubt == null) return true;
        var (action, what) = start ? ("Start", "Starting it runs it") : ("Stop", "Stopping it runs its stop script");
        var text = $"{doubt} {what} with your permissions, so only do that when you trust it.";
        if (await AskNext($"{action} {vm.Name}?", text, "Cancel", action + " anyway") != 1) return false;
        if (first) vm.Prefs.Trusted = true;
        if (last) vm.Prefs.StopTrusted = true;
        await SaveOrTell(); // the user agreed, so it goes on even when that cannot be saved
        return true;
    }

    async Task<bool> StopTool(ToolVm vm)
    {
        if (!await MayRun(vm, start: false)) return false;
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
        if (sender is Button) menu.Placement = PlacementMode.Bottom; // the mouse can be anywhere when the keyboard opens it
        void Item(string text, Action run, bool enabled = true)
        {
            var i = new MenuItem { Header = Plain(text), IsEnabled = enabled };
            i.Click += (_, _) => run();
            menu.Items.Add(i);
        }
        if (vm.Running && vm.OnNetwork && Native.LanAddress() is { Length: > 0 } ip)
        {
            var url = $"http://{ip}:{vm.Tool.Port}";
            Item("Copy LAN address  " + url, () => Copy(url));
        }
        if (vm.HasPage) Item("Open in browser", () => Browse(vm.Tool.OpenUrl), vm.Running);
        if (Directory.Exists(vm.Tool.WorkDir)) Item("Open folder", () => OpenFolder(vm.Tool.WorkDir));
        if (vm.SavesLog) Item("View log", () => Shell(Runner.LogFile(vm.Tool)), File.Exists(Runner.LogFile(vm.Tool)));
        menu.Items.Add(new Separator());
        Item(vm.Pinned ? "Unpin" : "Pin to top", () => { vm.Prefs.Pinned = !vm.Pinned; _config.Save(); ShowCards(); });
        if (vm.Tool.Kind == Kind.Server && vm.Tool.CanSetPort) Item("Change port", () => _ = AskPort(vm));
        if (vm.SavesLog) Item("Stop saving log", () => _ = StopLog(vm));
        else if (Runner.CanSaveLog(vm.Tool)) Item("Save log", () => _ = StartLog(vm));
        Item("Edit", () => _ = Edit(vm), vm.State != State.Stopping); // stopping still needs the old settings
        if (vm.Tool.Custom) Item("Remove from launcher", async () => await Remove(vm));
        else Item("Hide", () => { vm.Prefs.Hidden = true; _config.Save(); ShowCards(); });
        menu.IsOpen = true;
    }

    async Task StartLog(ToolVm vm)
    {
        if (await Ask($"Save what {vm.Name} prints?", "From its next start, the launcher writes it to a file on this PC, which helps to find " +
            "out why a tool fails. It can be private, such as chats. Each start replaces the file.", "Save log", "Cancel") != 0) return;
        vm.Prefs.SaveLog = true;
        await SaveOrTell();
    }

    async Task StopLog(ToolVm vm)
    {
        vm.Prefs.SaveLog = false;
        await SaveOrTell();
        await Poll(); // deletes it
        if (File.Exists(Runner.LogFile(vm.Tool)))
            await TellNext($"{vm.Name} is still writing its log", "The file is deleted when the tool stops.");
    }

    /// <summary>Forgets a tool that was added by hand, with its settings and log.</summary>
    async Task Remove(ToolVm vm)
    {
        if (await Ask($"Remove {vm.Name} from the launcher?", "Its settings here are deleted. The program itself stays on this PC.", "Remove", "Cancel") != 0) return;
        var id = vm.Tool.Id;
        _config.Custom.RemoveAll(t => t.Id == id);
        _config.Tools.Remove(id);
        await SaveOrTell();
        Scan();
    }

    async void InfoClick(object sender, RoutedEventArgs e) => await ShowInfo(Vm(sender));

    async Task ShowInfo(ToolVm vm)
    {
        var (folder, rows) = await Task.Run(() =>
            Info.For(vm.Tool, Checker.Check(vm.Tool, Native.Listeners(), Native.Processes()), vm.LanWanted));
        if (_asking != null) return;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(118) });
        grid.ColumnDefinitions.Add(new());
        foreach (var (label, value) in rows)
        {
            var name = new TextBlock { Text = label, Foreground = (Brush)FindResource("Dim"), Margin = new(0, 5, 0, 5) };
            // Read-only boxes so that any value can be selected and copied.
            var text = new TextBox
            {
                Text = value,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                BorderThickness = new(0),
                Background = Brushes.Transparent,
                Padding = new(0),
                Margin = new(0, 5, 4, 5), // room for the line around it
                FocusVisualStyle = (Style)FindResource("Focus"), // it has no border to show the focus
            };
            System.Windows.Automation.AutomationProperties.SetName(text, label);
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetRow(name, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            grid.Children.Add(name);
            grid.Children.Add(text);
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
        var menu = new ContextMenu { PlacementTarget = HiddenButton, Placement = PlacementMode.Top };
        foreach (var vm in _tools.Where(t => t.Hidden))
        {
            var i = new MenuItem { Header = Plain("Show " + vm.Name) };
            i.Click += (_, _) => { vm.Prefs.Hidden = false; _config.Save(); ShowCards(); };
            menu.Items.Add(i);
        }
        menu.IsOpen = true;
    }
}
