using System.Globalization;
using static Tailfin.Phone.Text;

namespace Tailfin.Phone;

/// <summary>
/// Remembers the LG TV's Developer Mode session. It ends after 1000 hours, and the TV then deletes
/// the app, unless its clock is set back before.
/// </summary>
public sealed class LgSession(HttpClient http)
{
    private const string TokenKey = "lg_session", RenewedKey = "lg_session_renewed";

    public DateTime? Renewed => DateTime.TryParse(Preferences.Get(RenewedKey, ""), CultureInfo.InvariantCulture,
        DateTimeStyles.RoundtripKind, out var time) ? time.ToLocalTime() : null;

    public Task RememberAsync(string token) => SecureStorage.Default.SetAsync(TokenKey, token);

    /// <summary>False when no TV has been set up.</summary>
    public async Task<bool> RenewAsync()
    {
        if (await SecureStorage.Default.GetAsync(TokenKey) is not { Length: > 0 } token)
            return false;
        await LgTv.RenewAsync(http, token);
        Preferences.Set(RenewedKey, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        return true;
    }

    public async Task RenewQuietlyAsync()
    {
        try { await RenewAsync(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[lg] Not renewed: {ex.Message}"); }
    }
}

public sealed class LgPage : TailfinPage
{
    private readonly HttpClient _http;
    private readonly LgSession _session;
    private readonly TvChooser _tv = new([LgTv.SshPort, LgTv.RemotePort], T("No LG TV found. Is it on, and on the same Wi-Fi?",
        "Kein LG-Fernseher gefunden. Ist er an und im selben WLAN?"));
    private readonly Entry _passphrase = new() { Placeholder = "A1B2C3", MaxLength = 12, IsTextPredictionEnabled = false, IsSpellCheckEnabled = false, Keyboard = Keyboard.Plain };
    private readonly ProgressBlock _progress = new();
    private readonly Label _renewed = Ui.Muted("");

    public LgPage(HttpClient http, LgSession session) : base("LG")
    {
        _http = http;
        _session = session;
        AutomationProperties.SetName(_passphrase, "Passphrase");
        Add(
            Ui.Title(T("Install on LG", "Auf LG installieren")),
            Ui.Note("Warn", T("New: Tailfin has not been tried on a real LG TV yet.", "Neu: Tailfin wurde noch auf keinem echten LG-Fernseher ausprobiert.")),
            Ui.Body(T("You need a free LG developer account and the TV's Developer Mode, once.",
                "Du brauchst einmalig ein kostenloses LG-Entwicklerkonto und den Entwicklermodus des Fernsehers.")),
            Ui.Card(
                Ui.Step(1, T("Create an LG developer account", "LG-Entwicklerkonto anlegen"), T("On this phone. Sign in once on that page, or the TV may refuse the account.",
                    "Auf diesem Handy. Melde dich auf der Seite einmal an, sonst lehnt der Fernseher das Konto eventuell ab."),
                    Ui.Link("developer.lge.com", "https://webostv.developer.lge.com/login")),
                Ui.Step(2, T("Install “Developer Mode” on the TV", "„Developer Mode“ am TV installieren"), T("Search for it in the LG Content Store (Apps).", "Suche im LG Content Store (Apps) danach.")),
                Ui.Step(3, T("Switch on “Dev Mode Status”", "„Dev Mode Status“ einschalten"), T("Open the app, sign in with the account and switch it on. The TV restarts.",
                    "Öffne die App, melde dich mit dem Konto an und schalte es ein. Der Fernseher startet neu.")),
                Ui.Step(4, T("Switch on “Key Server”", "„Key Server“ einschalten"), T("Open the Developer Mode app again. The passphrase is shown there as well.",
                    "Öffne die App „Developer Mode“ noch einmal. Dort steht auch die Passphrase.")),
                Ui.Step(5, T("Choose the TV", "Fernseher wählen"), null, _tv),
                Ui.Step(6, T("Enter the passphrase", "Passphrase eingeben"), T("Six characters, exactly as on the TV.", "Sechs Zeichen, genau wie am Fernseher."), _passphrase)),
            _progress,
            Ui.Primary(T("Install on the TV", "Auf dem TV installieren"), InstallAsync),
            Ui.Title(T("Keep Developer Mode on", "Entwicklermodus behalten")),
            Ui.Body(T("LG ends Developer Mode after 1000 hours, about 41 days, and then deletes Tailfin. Tailfin extends it whenever you use it on the TV, and this app does when you open it. After a longer break, extend it here.",
                "LG beendet den Entwicklermodus nach 1000 Stunden, also rund 41 Tagen, und löscht dann Tailfin. Tailfin verlängert ihn, sooft du es am Fernseher benutzt, und diese App, wenn du sie öffnest. Nach einer längeren Pause kannst du ihn hier verlängern.")),
            _renewed,
            Ui.Soft(T("Extend now", "Jetzt verlängern"), RenewAsync));
        ShowRenewed();
        Loaded += async (_, _) => { if (_tv.Ip is null) await _tv.SearchAsync(); };
    }

    private void ShowRenewed() => _renewed.Text = _session.Renewed is { } time
        ? T($"Last extended: {time:g}", $"Zuletzt verlängert: {time:g}")
        : T("Not extended yet.", "Noch nicht verlängert.");

    private async Task InstallAsync()
    {
        if (_tv.Ip is not { } ip || string.IsNullOrWhiteSpace(_passphrase.Text))
        {
            await DisplayAlert(T("Something is missing", "Es fehlt noch etwas"), T("Choose the TV and enter the passphrase.", "Wähle den Fernseher und gib die Passphrase ein."), "OK");
            return;
        }
        var passphrase = _passphrase.Text.Trim();
        DeviceDisplay.Current.KeepScreenOn = true;
        string? file = null;
        try
        {
            _progress.Show(T("Connecting…", "Verbinde…"));
            await Task.Run(async () =>
            {
                var tv = new LgTv(ip, await LgTv.FetchKeyAsync(_http, ip), passphrase);
                // First, because it also checks the passphrase before the long upload.
                string? token = null;
                try { token = await tv.ReadSessionTokenAsync(); }
                catch (TvException ex) when (ex.Problem == TvProblem.RenewFailed) { System.Diagnostics.Trace.WriteLine($"[lg] {ex.Message}"); }
                file = await Installing.UnpackAsync("tailfin.ipk");
                await using var package = File.OpenRead(file);
                await tv.InstallAsync(package, package.Length, token, share => _progress.Show(share < 1
                    ? T("Sending Tailfin to the TV…", "Sende Tailfin an den Fernseher…")
                    : T("The TV is installing…", "Der Fernseher installiert…"), share));
                if (token is not null)
                    await _session.RememberAsync(token);
            });
            await _session.RenewQuietlyAsync();
            ShowRenewed();
            _progress.IsVisible = false;
            await Navigation.PushAsync(new DonePage("LG"));
        }
        catch (Exception ex)
        {
            _progress.IsVisible = false;
            await DisplayAlert(T("That didn't work", "Das hat nicht geklappt"), Installing.Explain(ex), "OK");
        }
        finally
        {
            DeviceDisplay.Current.KeepScreenOn = false;
            if (file is not null) File.Delete(file);
        }
    }

    private async Task RenewAsync()
    {
        try
        {
            var done = await _session.RenewAsync();
            ShowRenewed();
            await DisplayAlert("LG", done
                ? T("Extended by another 1000 hours.", "Wieder für 1000 Stunden verlängert.")
                : T("Install Tailfin on the TV first.", "Installiere zuerst Tailfin auf dem Fernseher."), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(T("That didn't work", "Das hat nicht geklappt"), Installing.Explain(ex) + "\n\n" +
                T("In the Developer Mode app on the TV, choose “Extend”.", "Wähle in der App „Developer Mode“ am Fernseher „Extend“."), "OK");
        }
    }
}
