using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Tailfin
{
    // Runs the engine binary and restarts it when it fails. While it is down,
    // this answers on the engine's API port with the reason, because a TV
    // offers no other way to see it.
    sealed class Supervisor
    {
        public const int ApiPort = 18097;

        // Nothing reliably tells which of these a TV can run: many have a
        // 64-bit CPU with a 32-bit system. So try them, fastest first.
        private static readonly string[] Architectures = { "arm64", "armv7", "x86_64", "x86" };

        private readonly string _binaries;
        private readonly string _data;
        private readonly Action<string> _log;
        private readonly Action _onIdle;
        private readonly object _gate = new object();
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private Process _process;

        public Supervisor(string binaries, string data, Action<string> log, Action onIdle)
        {
            _binaries = binaries;
            _data = data;
            _log = log;
            _onIdle = onIdle;
        }

        public void Start()
        {
            new Thread(Run) { IsBackground = true, Name = "engine" }.Start();
        }

        // Takes effect at once; the engine reads the file on every request.
        public void SetToken(string token)
        {
            Directory.CreateDirectory(StateDirectory);
            File.WriteAllText(Path.Combine(StateDirectory, "token"), token);
        }

        private string StateDirectory => Path.Combine(_data, "engine-state");

        public void Stop()
        {
            lock (_gate)
            {
                _stop.Set();
                try { _process?.Kill(); } catch (Exception) { } // already gone
            }
        }

        private void Run()
        {
            string works = null;
            int delaySeconds = 3;
            while (!_stop.WaitOne(0))
            {
                var errors = new List<string>();
                foreach (string arch in works != null ? new[] { works } : Architectures)
                {
                    if (_stop.WaitOne(0)) return;
                    var ran = Stopwatch.StartNew();
                    string error;
                    try { error = RunOnce(arch); }
                    catch (FileNotFoundException) { continue; } // not in this package
                    catch (Exception ex) { error = ex.Message; }
                    if (_stop.WaitOne(0)) return;
                    if (error == null)
                    {
                        _log("engine finished");
                        _onIdle();
                        return;
                    }
                    _log(arch + ": " + error);
                    errors.Add(arch + ": " + error);
                    if (ran.Elapsed > TimeSpan.FromSeconds(20))
                    {
                        works = arch;
                        delaySeconds = 1;
                        break;
                    }
                }
                if (errors.Count == 0) errors.Add("the package contains no engine");
                Report(string.Join("\n", errors), TimeSpan.FromSeconds(delaySeconds));
                delaySeconds = Math.Min(delaySeconds * 2, 30);
            }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int chmod(string path, uint mode);

        // Returns null when the engine finished on its own accord, else the error.
        private string RunOnce(string arch)
        {
            string packaged = Path.Combine(_binaries, "engine-" + arch);
            if (!File.Exists(packaged)) throw new FileNotFoundException(packaged);

            // Installed files are not executable, so run a copy. Delete the old
            // one first: writing to it fails while an earlier engine still runs.
            string exe = Path.Combine(_data, "engine");
            File.Delete(exe);
            File.Copy(packaged, exe);
            if (chmod(exe, 0x1C0) != 0) // 0700
                return "chmod failed, errno " + Marshal.GetLastWin32Error();

            var last = new Queue<string>();
            DataReceivedEventHandler onLine = (s, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                lock (last)
                {
                    last.Enqueue(e.Data);
                    if (last.Count > 5) last.Dequeue();
                }
            };
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "-dir \"" + StateDirectory + "\"",
                    UseShellExecute = false,
                    // The engine exits when this pipe closes, which also happens
                    // when the TV kills this service.
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            using (process)
            {
                process.OutputDataReceived += onLine;
                process.ErrorDataReceived += onLine;
                lock (_gate)
                {
                    if (_stop.WaitOne(0)) return null;
                    process.Start();
                    _process = process;
                }
                _log("started " + arch + ", pid " + process.Id);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                lock (_gate) _process = null;
                if (process.ExitCode == 0) return null;
                lock (last)
                    return "exit code " + process.ExitCode + "\n" + string.Join("\n", last);
            }
        }

        // Answers requests with the error for the given time.
        private void Report(string error, TimeSpan duration)
        {
            var until = Stopwatch.StartNew();
            var listener = new TcpListener(IPAddress.Loopback, ApiPort);
            try
            {
                // The engine may have died with connections open.
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start();
                while (until.Elapsed < duration && !_stop.WaitOne(50))
                    while (listener.Pending())
                        using (var client = listener.AcceptTcpClient())
                            Answer(client, error);
            }
            catch (SocketException ex) { _log("reporting the error: " + ex.Message); }
            finally { listener.Stop(); }
            var left = duration - until.Elapsed;
            if (left > TimeSpan.Zero) _stop.WaitOne(left);
        }

        private static void Answer(TcpClient client, string error)
        {
            try
            {
                client.ReceiveTimeout = client.SendTimeout = 1000;
                var stream = client.GetStream();
                var buffer = new byte[4096];
                string request = "";
                int n;
                while (!request.Contains("\r\n\r\n") && request.Length < 16384 &&
                       (n = stream.Read(buffer, 0, buffer.Length)) > 0)
                    request += Encoding.ASCII.GetString(buffer, 0, n);
                bool status = request.StartsWith("GET /status", StringComparison.Ordinal);
                bool ok = status || request.StartsWith("GET /log", StringComparison.Ordinal);
                byte[] body = Encoding.UTF8.GetBytes(
                    status ? "{\"state\":\"EngineFailed\",\"error\":" + Json(error) + "}" : error);
                byte[] head = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 " + (ok ? "200 OK" : "503 Service Unavailable") +
                    "\r\nContent-Type: " + (status ? "application/json" : "text/plain") +
                    "; charset=utf-8\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: no-store\r\nContent-Length: " +
                    body.Length + "\r\nConnection: close\r\n\r\n");
                stream.Write(head, 0, head.Length);
                stream.Write(body, 0, body.Length);
            }
            catch (IOException) { } // the page went away
        }

        private static string Json(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }
}
