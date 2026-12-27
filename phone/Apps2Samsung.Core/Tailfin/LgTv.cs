using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Tailfin;

/// <summary>
/// Installs a package on an LG TV in Developer Mode, the way LG's own ares-install does: the TV
/// hands out an SSH key that the passphrase on its screen unlocks, takes the package over SSH and
/// installs it when told to on its message bus ("Luna").
/// </summary>
public sealed class LgTv(string ip, string key, string passphrase)
{
    public const string AppId = "org.tailfin.app";
    public const int SshPort = 9922;
    public const int KeyServerPort = 9991;
    /// <summary>Open on every LG TV that is on, Developer Mode or not.</summary>
    public const int RemotePort = 3000;

    private const string TempDir = "/media/developer/temp";

    /// <summary>For tests, which can't use the TV's ports.</summary>
    internal int Port { get; init; } = SshPort;

    /// <summary>Fetches the TV's key; the passphrase is not checked yet.</summary>
    public static async Task<string> FetchKeyAsync(HttpClient http, string ip, CancellationToken ct = default, int port = KeyServerPort)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            var key = await http.GetStringAsync($"http://{ip}:{port}/webos_rsa", limit.Token).ConfigureAwait(false);
            if (key.Contains("PRIVATE KEY", StringComparison.Ordinal))
                return key;
            throw new TvException(TvProblem.KeyServerOff, "the answer is not a key");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new TvException(TvProblem.KeyServerOff, ex.Message, ex);
        }
    }

    /// <summary>Uploads and installs the package, then opens the app.</summary>
    /// <param name="token">From <see cref="ReadSessionTokenAsync"/>, for Tailfin to renew the session on the TV.</param>
    /// <param name="progress">Share of the upload that is done, 0 to 1.</param>
    public Task InstallAsync(Stream package, long length, string? token, Action<double>? progress, CancellationToken ct = default) =>
        Run(async client =>
        {
            var file = $"{TempDir}/tailfin.ipk";
            await Execute(client, $"/bin/mkdir -p {TempDir}", ct).ConfigureAwait(false);
            try
            {
                var hash = await Upload(client, package, length, file, progress, ct).ConfigureAwait(false);
                var sum = (await Execute(client, $"/usr/bin/md5sum {file}", ct).ConfigureAwait(false)).Trim();
                // Some TVs have no md5sum; LG's tool goes on without, too.
                if (sum.Length >= 32 && !sum.StartsWith(hash, StringComparison.OrdinalIgnoreCase))
                    throw new TvException(TvProblem.InstallFailed, "the package arrived damaged");
                // From here on the TV finishes on its own.
                await Luna(client, "com.webos.appInstallService/dev/install",
                    JsonSerializer.Serialize(new { id = "com.ares.defaultName", ipkUrl = file, subscribe = true }),
                    InstallFinished, TimeSpan.FromMinutes(5)).ConfigureAwait(false);
            }
            finally
            {
                try { await Execute(client, $"/bin/rm -f {file}", CancellationToken.None).ConfigureAwait(false); }
                catch (Exception) { } // the connection is gone; the next install overwrites it
            }
            if (token is not null) // letters and digits only
                await Execute(client, $"echo {token} > {TempDir}/tailfin-devmode", ct).ConfigureAwait(false);
            await Luna(client, "com.webos.applicationManager/launch",
                JsonSerializer.Serialize(new { id = AppId }), _ => true, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        }, ct);

    /// <summary>
    /// The token of the Developer Mode session. When the session ends, after 1000 hours, the TV
    /// deletes the app, so <see cref="RenewAsync"/> has to be called with this in time.
    /// </summary>
    public async Task<string> ReadSessionTokenAsync(CancellationToken ct = default)
    {
        var token = "";
        await Run(async client => token = (await Execute(client, "/bin/cat /var/luna/preferences/devmode_enabled", ct).ConfigureAwait(false)).Trim(), ct)
            .ConfigureAwait(false);
        // Without a session the file says "true" or is missing.
        return Regex.IsMatch(token, "^[0-9A-Za-z]{16,}$") ? token
            : throw new TvException(TvProblem.RenewFailed, "the TV has no Developer Mode session");
    }

    /// <summary>Sets the session's clock back to 1000 hours. Works without the TV.</summary>
    public static async Task RenewAsync(HttpClient http, string token, CancellationToken ct = default)
    {
        string answer;
        try
        {
            answer = await http.GetStringAsync(
                "https://developer.lge.com/secure/ResetDevModeSession.dev?sessionToken=" + Uri.EscapeDataString(token), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new TvException(TvProblem.RenewFailed, ex.Message, ex);
        }
        if (!Renewed(answer))
            throw new TvException(TvProblem.RenewFailed, answer.Length > 200 ? answer[..200] : answer);
    }

    internal static bool Renewed(string answer)
    {
        try
        {
            using var json = JsonDocument.Parse(answer);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("result", out var result) && result.GetString() == "success";
        }
        catch (JsonException) { return false; }
    }

    private async Task Run(Func<SshClient, Task> action, CancellationToken ct)
    {
        PrivateKeyFile file;
        try
        {
            // Ends without a line break on some TVs.
            file = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(key.Trim() + "\n")), passphrase);
        }
        catch (Exception ex) when (ex is SshException or CryptographicException or InvalidOperationException
            || ex.GetType().Namespace?.StartsWith("Org.BouncyCastle", StringComparison.Ordinal) == true)
        {
            throw new TvException(TvProblem.WrongPassphrase, ex.Message, ex);
        }
        using (file)
        using (var client = new SshClient(new ConnectionInfo(ip, Port, "prisoner", new PrivateKeyAuthenticationMethod("prisoner", file))
        {
            Timeout = TimeSpan.FromSeconds(15),
        }))
        {
            client.KeepAliveInterval = TimeSpan.FromSeconds(15);
            try
            {
                await client.ConnectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or SshException)
            {
                throw new TvException(TvProblem.DeveloperModeOff, ex.Message, ex);
            }
            await action(client).ConfigureAwait(false);
        }
    }

    private static async Task<string> Execute(SshClient client, string command, CancellationToken ct)
    {
        using var run = client.CreateCommand(command);
        run.CommandTimeout = TimeSpan.FromSeconds(60);
        await run.ExecuteAsync(ct).ConfigureAwait(false);
        return run.Result; // empty if it failed
    }

    /// <returns>The MD5 of what was sent.</returns>
    // Not SFTP: TVs don't offer it.
    private static async Task<string> Upload(
        SshClient client, Stream package, long length, string file, Action<double>? progress, CancellationToken ct)
    {
        using var command = client.CreateCommand($"/bin/cat > {file}");
        var running = command.ExecuteAsync(ct);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        await using (var input = command.CreateInputStream())
        {
            var buffer = new byte[32 * 1024];
            long sent = 0;
            int n;
            while ((n = await package.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, n);
                await input.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                sent += n;
                progress?.Invoke((double)sent / length);
            }
        }
        await running.ConfigureAwait(false);
        if (command.ExitStatus is not (null or 0))
            throw new TvException(TvProblem.InstallFailed, command.Error.Trim());
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // Calls the TV's message bus and reads answers until done says it was the last.
    private static async Task Luna(SshClient client, string method, string payload, Func<JsonElement, bool> done, TimeSpan timeout)
    {
        using var limit = new CancellationTokenSource(timeout);
        using var command = client.CreateCommand($"/usr/bin/luna-send-pub -i luna://{method} '{payload}'");
        // It never ends by itself. Ended by closing the connection.
        var running = command.ExecuteAsync(limit.Token);
        using var reader = new StreamReader(command.OutputStream);
        var text = "";
        try
        {
            while (true)
            {
                var line = await reader.ReadLineAsync(limit.Token).ConfigureAwait(false);
                if (line is null)
                {
                    // At the end of what has arrived so far, too.
                    if (running.IsCompleted)
                        throw new TvException(TvProblem.InstallFailed, (command.Error + " " + text).Trim());
                    await Task.Delay(100, limit.Token).ConfigureAwait(false);
                    continue;
                }
                text += line;
                JsonDocument answer;
                try { answer = JsonDocument.Parse(text); }
                catch (JsonException) { continue; } // spread over several lines
                text = "";
                using (answer)
                {
                    var root = answer.RootElement;
                    if (root.TryGetProperty("returnValue", out var ok) && ok.ValueKind == JsonValueKind.False)
                        throw new TvException(TvProblem.InstallFailed,
                            root.TryGetProperty("errorText", out var error) ? error.ToString() : root.ToString());
                    if (done(root))
                        return;
                }
            }
        }
        catch (OperationCanceledException ex)
        {
            throw new TvException(TvProblem.InstallFailed, "the TV did not answer in time", ex);
        }
        finally
        {
            limit.Cancel();
            try { await running.ConfigureAwait(false); }
            catch (Exception) { } // cancelled just now, or reported above
        }
    }

    internal static bool InstallFinished(JsonElement answer)
    {
        if (!answer.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.Object)
            return false;
        var state = details.TryGetProperty("state", out var s) ? s.ToString() : "";
        if (state.Contains("FAILED", StringComparison.OrdinalIgnoreCase))
        {
            var reason = details.TryGetProperty("reason", out var r) ? r.ToString() : state;
            // -5 with this reason is how the TV says that it is full.
            if (details.TryGetProperty("errorCode", out var code) && code.ToString() == "-5" && reason == "FAILED_IPKG_INSTALL")
                reason += " (not enough storage?)";
            throw new TvException(TvProblem.InstallFailed, reason);
        }
        return state.Contains("installed", StringComparison.OrdinalIgnoreCase)
            || state.StartsWith("SUCCESS", StringComparison.OrdinalIgnoreCase);
    }
}
