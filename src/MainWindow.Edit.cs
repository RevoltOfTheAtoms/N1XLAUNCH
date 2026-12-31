using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace N1XLaunch;

/// <summary>Adding a tool, and changing the settings of one.</summary>
public partial class MainWindow
{
    async Task Edit(ToolVm vm)
    {
        var t = vm.Tool;
        if (t.Custom) { await EditCustom(vm); return; }
        bool takesArgs = t.Kind == Kind.Server && !t.OpensManager && !t.InStartMenu && TakesArgs(t.Path, found: true);
        bool couldSetPort = t.CanSetPort; // {port} in the start options decides this too, and those can change below
        var name = Field("Name", t.Name);
        var portLabel = couldSetPort ? "Port" : "Port the launcher checks and opens (change it in the tool itself too)";
        var port = t.Kind == Kind.Server ? Field(portLabel, PortText(t)) : null;
        var args = takesArgs ? Field("Extra start options", t.Args) : null;
        int newPort = t.Port;
        while (true)
        {
            int a = await Ask("Edit " + t.Name, "", "Save", "Use detected values", "Cancel");
            if (a == 1)
            {
                vm.SetName(null);
                vm.SetArgs(null);
                newPort = t.DefaultPort;
            }
            else if (a == 0)
            {
                if (!ReadPort(port, out int p)) continue;
                if (port != null) newPort = p > 0 ? p : t.DefaultPort;
                // Store only what differs, so later changes to the tool are still detected.
                if (name.Text.Trim() is { Length: > 0 } n && n != t.Name) vm.SetName(n);
                if (args != null && args.Text.Trim() != t.Args) vm.SetArgs(args.Text.Trim());
            }
            break;
        }
        Fields.Children.Clear();
        if (newPort != t.Port) await ChangePort(vm, newPort, couldSetPort: couldSetPort);
        await SaveEdit();
        Scan();
    }

    async Task SaveEdit()
    {
        try { _config.Save(); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            await Ask("The changes were not saved", x.Message + " They last until the launcher closes.", "OK");
        }
    }

    /// <summary>
    /// A batch file that never uses %* would silently ignore extra options. Anyone can have written one that the search found,
    /// so that is read with care. One that the user chose can also be on another computer.
    /// </summary>
    public static bool TakesArgs(string file, bool found)
    {
        if (!Regex.IsMatch(file, @"\.(bat|cmd)$", RegexOptions.IgnoreCase)) return true;
        if (found) return Files.Read(Path.GetDirectoryName(file)!, Path.GetFileName(file)).Contains("%*");
        return File.Exists(file) && File.ReadAllText(file).Contains("%*");
    }

    static string PortText(Tool t) => t.Port > 0 ? t.Port.ToString() : "";

    async Task EditCustom(ToolVm vm)
    {
        var t = vm.Tool;
        if (await AskCustom("Edit " + t.Name, "Save", t, t.Path) is not { } n) return;
        bool moved = n.File != t.Path;
        bool restart = (moved || n.Port != t.Port) && (vm.Running || vm.State == State.Starting);
        if (restart)
        {
            var text = "Anything it is working on now will be interrupted.";
            if (await Ask($"Restart {t.Name} with the new settings?", text, "Restart now", "Cancel") != 0) return;
            // Stop it with its old settings, or it would no longer be found.
            if (!await StopTool(vm)) return;
        }
        if (moved) vm.Prefs.Trusted = false; // that answer was about the old folder
        t.SetUp(n.Name, n.File, n.Port, n.Args, n.Lan);
        await SaveEdit();
        Scan(); // makes a new card, so a check still running with the old settings cannot change it
        if (restart && _tools.FirstOrDefault(v => v.Tool.Id == t.Id) is { } now) await StartTool(now);
    }

    async void AddClick(object sender, RoutedEventArgs e)
    {
        if (PickFile() is not { } file) return;
        var t = new Tool
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..8],
            Custom = true,
            Name = Path.GetFileNameWithoutExtension(file),
            Description = "Added by you",
        };
        if (await AskCustom("Add a tool", "Add", t, file) is not { } n) return;
        t.SetUp(n.Name, n.File, n.Port, n.Args, n.Lan);
        _config.Custom.Add(t);
        _config.Save();
        Scan();
    }

    string? PickFile(string current = "")
    {
        var pick = new OpenFileDialog
        {
            Title = "Choose the program or script that starts the tool",
            Filter = "Programs and scripts|*.exe;*.bat;*.cmd;*.ps1;*.lnk|All files|*.*",
        };
        if (Path.GetDirectoryName(current) is { Length: > 0 } dir && Directory.Exists(dir)) pick.InitialDirectory = dir;
        return pick.ShowDialog(this) == true ? pick.FileName : null;
    }

    /// <summary>The settings of a tool added by hand. Null when cancelled.</summary>
    async Task<(string Name, string File, int Port, string Args, string Lan)?> AskCustom(
        string title, string save, Tool t, string file)
    {
        var name = Field("Name", t.Name);
        var path = Field("Location of the program or script", file);
        var browse = new Button { Content = "Browse", HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 6, 0, 0) };
        browse.Click += (_, _) => { if (PickFile(path.Text) is { } f) path.Text = f; };
        Fields.Children.Add(browse);
        var port = Field("Port, if it opens in the browser (leave empty for a normal app)", PortText(t));
        var args = Field("Start options (optional). {port} is replaced with the port above, for example --port {port}", t.Args);
        var lan = Field("Option that sets its network address (optional), for example --host {host}", t.LanArgs);
        static string Note(string file) =>
            File.Exists(file) && !TakesArgs(file, found: false) ? "This script ignores start options, because it never uses %*." : "";
        try
        {
            while (await Ask(title, Note(file), save, "Cancel") == 0)
            {
                var shown = file;
                file = path.Text.Trim().Trim('"'); // "Copy as path" adds quotes
                bool found = file != "" && (file == t.Path || Path.IsPathFullyQualified(file) && File.Exists(file));
                if (found && file != t.Path) file = Path.GetFullPath(file); // running programs are matched by their exact path
                if (!found)
                {
                    path.BorderBrush = (Brush)FindResource("Bad");
                    path.ToolTip = "There is no such file";
                }
                // Another script that ignores the options: ask once more, now with the note about it.
                bool ignored = found && file != shown && args.Text.Trim() + lan.Text.Trim() != "" && !TakesArgs(file, found: false);
                if (!ReadPort(port, out int p) || !found || ignored) continue;
                var newName = name.Text.Trim();
                return (newName != "" ? newName : t.Name, file, p, args.Text.Trim(), lan.Text.Trim());
            }
            return null;
        }
        finally { Fields.Children.Clear(); }
    }
}
