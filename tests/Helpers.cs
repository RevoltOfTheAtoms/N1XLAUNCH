using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace N1XLaunch.Tests;

/// <summary>What every test file uses.</summary>
static class Helpers
{
    /// <summary>A folder for this run. It is deleted at the end.</summary>
    public static readonly string temp = Directory.CreateTempSubdirectory("n1x-").FullName;
    /// <summary>Everything the tests started, so that nothing keeps running after them.</summary>
    public static readonly List<Process> started = new();
    public static int failed;

    public static async Task Test(string name, Func<Task> run)
    {
        try { await run(); Console.WriteLine("ok    " + name); }
        catch (Exception e) { failed++; Console.WriteLine($"FAIL  {name}\n      {e.Message}"); }
    }

    public static void Equal<T>(T expected, T actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"expected {expected?.ToString() ?? "nothing"}, got {actual?.ToString() ?? "nothing"}");
    }

    public static string Script(string name, string text)
    {
        var file = Path.Combine(temp, name);
        File.WriteAllText(file, text);
        return file;
    }

    public static Process Start(Tool tool)
    {
        var p = Runner.Start(tool, lan: false)!;
        started.Add(p);
        return p;
    }

    public static Status Check(Tool tool) => Checker.Check(tool, Native.Listeners(), Native.Processes());

    public static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public static async Task Until(Func<bool> done, string what)
    {
        for (var t = Stopwatch.StartNew(); !done(); await Task.Delay(100))
            if (t.Elapsed.TotalSeconds > 20) throw new Exception("Gave up waiting for " + what);
    }
}
