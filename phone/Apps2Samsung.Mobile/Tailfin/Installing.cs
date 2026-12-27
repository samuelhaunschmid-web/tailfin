using System.Security.Cryptography;
using System.Text.Json;
using static Tailfin.Phone.Text;

namespace Tailfin.Phone;

/// <summary>A line of text and a bar for work that takes a while.</summary>
public sealed class ProgressBlock : VerticalStackLayout
{
    private readonly Label _label = Ui.Body("");
    private readonly ProgressBar _bar = new() { ProgressColor = Ui.C("Accent") };

    public ProgressBlock()
    {
        Spacing = 8;
        IsVisible = false;
        Add(_label);
        Add(_bar);
    }

    /// <param name="share">0 to 1.</param>
    public void Show(string text, double share = 0) => MainThread.BeginInvokeOnMainThread(() =>
    {
        IsVisible = true;
        _label.Text = text;
        _bar.Progress = share;
    });
}

public static class Installing
{
    /// <summary>One of the TV packages in this app, as a file.</summary>
    public static async Task<string> UnpackAsync(string name)
    {
        var path = Path.Combine(FileSystem.CacheDirectory, name);
        await using var from = await FileSystem.OpenAppPackageFileAsync(name);
        await using var to = File.Create(path);
        await from.CopyToAsync(to);
        return path;
    }

    /// <summary>The current release of an official Android TV app, for Fire TV.</summary>
    public static async Task<(string Url, string Sha256)> FindTailscaleAsync(HttpClient http)
    {
        const string site = "https://pkgs.tailscale.com/stable/";
        using var latest = await SendAsync(http, HttpMethod.Head, site + "tailscale-android-universal-latest.apk");
        // Redirected to the file with the version in its name, which has a checksum next to it.
        var url = latest.RequestMessage!.RequestUri!.ToString();
        return (url, (await http.GetStringAsync(url + ".sha256")).Trim());
    }

    public static async Task<(string Url, string Sha256)> FindJellyfinAsync(HttpClient http)
    {
        using var reply = await SendAsync(http, HttpMethod.Get, "https://api.github.com/repos/jellyfin/jellyfin-androidtv/releases/latest");
        using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
        var apk = json.RootElement.GetProperty("assets").EnumerateArray()
            .First(a => a.GetProperty("name").GetString()!.EndsWith("-release.apk", StringComparison.Ordinal));
        return (apk.GetProperty("browser_download_url").GetString()!, apk.GetProperty("digest").GetString()!.Replace("sha256:", ""));
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.UserAgent.ParseAdd("Tailfin"); // GitHub wants one
        var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        reply.EnsureSuccessStatusCode();
        return reply;
    }

    /// <summary>Downloads a file and checks it.</summary>
    public static Task<string> DownloadAsync(HttpClient http, string url, string sha256, string name, Action<double> progress) => Task.Run(async () =>
    {
        var path = Path.Combine(FileSystem.CacheDirectory, name);
        using var reply = await SendAsync(http, HttpMethod.Get, url);
        var length = reply.Content.Headers.ContentLength ?? 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var from = await reply.Content.ReadAsStreamAsync())
        await using (var to = File.Create(path))
        {
            var buffer = new byte[128 * 1024];
            long done = 0;
            int n;
            while ((n = await from.ReadAsync(buffer)) > 0)
            {
                hash.AppendData(buffer, 0, n);
                await to.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                if (length > 0) progress((double)done / length);
            }
        }
        if (Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            return path;
        File.Delete(path);
        throw new InvalidDataException(T("The download is damaged.", "Der Download ist beschädigt."));
    });

    /// <summary>What went wrong, in words that say what to do.</summary>
    public static string Explain(Exception ex) => ex is not TvException tv ? Apps2Samsung.Mobile.Services.ErrorText.Describe(ex, "tailfin") : tv.Problem switch
    {
        TvProblem.KeyServerOff => T("The TV doesn't hand out its key. Open the Developer Mode app on the TV and switch on “Key Server”. Phone and TV have to be on the same Wi-Fi.",
            "Der Fernseher gibt seinen Schlüssel nicht her. Öffne am Fernseher die App „Developer Mode“ und schalte „Key Server“ ein. Handy und Fernseher müssen im selben WLAN sein."),
        TvProblem.WrongPassphrase => T("The passphrase doesn't fit. It has six characters; upper and lower case matter.",
            "Die Passphrase passt nicht. Sie hat sechs Zeichen; Groß- und Kleinschreibung zählen."),
        TvProblem.DeveloperModeOff => T("The TV refuses the connection. Check that “Dev Mode Status” is on in the Developer Mode app and that the TV has restarted since.",
            "Der Fernseher lehnt die Verbindung ab. Prüfe in der App „Developer Mode“, ob „Dev Mode Status“ an ist und der Fernseher danach neu gestartet hat."),
        TvProblem.AdbOff => T("The TV doesn't answer. Switch on “ADB debugging” in its developer options.",
            "Das Gerät antwortet nicht. Schalte in den Entwickleroptionen „ADB-Debugging“ ein."),
        TvProblem.NotAllowed => T("The connection wasn't allowed on the TV. Try again and choose “Always allow” there.",
            "Die Verbindung wurde am Fernseher nicht erlaubt. Versuch es noch einmal und wähle dort „Immer zulassen“."),
        TvProblem.InstallFailed => T("The TV didn't install the app: ", "Der Fernseher hat die App nicht installiert: ") + tv.Message,
        _ => T("Developer Mode couldn't be extended: ", "Der Entwicklermodus ließ sich nicht verlängern: ") + tv.Message,
    };
}

/// <summary>Finds TVs of one kind, or takes an address, and says which one is chosen.</summary>
public sealed class TvChooser : VerticalStackLayout
{
    private readonly int[] _ports;
    private readonly string _notFound;
    private readonly Label _status = Ui.Muted("");
    private readonly Picker _found = new() { IsVisible = false };
    private readonly Entry _address = new() { Placeholder = "192.168.1.50", Keyboard = Keyboard.Url, IsVisible = false };

    public TvChooser(int[] ports, string notFound)
    {
        _ports = ports;
        _notFound = notFound;
        Spacing = 6;
        Add(_status);
        Add(_found);
        Add(_address);
        Add(Ui.Soft(T("Search again", "Erneut suchen"), SearchAsync));
        AutomationProperties.SetName(_address, T("The TV's IP address", "IP-Adresse des Fernsehers"));
    }

    /// <summary>The chosen TV; null without one.</summary>
    public string? Ip => _address.IsVisible
        ? System.Net.IPAddress.TryParse(_address.Text?.Trim(), out var ip) ? ip.ToString() : null
        : _found.SelectedItem as string;

    public async Task SearchAsync()
    {
        _status.Text = T("Searching your Wi-Fi…", "Suche im WLAN…");
        var found = await Task.Run(() => TvFinder.FindAsync(Apps2Samsung.Mobile.Services.LocalNetworks.Enumerate(), _ports));
        _found.ItemsSource = found.ToList();
        _found.SelectedIndex = found.Count > 0 ? 0 : -1;
        _found.IsVisible = found.Count > 0;
        _address.IsVisible = found.Count == 0;
        _status.Text = found.Count switch
        {
            0 => _notFound + " " + T("Or enter its IP address:", "Oder gib die IP-Adresse ein:"),
            1 => T("Found your TV:", "Fernseher gefunden:"),
            _ => T("Found several; choose yours:", "Mehrere gefunden; wähle deinen:"),
        };
    }
}
