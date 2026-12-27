// Runs the supervisor against the real x86_64 engine and against broken ones.
// Usage: Test <directory with engine-*>
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using Tailfin;

static class Test
{
    static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

    static string Get(string path)
    {
        try { return Http.GetStringAsync("http://127.0.0.1:18097" + path + "?token=t0ken").Result; }
        catch (Exception) { return ""; }
    }

    static int PostCode(string path)
    {
        try { return (int)Http.PostAsync("http://127.0.0.1:18097" + path, new StringContent("{}")).Result.StatusCode; }
        catch (Exception) { return 0; }
    }

    static void Eventually(string what, Func<bool> f)
    {
        var sw = Stopwatch.StartNew();
        while (!f())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(20)) { Console.WriteLine("FAIL " + what); Environment.Exit(1); }
            Thread.Sleep(100);
        }
        Console.WriteLine("ok   " + what);
    }

    static Process[] Engines() => Process.GetProcessesByName("engine").Where(p => !p.HasExited).ToArray();

    static string TempDir()
    {
        string d = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    static void Main(string[] args)
    {
        // As on a TV: binaries for other CPUs are tried first and refused.
        var s = new Supervisor(args[0], TempDir(), Console.WriteLine, () => { });
        s.Start();
        Eventually("engine refuses without the token", () => PostCode("/server") == 403);
        s.SetToken("t0ken");
        Eventually("engine answers after skipping foreign binaries", () => Get("/status").Contains("\"version\""));
        Eventually("crash is reported", () =>
        {
            foreach (var p in Engines()) p.Kill(); // this machine can run more than one of them
            return Get("/status").Contains("EngineFailed");
        });
        Eventually("engine is restarted", () => Get("/status").Contains("\"version\""));
        s.Stop();
        Eventually("stopping kills the engine", () => Engines().Length == 0);

        // Nothing can run: the page must get the reason.
        string broken = TempDir();
        File.WriteAllText(Path.Combine(broken, "engine-arm64"), "not a program \"quoted\"");
        var b = new Supervisor(broken, TempDir(), Console.WriteLine, () => { });
        b.Start();
        Eventually("start failure is reported", () => Get("/status").Contains("\"error\":\"arm64: "));
        Eventually("actions fail meanwhile", () => PostCode("/server") == 503);
        Eventually("start failure is in the log", () => Get("/log").StartsWith("arm64: "));
        b.Stop();

        // Exit code 0 is a wish to stop, not a crash.
        string quits = TempDir();
        File.WriteAllText(Path.Combine(quits, "engine-x86_64"), "#!/bin/sh\nexit 0\n");
        bool idle = false;
        new Supervisor(quits, TempDir(), Console.WriteLine, () => idle = true).Start();
        Eventually("idle engine ends the service", () => idle);
    }
}
