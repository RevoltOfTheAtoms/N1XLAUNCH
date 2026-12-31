using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace N1XLaunch;

public partial class MainWindow : Window
{
    /// <summary>The build adds the commit as "version+hash". Without Git there is no hash.</summary>
    static readonly string[] Release = typeof(App).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+');
    readonly Config _config = Config.Load();
    List<ToolVm> _tools = new();
    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.Register(nameof(Columns), typeof(int), typeof(MainWindow), new(3));
    public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    TaskCompletionSource<int>? _asking;
    Task? _poll;
    bool _measuring;

    public MainWindow()
    {
        InitializeComponent();
        SetTheme(_config.Theme);
        Boot.IsChecked = SignIn.Enabled;
        // The full version of a rolling build does not fit next to the commit.
        var version = Update.IsRolling(Release[0]) ? "rolling " + Release[0].Split('.')[^1] : "v" + Release[0];
        Build.Content = "Dev " + version + (Release.Length > 1 ? " · " + Release[1][..7] : "");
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
            if (e.Key == Key.Escape)
            {
                if (_asking != null) Answer(-1);
                else WindowState = WindowState.Minimized;
                e.Handled = true;
            }
            else if (e.Key == Key.F5 && _asking == null)
            {
                Scan();
                e.Handled = true;
            }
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

    void CardsResized(object s, SizeChangedEventArgs e) => Columns = Math.Max(1, (int)(e.NewSize.Width / 285));

    static void Browse(string url) => Shell(url);
    static void OpenFolder(string folder) => Shell(FolderPath(folder));
    /// <summary>
    /// Ends in a backslash, or Windows would run ComfyUI.bat when asked to open a folder called ComfyUI next to it.
    /// </summary>
    public static string FolderPath(string folder) => folder.TrimEnd('\\') + "\\";
    static void Shell(string what) => Process.Start(new ProcessStartInfo(what) { UseShellExecute = true })?.Dispose();
    /// <summary>In a menu, one underscore only marks the next letter as a shortcut.</summary>
    static string Plain(string text) => text.Replace("_", "__");

    bool Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Tell("Could not copy", "Another program is using the clipboard. Try again.");
            return false;
        }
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
