// Tests with real files and processes. Run: dotnet run --project tests
using System.IO;
using N1XLaunch.Tests;
using static N1XLaunch.Tests.Helpers;

Environment.SetEnvironmentVariable("N1XLAUNCH_DATA", Path.Combine(temp, "data")); // before Config is first used
Environment.SetEnvironmentVariable("NoDefaultCurrentDirectoryInExePath", null); // some terminals set it, and it hides planted programs

await ReleaseTests.Run();
await SettingsTests.Run();
await ThemeTests.Run();
await ScriptTests.Run();
await DiscoveryTests.Run();
await StartStopTests.Run();

foreach (var p in started) if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(); }
for (int i = 0; ; i++) // a file can stay locked for a moment
    try { Directory.Delete(temp, true); break; }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (i == 10) break; await Task.Delay(300); }
Console.WriteLine(failed == 0 ? "All tests passed." : $"{failed} failed.");
return failed;
