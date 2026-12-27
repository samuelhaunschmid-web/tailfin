using static Tailfin.Phone.Text;

namespace Tailfin.Phone;

/// <summary>What to do on the TV once Tailfin is on it (Samsung and LG).</summary>
public sealed class DonePage : TailfinPage
{
    public DonePage(string tv) : base(T("Done", "Fertig"))
    {
        Add(
            Ui.Note("Ok", T($"Tailfin is on your {tv}.", $"Tailfin ist auf deinem {tv}.")),
            Ui.Title(T("Now on the TV", "Jetzt am Fernseher")),
            Ui.Card(
                Ui.Step(1, T("Open Tailfin", "Tailfin öffnen"), T("If it didn't open by itself, it is among the TV's apps.",
                    "Falls es nicht von selbst aufgegangen ist: Es liegt bei den Apps.")),
                Ui.Step(2, T("Scan the QR code", "QR-Code scannen"), T("Use this phone, and sign in to your Tailscale account.",
                    "Mit diesem Handy, und dann bei deinem Tailscale-Konto anmelden.")),
                Ui.Step(3, T("Choose your Jellyfin server", "Jellyfin-Server auswählen"), T("The TV finds it in your Tailscale network.",
                    "Der Fernseher findet ihn in deinem Tailscale-Netz.")),
                Ui.Step(4, T("Sign in to Jellyfin", "Bei Jellyfin anmelden"), T("Quick Connect saves typing: enter the code from the TV in Jellyfin on your phone.",
                    "Mit Quick Connect ersparst du dir das Tippen: Gib den Code vom Fernseher in Jellyfin am Handy ein."))),
            Ui.Muted(T("Both sign-ins are remembered.", "Beide Anmeldungen bleiben gespeichert.")),
            Ui.Primary(T("Finish", "Fertig"), () => Navigation.PopToRootAsync()));
    }
}

public sealed class GoogleTvPage : TailfinPage
{
    public GoogleTvPage() : base("Google TV")
    {
        Add(
            Ui.Title(T("Works with the official apps", "Klappt mit den offiziellen Apps")),
            Ui.Body(T("These TVs have Tailscale and Jellyfin in the Play Store. No developer mode is needed.",
                "Für diese Fernseher gibt es Tailscale und Jellyfin im Play Store. Du brauchst keinen Entwicklermodus.")),
            Ui.Card(
                Ui.Step(1, T("Install Tailscale on the TV", "Tailscale am TV installieren"), T("In the Play Store on this phone, choose the TV under “Install on more devices”. Or search for “Tailscale” in the Play Store on the TV.",
                    "Wähle im Play Store auf diesem Handy den Fernseher unter „Auf weiteren Geräten installieren“. Oder suche im Play Store am Fernseher nach „Tailscale“."),
                    Ui.Link("Tailscale", "https://play.google.com/store/apps/details?id=com.tailscale.ipn")),
                Ui.Step(2, T("Install Jellyfin on the TV", "Jellyfin am TV installieren"), T("The same way. It has to be “Jellyfin for Android TV”.",
                    "Genauso. Es muss „Jellyfin for Android TV“ sein."),
                    Ui.Link("Jellyfin for Android TV", "https://play.google.com/store/apps/details?id=org.jellyfin.androidtv")),
                TailscaleStep(3), JellyfinStep(4)));
    }

    internal static View TailscaleStep(int number) => Ui.Step(number, T("Open Tailscale on the TV", "Tailscale am TV öffnen"),
        T("Sign in by scanning the code with this phone, and allow the VPN connection.",
            "Zum Anmelden den Code mit diesem Handy scannen, dann die VPN-Verbindung erlauben."));

    internal static View JellyfinStep(int number) => Ui.Step(number, T("Open Jellyfin on the TV", "Jellyfin am TV öffnen"),
        T("As the server, enter its Tailscale name or address, for example http://nas:8096",
            "Gib als Server dessen Tailscale-Namen oder -Adresse ein, zum Beispiel http://nas:8096"));
}

public sealed class AppleTvPage : TailfinPage
{
    public AppleTvPage() : base("Apple TV")
    {
        Add(
            Ui.Title(T("Works with apps from the App Store", "Klappt mit Apps aus dem App Store")),
            Ui.Card(
                Ui.Step(1, T("Install Tailscale on the Apple TV", "Tailscale am Apple TV installieren"), T("It needs tvOS 17 or newer.", "Dafür ist tvOS 17 oder neuer nötig.")),
                Ui.Step(2, T("Install Swiftfin on the Apple TV", "Swiftfin am Apple TV installieren"), T("That is Jellyfin's app for Apple devices.", "Das ist die Jellyfin-App für Apple-Geräte.")),
                GoogleTvPage.TailscaleStep(3),
                Ui.Step(4, T("Open Swiftfin", "Swiftfin öffnen"), T("As the server, enter its Tailscale name or address, for example http://nas:8096",
                    "Gib als Server dessen Tailscale-Namen oder -Adresse ein, zum Beispiel http://nas:8096"))));
    }
}

/// <summary>Systems that don't run other makers' programs: why, and what helps.</summary>
public sealed class UnsupportedPage : TailfinPage
{
    public UnsupportedPage(TvSystem system) : base(system == TvSystem.Other ? T("Another system", "Anderes System") : TvSystems.Name(system))
    {
        var name = system == TvSystem.Other ? T("this system", "dieses System") : TvSystems.Name(system);
        Add(
            Ui.Title(T("Not possible on this TV itself", "Direkt auf diesem Fernseher geht es nicht")),
            Ui.Body(system switch
            {
                TvSystem.Other => T("Tailscale has to run as a program on the TV. Tailfin can only do that on Samsung and LG, and the official apps exist for Google TV, Fire TV and Apple TV.",
                    "Tailscale muss als Programm auf dem Fernseher laufen. Tailfin kann das nur auf Samsung und LG, und die offiziellen Apps gibt es für Google TV, Fire TV und Apple TV."),
                _ => T($"Tailscale has to run as a program on the TV, but {name} only runs web pages or its store's own kind of apps. So neither Tailscale nor Tailfin can be installed.",
                    $"Tailscale muss als Programm auf dem Fernseher laufen. {name} führt aber nur Webseiten oder die eigene Art von Apps aus dem Store aus. Deshalb lassen sich weder Tailscale noch Tailfin installieren."),
            }),
            Ui.Card(
                Ui.Step(1, T("Best way: a streaming stick", "Am besten: ein Streaming-Stick"), T("One with Google TV runs both official apps. Beware of newer Fire TV sticks with “Vega OS”: Tailscale doesn't support them.",
                    "Auf einem mit Google TV laufen beide offiziellen Apps. Vorsicht bei neueren Fire-TV-Sticks mit „Vega OS“: Die unterstützt Tailscale nicht.")),
                Ui.Step(2, T("At home: without Tailscale", "Zu Hause: ohne Tailscale"), T("In the same network as the server, open its address in the TV's browser, for example http://192.168.1.10:8096. Some of these TVs also have a Jellyfin app in their store.",
                    "Im selben Netz wie der Server kannst du dessen Adresse im Browser des Fernsehers öffnen, zum Beispiel http://192.168.1.10:8096. Manche dieser Fernseher haben auch eine Jellyfin-App im Store."))));
    }
}
