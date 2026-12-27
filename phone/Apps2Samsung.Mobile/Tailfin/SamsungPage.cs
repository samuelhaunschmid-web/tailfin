using Apps2Samsung.Certificate;
using Apps2Samsung.Install;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Mobile.Localization;
using Apps2Samsung.Mobile.Pages;
using Apps2Samsung.Mobile.Services;
using Apps2Samsung.Sdb;
using static Tailfin.Phone.Text;

namespace Tailfin.Phone;

/// <summary>Samsung: upstream's way to install, with Tailfin as the only app.</summary>
public sealed class SamsungPage : TailfinPage
{
    private static readonly Version Oldest = new(5, 5); // older ones don't let apps start programs

    private readonly TvSelection _tv;
    private readonly ISdbEngine _sdb;
    private readonly CertificateFlow _certificates;
    private readonly WgtInstaller _installer;
    private readonly Label _status = Ui.Muted("");
    private readonly Picker _found = new() { IsVisible = false };
    private bool _filling;

    public SamsungPage(TvSelection tv, ISdbEngine sdb, CertificateFlow certificates, WgtInstaller installer) : base("Samsung")
    {
        (_tv, _sdb, _certificates, _installer) = (tv, sdb, certificates, installer);
        _found.SelectedIndexChanged += (_, _) => { if (!_filling) _tv.Select(_found.SelectedIndex); };
        Add(
            Ui.Title(T("Install on Samsung", "Auf Samsung installieren")),
            Ui.Body(T("For Samsung TVs from 2020 on (Tizen 5.5 or newer). Older ones don't let apps run Tailscale.",
                "Für Samsung-Fernseher ab 2020 (Tizen 5.5 oder neuer). Auf älteren dürfen Apps kein Tailscale ausführen.")),
            Ui.Card(
                Ui.Step(1, T("Have a Samsung account ready", "Samsung-Konto bereithalten"), T("Samsung only allows apps that are signed with an account. A free one will do, and the TV doesn't have to be signed in. You sign in on Samsung's own page during the installation.",
                    "Samsung erlaubt nur Apps, die mit einem Konto signiert sind. Ein kostenloses reicht, und am Fernseher musst du nicht angemeldet sein. Du meldest dich während der Installation auf Samsungs eigener Seite an."),
                    Ui.Link(T("Create an account", "Konto anlegen"), "https://account.samsung.com")),
                Ui.Step(2, T("Choose the TV", "Fernseher wählen"), T("It has to be on, and on the same Wi-Fi.", "Er muss an sein und im selben WLAN."),
                    _status, _found,
                    Ui.Soft(T("Search again", "Erneut suchen"), _tv.ScanAsync),
                    Ui.Soft(T("Enter the IP address", "IP-Adresse eingeben"), AddByIpAsync)),
                Ui.Step(3, T("Switch on Developer Mode", "Entwicklermodus einschalten"), T("The app checks whether that is needed and shows each step, with the address the TV asks for.",
                    "Die App prüft, ob das noch nötig ist, und zeigt dir jeden Schritt, auch die Adresse, nach der der Fernseher fragt."),
                    Ui.Soft(T("Show me how", "So geht's"), ShowGuideAsync))),
            Ui.Primary(T("Install on the TV", "Auf dem TV installieren"), InstallAsync));
        Loaded += async (_, _) =>
        {
            _tv.Changed += Render;
            Render();
            if (!_tv.HasTv) await _tv.ScanAsync();
        };
        Unloaded += (_, _) => _tv.Changed -= Render;
    }

    private void Render()
    {
        _status.Text = _tv.Status;
        _filling = true;
        _found.ItemsSource = _tv.Tvs.Select(tv => tv.Label).ToList();
        _found.SelectedIndex = _tv.SelectedIndex;
        _found.IsVisible = _tv.Tvs.Count > 0;
        _filling = false;
    }

    private async Task AddByIpAsync() => await _tv.AddManualAsync(await DisplayPromptAsync(
        L10n.Get("lblManualTvIpTitle"), L10n.Get("lblManualTvIpPrompt"),
        L10n.Get("lblAdd"), L10n.Get("lblCancel"), "192.168.1.50", keyboard: Keyboard.Url));

    private async Task ShowGuideAsync()
    {
        if (await HasTvAsync())
            await Navigation.PushModalAsync(new DevModeGuidePage(_tv, _tv.LocalIps, fromInstall: false));
    }

    private async Task<bool> HasTvAsync()
    {
        if (_tv.HasTv) return true;
        await DisplayAlert(T("No TV yet", "Noch kein Fernseher"), T("Choose your TV first.", "Wähle zuerst deinen Fernseher."), "OK");
        return false;
    }

    private async Task InstallAsync()
    {
        if (!await HasTvAsync()) return;
        // The list may be older than what the user changed on the TV.
        await _tv.RefreshSelectedAsync();
        if (DevModeGuidePage.IsNeeded(_tv, _tv.LocalIps()))
        {
            var guide = new DevModeGuidePage(_tv, _tv.LocalIps, fromInstall: true);
            await Navigation.PushModalAsync(guide);
            if (!await guide.Completion) return;
        }
        var ip = _tv.Ip!;
        var name = _tv.DisplayName;
        await TizenVersionCache.ProbeAsync(_sdb, ip);
        if (TizenVersionCache.TryGet(ip) is { } version && version < Oldest)
        {
            await DisplayAlert(T("This TV is too old", "Dieser Fernseher ist zu alt"), T($"It runs Tizen {version}. Tailfin needs 5.5, which TVs have from 2020 on. A streaming stick with Google TV is the best way for it.",
                $"Er läuft mit Tizen {version}. Tailfin braucht 5.5, das haben Fernseher ab 2020. Am besten hilft hier ein Streaming-Stick mit Google TV."), "OK");
            return;
        }

        var cancel = new CancellationTokenSource();
        var progress = new InstallProgressPage("Tailfin", null, name, opensAfter: true);
        progress.CancelRequested += (_, _) => cancel.Cancel();
        void Report(string message) => MainThread.BeginInvokeOnMainThread(() => progress.Report(message));
        void Step(InstallStep step, int? percent) => MainThread.BeginInvokeOnMainThread(() => progress.SetStep(step, percent));

        _tv.IsLocked = true;
        DeviceDisplay.Current.KeepScreenOn = true;
        await Navigation.PushModalAsync(progress);
        string? file = null;
        try
        {
            Step(InstallStep.Download, null);
            file = await Installing.UnpackAsync("tailfin.wgt");
            Step(InstallStep.Certificate, null);
            var (certificate, _) = await _certificates.RunAsync(Navigation, ip, name, false, Report, cancel);
            while (true)
            {
                cancel.Token.ThrowIfCancellationRequested();
                try
                {
                    await _installer.InstallAsync(ip, file, certificate, Report, Step, cancel.Token,
                        confirmRemove: () => MainThread.InvokeOnMainThreadAsync(() => progress.DisplayAlert(
                            T("Replace the old copy?", "Alte Version ersetzen?"),
                            T("The TV can't update the Tailfin it has. If it is removed first, you have to sign in on the TV again.",
                                "Der Fernseher kann das vorhandene Tailfin nicht aktualisieren. Wird es zuerst entfernt, musst du dich am Fernseher neu anmelden."),
                            T("Replace", "Ersetzen"), L10n.Get("lblCancel"))));
                    break;
                }
                // A new certificate can be minutes ahead of the TV's clock.
                catch (CertificateNotYetValidException early)
                {
                    var wait = new CertificateWaitPage(early.Result);
                    await Navigation.PushModalAsync(wait);
                    if (!await wait.Completion) throw new OperationCanceledException(cancel.Token);
                }
            }
            await progress.CloseAsync();
            await Navigation.PushAsync(new DonePage(name));
        }
        catch (SamsungAccountEmailMissingException)
        {
            await progress.CloseAsync();
            await Navigation.PushModalAsync(new AccountEmailSheetPage());
        }
        catch (Exception ex) when (ex is OperationCanceledException or RemovalDeclinedException)
        {
            await progress.CloseAsync();
        }
        catch (Exception ex)
        {
            progress.Fail(ErrorText.Describe(ex, "samsung"));
        }
        finally
        {
            _tv.IsLocked = false;
            DeviceDisplay.Current.KeepScreenOn = false;
            if (file is not null) File.Delete(file);
        }
    }
}
