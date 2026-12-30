using System.Diagnostics;
using System.Runtime.InteropServices;

// What the Copilot key starts. Windows only offers packaged apps for that key, and anything a packaged app
// starts runs inside its package too. So this small program is packaged, and the launcher is not.
[DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

AllowSetForegroundWindow(-1); // let the launcher come to the front
if (EventWaitHandle.TryOpenExisting("N1XLaunchDev.Show", out var show)) { show.Set(); return; }

// Explorer starts it, which keeps it outside this package.
var launcher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "N1XLaunchDev", "N1XLaunch.exe");
var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
Process.Start(Path.Combine(windows, "explorer.exe"), $"\"{launcher}\"");
