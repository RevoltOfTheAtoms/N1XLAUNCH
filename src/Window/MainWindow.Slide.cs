using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace N1XLaunch;

/// <summary>The Copilot key slides the launcher up from the bottom of the screen, and back down.</summary>
public partial class MainWindow
{
    const double SlideMs = 380;

    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Screen { public int Size; public Bounds All, Work; public int Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref Screen screen);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("dwmapi.dll")] static extern int DwmGetCompositionTimingInfo(IntPtr window, ref Timing timing);
    /// <summary>DWM_TIMING_INFO, with only the fields used here.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 292)] struct Timing { [FieldOffset(0)] public int Size; [FieldOffset(28)] public long LastRefresh; }

    IntPtr Handle => new WindowInteropHelper(this).Handle;
    volatile Move? _move;   // the slide in progress
    bool _sliding => _move != null;

    /// <summary>One slide. 0 is up, 1 is just below the screen.</summary>
    sealed class Move(bool up, double from)
    {
        public readonly bool Up = up;
        public readonly double From = from;
        public double At = from;
    }

    /// <summary>At sign-in there is only the tray icon. The window gets its handle now, because sliding up needs it.</summary>
    public void StayInTray()
    {
        WindowState = WindowState.Minimized;
        new WindowInteropHelper(this).EnsureHandle();
    }

    /// <summary>The first time the launcher opens, except at sign-in.</summary>
    public void ShowSliding()
    {
        if (!SystemParameters.ClientAreaAnimation) { Show(); return; }
        new WindowInteropHelper(this).EnsureHandle();
        Cloak(true);
        Show();
        SlideUp();
    }

    void SlideUp()
    {
        // Windows Settings > Accessibility > Visual effects > Animation effects
        if (!SystemParameters.ClientAreaAnimation) { BringUp(); return; }
        // Hidden until it is below the screen, or it would flash at the top first.
        Cloak(true);
        WindowState = WindowState.Maximized;
        Show();
        MoveTo(1);
        Cloak(false);
        Slide(up: true, from: 1);
        Activate();
    }

    void SlideDown()
    {
        if (!SystemParameters.ClientAreaAnimation) { WindowState = WindowState.Minimized; return; }
        Slide(up: false, from: 0);
    }

    void TurnAround() { if (_move is { } m) Slide(!m.Up, Volatile.Read(ref m.At)); }

    void Slide(bool up, double from)
    {
        var move = new Move(up, from);
        bool turning = _sliding;
        _move = move; // stops the previous one
        Topmost = true; // above the taskbar
        var window = Handle;
        var screen = ScreenBounds();
        // A thread of its own, in step with the screen: WPF's own frames come too unevenly for this.
        var thread = new Thread(() => Run(move, window, screen, framesToSkip: turning ? 0 : 2))
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
        };
        // Loaded comes after drawing, so a window that was minimised has its content before it moves.
        Dispatcher.BeginInvoke(thread.Start, DispatcherPriority.Loaded);
    }

    void Run(Move move, IntPtr window, Bounds screen, int framesToSkip)
    {
        long start = 0;
        for (double t = 0; t < 1 && _move == move;)
        {
            if (DwmFlush() != 0) Thread.Sleep(5);
            if (framesToSkip-- > 0) continue;
            // The time of the refresh, not of this line, keeps the steps even.
            var timing = new Timing { Size = Marshal.SizeOf<Timing>() };
            long now = DwmGetCompositionTimingInfo(0, ref timing) == 0 ? timing.LastRefresh : Stopwatch.GetTimestamp();
            if (start == 0) { start = now; continue; }
            t = Math.Clamp((now - start) * 1000.0 / Stopwatch.Frequency / SlideMs, 0, 1);
            var at = move.From + ((move.Up ? 0 : 1) - move.From) * t * t * (3 - 2 * t); // soft start and landing
            Volatile.Write(ref move.At, at);
            if (_move == move) Place(window, screen, at);
        }
        Dispatcher.BeginInvoke(() => Finish(move), DispatcherPriority.Send);
    }

    void Finish(Move move)
    {
        if (_move != move)
        {
            if (!_sliding && WindowState == WindowState.Maximized) MoveTo(0); // its last step may have come after it was stopped
            return;
        }
        EndSlide();
        if (move.Up) return;
        Cloak(true); // no minimise animation on top of this one
        MoveTo(0);   // Windows restores a window to where it was minimised
        WindowState = WindowState.Minimized;
        Cloak(false);
    }

    void EndSlide()
    {
        if (!_sliding) return;
        _move = null;
        Topmost = false;
    }

    Bounds ScreenBounds()
    {
        var s = new Screen { Size = Marshal.SizeOf<Screen>() };
        GetMonitorInfo(MonitorFromWindow(Handle, 2 /* nearest */), ref s);
        return s.All;
    }

    void MoveTo(double at) => Place(Handle, ScreenBounds(), at);

    static void Place(IntPtr window, Bounds screen, double at)
    {
        int top = screen.Top + (int)Math.Round((screen.Bottom - screen.Top) * at);
        SetWindowPos(window, 0, screen.Left, top, 0, 0, 0x15 /* keep size, order and focus */);
    }

    void Cloak(bool on) { int v = on ? 1 : 0; _ = DwmSetWindowAttribute(Handle, 13 /* DWMWA_CLOAK */, ref v, 4); }

    /// <summary>Esc, the tray icon or a second start can change the window while it slides.</summary>
    protected override void OnStateChanged(EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            EndSlide();
            Hide(); // only the tray icon is left
        }
        else if (WindowState == WindowState.Maximized && !_sliding) MoveTo(0); // it may have been minimised halfway
        base.OnStateChanged(e);
    }
}
