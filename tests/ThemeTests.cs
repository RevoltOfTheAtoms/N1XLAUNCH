using System.IO;
using System.Windows;
using System.Windows.Media;
using static N1XLaunch.Tests.Helpers;

namespace N1XLaunch.Tests;

/// <summary>The built-in themes, and those that people make themselves.</summary>
static class ThemeTests
{
    static (ResourceDictionary Look, List<string> Mistakes) Load(string json)
    {
        Directory.CreateDirectory(Themes.Folder);
        File.WriteAllText(Path.Combine(Themes.Folder, "Mine.json"), json);
        return Themes.Load("Mine");
    }

    static string Show(ResourceDictionary look, string key) => look[key].ToString()!;

    public static async Task Run()
    {
        _ = new Application(); // without one, WPF cannot open the built-in themes

        await Test("The built-in themes have the same settings, and the guide lists each", () =>
        {
            string Keys(string name) => string.Join(" ", Themes.Load(name).Look.Keys.Cast<string>().Order());
            foreach (var name in Themes.BuiltIn) Equal(Keys("N1X"), Keys(name));
            var guide = File.ReadAllText(Path.Combine(Repository(), "docs", "themes.md"));
            Equal("", string.Join(" ", Keys("N1X").Split(' ').Where(k => !guide.Contains($"`{k}`"))));
            return Task.CompletedTask;
        });

        await Test("A theme file changes only what it lists", () =>
        {
            var (look, mistakes) = Load("""
                {
                  // comments and a last comma are fine
                  "Base": "kickrocss", "Bg": "#0B1020", "Text": "white", "CardRadius": 14, "QuietEdge": "0, 0, 0, 3",
                  "HeadWeight": "Light", "ButtonWeight": 700, "Head": "Georgia, Segoe UI",
                }
                """);
            Equal("", string.Join(" ", mistakes));
            Equal("#FF0B1020 #FFFFFFFF 14,14,14,14 0,0,0,3 Light Bold Georgia, Segoe UI",
                string.Join(" ", new[] { "Bg", "Text", "CardRadius", "QuietEdge", "HeadWeight", "ButtonWeight", "Head" }.Select(k => Show(look, k))));
            Equal(Show(Themes.Load("KickRoCSS").Look, "Panel"), Show(look, "Panel"));
            return Task.CompletedTask;
        });

        await Test("A theme file that is too large is not read", () =>
        {
            var (look, mistakes) = Load("""{"Bg":"red"}""" + new string(' ', Files.MaxSize));
            Equal(true, mistakes.Single().Contains("larger than 256 KB"));
            Equal(Show(Themes.Load("N1X").Look, "Bg"), Show(look, "Bg"));
            return Task.CompletedTask;
        });

        await Test("A Themes folder that is a link to another computer is not opened", () =>
        {
            Load("""{"Bg":"red"}""");
            var real = Themes.Folder + " real";
            Directory.Move(Themes.Folder, real);
            try
            {
                Directory.CreateSymbolicLink(Themes.Folder, real);
                Equal(0, Themes.Load("Mine").Mistakes.Count);
                Directory.Delete(Themes.Folder);
                Directory.CreateSymbolicLink(Themes.Folder, @"\\localhost\" + real.Replace(':', '$')); // the same files, so opening it would show
                Equal("N1X KickRoCSS", string.Join(" ", Themes.Names()));
                Equal(true, Themes.Load("Mine").Mistakes.Single().Contains("on another computer"));
            }
            catch (IOException) { Console.WriteLine("      skipped: making links needs Developer Mode or an administrator"); }
            finally
            {
                if (new DirectoryInfo(Themes.Folder).Attributes is var a && a != (FileAttributes)(-1)) Directory.Delete(Themes.Folder);
                Directory.Move(real, Themes.Folder);
            }
            return Task.CompletedTask;
        });

        await Test("Mistakes in a theme file are named, and the rest of it still works", () =>
        {
            var (look, mistakes) = Load("""
                {"Base":"Other","Bg":"#12345","Panel":"ContextColor \\\\server\\a.icc 1,0","Head":"\\\\server\\fonts\\#A","HeadWeight":"Huge",
                 "CardRadius":-1,"ButtonRadius":41,"QuietRadius":"1,2","BodyMargin":"NaN","QuietEdge":11,"Line":null,"Colour":"red","Text":"#ABCDEF"}
                """);
            Equal(12, mistakes.Count);
            foreach (var name in new[] { "Base", "Bg", "Panel", "Head", "HeadWeight", "CardRadius", "ButtonRadius", "QuietRadius", "BodyMargin", "QuietEdge", "Line", "Colour" })
                Equal(true, mistakes.Any(m => m.Contains(name + " ") || m.EndsWith(name + ".")));
            Equal("#FFABCDEF", Show(look, "Text"));
            var normal = Themes.Load("N1X").Look;
            foreach (string key in normal.Keys) if (key != "Text") Equal(Show(normal, key), Show(look, key));

            foreach (var broken in new[] { "", "[]", """{"Bg":"\ud800"}""", """{"\ud800":"red"}""", "{\n\"Bg\": \"#000000\"\n\"Text\": \"red\"}" })
            {
                (look, mistakes) = Load(broken);
                Equal((1, Show(normal, "Bg")), (mistakes.Count, Show(look, "Bg")));
            }
            Equal(true, mistakes[0].StartsWith("Line 3 "));
            return Task.CompletedTask;
        });

        await Test("Theme files are found, but cannot replace a built-in theme or cost anyone their settings", () =>
        {
            Load("""{"Bg":"#000000"}""");
            File.WriteAllText(Path.Combine(Themes.Folder, "n1x.json"), """{"Bg":"#FFFFFF"}""");
            Equal("N1X KickRoCSS Mine", string.Join(" ", Themes.Names()));
            Equal("#FF111315", Show(Themes.Load("n1x").Look, "Bg"));
            Directory.Delete(Themes.Folder, true);
            Equal("N1X KickRoCSS", string.Join(" ", Themes.Names()));

            var config = Config.Load();
            config.OwnTheme = "Mine";
            config.For("themed").Port = 1;
            config.Save();
            Equal(("Mine", 1), (Config.Load().OwnTheme, Config.Load().For("themed").Port));
            // Versions before 1.2 only know these two names, and lose all settings over another one.
            Equal(true, File.ReadAllText(Path.Combine(Config.Dir, "config.json")).Contains("\"Theme\": \"N1X\""));
            return Task.CompletedTask;
        });

        await Test("The chosen theme is remembered, and the last built-in one is used when its file is gone", () =>
        {
            var config = new Config();
            Equal("N1X", Themes.InUse(config));
            Load("""{"Bg":"#000000"}""");
            Themes.Use(config, "KickRoCSS");
            Themes.Use(config, "Mine");
            Equal(("Mine", Theme.KickRoCSS), (Themes.InUse(config), config.Theme));
            config.OwnTheme = "mine"; // typed by hand
            Equal("Mine", Themes.InUse(config));
            Directory.Delete(Themes.Folder, true);
            Equal(("KickRoCSS", "mine"), (Themes.InUse(config), config.OwnTheme)); // the file can come back
            Themes.Use(config, "N1X");
            Equal(("N1X", null), (Themes.InUse(config), config.OwnTheme));
            config.Theme = (Theme)7;
            Equal("N1X", Themes.InUse(config));
            return Task.CompletedTask;
        });
    }

    static string Repository()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "CLAUDE.md"))) folder = Path.GetDirectoryName(folder)!;
        return folder;
    }
}
