using Apps2Samsung.Mobile.Localization;
using static Tailfin.Phone.Text;

namespace Tailfin.Phone;

/// <summary>The first page: which TV is it?</summary>
public sealed class StartPage : TailfinPage
{
    private readonly IServiceProvider _services;

    public StartPage(IServiceProvider services, LgSession session) : base("Tailfin")
    {
        _services = services;
        Build();
        ToolbarItems.Add(new ToolbarItem(T("About", "Über"), null, async () => await Navigation.PushAsync(new AboutPage())));
        // The TV renews its session itself while it is used; this helps when it wasn't for weeks.
        _ = session.RenewQuietlyAsync();
    }

    private void Build() => Add(
        Ui.Title(T("Your Jellyfin on your TV", "Dein Jellyfin auf deinem Fernseher")),
        Ui.Body(T("Pick the brand of your TV. The app then shows what to do, and installs what it can by itself.",
            "Wähle die Marke deines Fernsehers. Die App zeigt dir dann, was zu tun ist, und installiert alles, was geht, gleich selbst.")),
        Ui.Card(TvSystems.Brands.Select(b => Ui.Row(b.Brand, null, () => OpenAsync(b.Brand, b.Systems))).ToArray()),
        Ui.Muted(T("Phone and TV have to be on the same Wi-Fi during the setup. Your Jellyfin server has to be in your Tailscale network already.",
            "Handy und Fernseher müssen während der Einrichtung im selben WLAN sein. Dein Jellyfin-Server muss schon in deinem Tailscale-Netz sein.")));

    private Task OpenAsync(string brand, TvSystem[] systems) => Navigation.PushAsync(
        systems.Length == 1 ? PageFor(systems[0]) : new SystemPage(brand, systems, PageFor));

    private Page PageFor(TvSystem system) => system switch
    {
        TvSystem.Samsung => ActivatorUtilities.CreateInstance<SamsungPage>(_services),
        TvSystem.Lg => ActivatorUtilities.CreateInstance<LgPage>(_services),
        TvSystem.FireTv => ActivatorUtilities.CreateInstance<FireTvPage>(_services),
        TvSystem.GoogleTv => new GoogleTvPage(),
        TvSystem.AppleTv => new AppleTvPage(),
        _ => new UnsupportedPage(system),
    };
}

/// <summary>For brands whose TVs run different systems.</summary>
public sealed class SystemPage : TailfinPage
{
    public SystemPage(string brand, TvSystem[] systems, Func<TvSystem, Page> pageFor) : base(brand)
    {
        Add(
            Ui.Title(T("Which system does it run?", "Welches System läuft darauf?")),
            Ui.Body(T("It is on the home screen, or in the TV's settings under “About” or “System”.",
                "Das steht auf der Startseite oder in den Einstellungen des Fernsehers unter „Info“ oder „System“.")),
            Ui.Card(systems.Append(TvSystem.Other).Select(s =>
                Ui.Row(TvSystems.Name(s), TvSystems.Hint(s), () => Navigation.PushAsync(pageFor(s)))).ToArray()));
    }
}

public sealed class AboutPage : TailfinPage
{
    public AboutPage() : base(T("About", "Über"))
    {
        Add(
            Ui.Title("Tailfin " + AppInfo.Current.VersionString),
            Ui.Body(T("Brings Jellyfin to your TV over Tailscale. Not made or endorsed by Jellyfin, Tailscale or a TV maker.",
                "Bringt Jellyfin über Tailscale auf deinen Fernseher. Nicht von Jellyfin, Tailscale oder einem TV-Hersteller.")),
            Ui.Body(T("This app is a modified version of Apps2Samsung by Patrick Stel and contributors. It is free software under the GNU General Public License, version 3, and comes without any warranty.",
                "Diese App ist eine veränderte Fassung von Apps2Samsung von Patrick Stel und anderen. Sie ist freie Software unter der GNU General Public License, Version 3, und kommt ohne jede Gewährleistung.")),
            Ui.Link("Apps2Samsung", "https://github.com/Apps2Samsung/Apps2Samsung"),
            Ui.Link(T("Licence (GPL-3.0)", "Lizenz (GPL-3.0)"), "https://www.gnu.org/licenses/gpl-3.0.html"));
        var languages = new Picker { Title = T("Language", "Sprache"), ItemsSource = new[] { "English", "Deutsch" }, SelectedIndex = German ? 1 : 0 };
        languages.SelectedIndexChanged += (_, _) =>
        {
            var code = L10n.AvailableLanguages.First(l => l.StartsWith(languages.SelectedIndex == 1 ? "de" : "en", StringComparison.Ordinal));
            if (code == L10n.CurrentLanguage) return;
            L10n.SetLanguage(code);
            // Pages take their text when they are built. Later, because the picker still needs its page now.
            Dispatcher.Dispatch(() => Application.Current!.Windows[0].Page = new NavigationPage(
                IPlatformApplication.Current!.Services.GetRequiredService<StartPage>()));
        };
        Add(Ui.Muted(T("Language", "Sprache")), languages);
    }
}
