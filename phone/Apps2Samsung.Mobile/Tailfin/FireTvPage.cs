using System.Security.Cryptography;
using static Tailfin.Phone.Text;

namespace Tailfin.Phone;

/// <summary>Fire TVs run the official Android apps, but Amazon's store doesn't have Tailscale.</summary>
public sealed class FireTvPage : TailfinPage
{
    private readonly HttpClient _http;
    private readonly TvChooser _tv = new([AdbDevice.Port], T("No Fire TV with ADB debugging found.", "Kein Fire TV mit ADB-Debugging gefunden."));
    private readonly ProgressBlock _progress = new();

    public FireTvPage(HttpClient http) : base("Fire TV")
    {
        _http = http;
        Add(
            Ui.Title(T("Install on Fire TV", "Auf Fire TV installieren")),
            Ui.Note("Warn", T("First look under Settings › My Fire TV › About. If it says “Vega OS” or only “OS” instead of “Fire OS”, Tailscale can't be installed. Fire OS 5 and 6 are too old.",
                "Schau zuerst unter Einstellungen › Mein Fire TV › Info. Steht dort „Vega OS“ oder nur „OS“ statt „Fire OS“, lässt sich Tailscale nicht installieren. Fire OS 5 und 6 sind zu alt.")),
            Ui.Card(
                Ui.Step(1, T("Unlock the developer options", "Entwickleroptionen freischalten"), T("Under Settings › My Fire TV › About, press OK on the device's name seven times.",
                    "Drücke unter Einstellungen › Mein Fire TV › Info siebenmal OK auf dem Gerätenamen.")),
                Ui.Step(2, T("Switch on “ADB debugging”", "„ADB-Debugging“ einschalten"), T("One level up, under Developer options.", "Eine Ebene höher unter Entwickleroptionen.")),
                Ui.Step(3, T("Choose the TV", "Gerät wählen"), null, _tv)),
            Ui.Muted(T("The app downloads Tailscale and Jellyfin from their makers (about 150 MB) and sends them to the TV. The TV asks once whether this phone may connect: choose “Always allow”.",
                "Die App lädt Tailscale und Jellyfin direkt bei den Herstellern (rund 150 MB) und schickt sie an das Gerät. Dort erscheint einmal die Frage, ob sich dieses Handy verbinden darf: Wähle „Immer zulassen“.")),
            _progress,
            Ui.Primary(T("Install both apps", "Beide Apps installieren"), InstallAsync));
        Loaded += async (_, _) => { if (_tv.Ip is null) await _tv.SearchAsync(); };
    }

    private async Task InstallAsync()
    {
        if (_tv.Ip is not { } ip)
        {
            await DisplayAlert(T("Something is missing", "Es fehlt noch etwas"), T("Choose the TV first.", "Wähle zuerst das Gerät."), "OK");
            return;
        }
        DeviceDisplay.Current.KeepScreenOn = true;
        try
        {
            await Task.Run(async () =>
            {
                _progress.Show(T("Connecting…", "Verbinde…"));
                using var key = await KeyAsync();
                using var tv = await AdbDevice.ConnectAsync(ip, key, () => _progress.Show(
                    T("Look at the TV and choose “Always allow”.", "Schau auf den Fernseher und wähle „Immer zulassen“.")));
                await InstallAsync(tv, "Tailscale", "com.tailscale.ipn", Installing.FindTailscaleAsync);
                await InstallAsync(tv, "Jellyfin", "org.jellyfin.androidtv", Installing.FindJellyfinAsync);
            });
            _progress.IsVisible = false;
            await Navigation.PushAsync(new FireTvDonePage());
        }
        catch (Exception ex)
        {
            _progress.IsVisible = false;
            await DisplayAlert(T("That didn't work", "Das hat nicht geklappt"), Installing.Explain(ex), "OK");
        }
        finally { DeviceDisplay.Current.KeepScreenOn = false; }
    }

    private async Task InstallAsync(AdbDevice tv, string app, string package, Func<HttpClient, Task<(string, string)>> find)
    {
        // Amazon's store may have put it there, and that copy can't be replaced.
        if ((await tv.ShellAsync("pm list packages " + package)).Split('\n').Any(l => l.Trim() == "package:" + package))
            return;
        _progress.Show(T($"Downloading {app}…", $"Lade {app}…"));
        var (url, sha256) = await find(_http);
        var file = await Installing.DownloadAsync(_http, url, sha256, package + ".apk",
            share => _progress.Show(T($"Downloading {app}…", $"Lade {app}…"), share));
        try
        {
            await using var apk = File.OpenRead(file);
            await tv.InstallAsync(apk, apk.Length, share => _progress.Show(share < 1
                ? T($"Sending {app} to the TV…", $"Sende {app} an das Gerät…")
                : T($"The TV is installing {app}…", $"Das Gerät installiert {app}…"), share));
        }
        finally { File.Delete(file); }
    }

    // The TV remembers the phone by this key.
    private static async Task<RSA> KeyAsync()
    {
        var key = RSA.Create(2048);
        if (await SecureStorage.Default.GetAsync("adb_key") is { Length: > 0 } saved)
            key.ImportFromPem(saved);
        else
            await SecureStorage.Default.SetAsync("adb_key", key.ExportPkcs8PrivateKeyPem());
        return key;
    }
}

public sealed class FireTvDonePage : TailfinPage
{
    public FireTvDonePage() : base(T("Done", "Fertig"))
    {
        Add(
            Ui.Note("Ok", T("Tailscale and Jellyfin are on your Fire TV.", "Tailscale und Jellyfin sind auf deinem Fire TV.")),
            Ui.Title(T("Now on the TV", "Jetzt am Fernseher")),
            Ui.Card(
                GoogleTvPage.TailscaleStep(1), GoogleTvPage.JellyfinStep(2),
                Ui.Step(3, T("Switch ADB debugging off again", "ADB-Debugging wieder ausschalten"), T("It isn't needed any more.", "Du brauchst es nicht mehr."))),
            Ui.Primary(T("Finish", "Fertig"), () => Navigation.PopToRootAsync()));
    }
}
