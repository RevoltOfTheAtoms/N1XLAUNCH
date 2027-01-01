using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace N1XLaunch;

/// <summary>The theme, and the menu to choose one: pointing at a theme shows it, a click keeps it, and anything else goes back.</summary>
public partial class MainWindow
{
    void SetTheme()
    {
        var name = Themes.InUse(_config);
        var (look, mistakes) = Themes.Load(name);
        Wear(name, look);
        if (mistakes.Count > 0) Tell($"The theme {name} has mistakes", string.Join("\n", mistakes));
    }

    void Wear(string name, ResourceDictionary look)
    {
        ThemeButton.Content = "Theme: " + (name.Length > 20 ? name[..19] + "…" : name); // a long one has no room
        Preview(look);
    }

    void Preview(ResourceDictionary look)
    {
        var themes = App.Current.Resources.MergedDictionaries;
        if (themes[0] == look) return;
        themes[0] = look;
        foreach (var t in _tools) t.Refresh(); // the status colours are looked up by the cards
    }

    ContextMenu? _themeMenu; // the last one opened

    void ThemeClick(object s, RoutedEventArgs e)
    {
        var names = Themes.Names(); // once, because a file can come or go in between
        var inUse = Themes.InUse(_config, names);
        var themes = names.Select(name => (Name: name, Theme: Themes.Load(name))).ToList();
        var kept = themes.First(t => t.Name == inUse).Theme.Look;
        Wear(inUse, kept); // its file can have changed since it was read

        bool chosen = false;
        var menu = _themeMenu = new ContextMenu { PlacementTarget = ThemeButton, Placement = PlacementMode.Top };
        foreach (var (name, theme) in themes)
        {
            if (menu.Items.Count == Themes.BuiltIn.Length) menu.Items.Add(new Separator());
            var item = ThemeItem(name, theme.Look, theme.Mistakes.Count, name == inUse);
            item.Click += async (_, _) =>
            {
                chosen = true;
                Themes.Use(_config, name);
                SetTheme();
                await SaveOrTell();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var folder = new MenuItem { Header = "Open themes folder" };
        folder.Click += (_, _) => OpenThemes();
        menu.Items.Add(folder);

        // The mouse and the arrow keys both highlight an item. Nothing is highlighted once the mouse leaves or the menu closes.
        var items = menu.Items.OfType<MenuItem>().ToList();
        void Show()
        {
            if (chosen || menu != _themeMenu) return; // a menu that was opened after this one decides now
            Preview(items.Find(i => menu.IsOpen && i.IsHighlighted)?.Tag as ResourceDictionary ?? kept);
        }
        // A click comes after both, so this waits for it. Otherwise the old theme would show in between.
        EventHandler changed = (_, _) => Dispatcher.BeginInvoke(Show, DispatcherPriority.Background);
        var highlight = DependencyPropertyDescriptor.FromProperty(MenuItem.IsHighlightedProperty, typeof(MenuItem));
        foreach (var item in items) highlight.AddValueChanged(item, changed);
        menu.Opened += (_, _) => items.First(i => i.IsChecked).Focus();
        menu.Closed += (s, e) =>
        {
            foreach (var item in items) highlight.RemoveValueChanged(item, changed); // or they stay in memory
            changed(s, e);
        };
        menu.IsOpen = true;
    }

    static MenuItem ThemeItem(string name, ResourceDictionary look, int mistakes, bool inUse)
    {
        var swatch = new UniformGrid { Rows = 1, Width = 36, Height = 16 };
        foreach (var colour in new[] { "Bg", "Line", "PrimaryBg" }) swatch.Children.Add(new Border { Background = (Brush)look[colour] });
        var frame = new Border { Child = swatch, BorderThickness = new(1), VerticalAlignment = VerticalAlignment.Center };
        frame.SetResourceReference(Border.BorderBrushProperty, "Dim");

        var tick = new TextBlock
        {
            Text = inUse ? "\uE73E" : "",
            FontFamily = new("Segoe Fluent Icons"),
            Width = 14,
            Margin = new(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var note = new TextBlock { Text = mistakes switch { 0 => "", 1 => "1 mistake", _ => mistakes + " mistakes" }, Margin = new(16, 0, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Wait");
        DockPanel.SetDock(tick, Dock.Right);
        DockPanel.SetDock(note, Dock.Right);

        var row = new DockPanel { MinWidth = 210, MaxWidth = 380 };
        row.Children.Add(frame);
        row.Children.Add(tick);
        row.Children.Add(note);
        row.Children.Add(new TextBlock { Text = name, Margin = new(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });

        var item = new MenuItem { Header = row, Tag = look, IsCheckable = true, IsChecked = inUse };
        AutomationProperties.SetName(item, mistakes > 0 ? $"{name}, {note.Text}" : name);
        return item;
    }

    void OpenThemes()
    {
        if (!Files.StaysLocal(Config.Dir, "Themes"))
        {
            Tell("The themes folder was not opened", "It is a link to another computer.");
            return;
        }
        try
        {
            Directory.CreateDirectory(Themes.Folder);
            OpenFolder(Themes.Folder);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Tell("The themes folder could not be opened", x.Message);
        }
    }
}
