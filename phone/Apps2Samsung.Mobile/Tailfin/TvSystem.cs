using static Tailfin.Phone.Text;

namespace Tailfin.Phone;

/// <summary>The software a TV runs. The brand alone doesn't tell: most brands use several.</summary>
public enum TvSystem { Samsung, Lg, GoogleTv, FireTv, AppleTv, Vidaa, TitanOs, Roku, Other }

public static class TvSystems
{
    /// <summary>Brands and what their TVs run, the most likely first. Samsung and LG only use their own.</summary>
    public static IReadOnlyList<(string Brand, TvSystem[] Systems)> Brands =>
    [
        ("Samsung", [TvSystem.Samsung]),
        ("LG", [TvSystem.Lg]),
        ("Sony", [TvSystem.GoogleTv]),
        ("Philips", [TvSystem.TitanOs, TvSystem.GoogleTv]),
        ("Hisense", [TvSystem.Vidaa, TvSystem.GoogleTv, TvSystem.FireTv, TvSystem.Roku]),
        ("TCL", [TvSystem.GoogleTv, TvSystem.FireTv, TvSystem.Roku]),
        ("Xiaomi", [TvSystem.GoogleTv, TvSystem.FireTv]),
        ("Panasonic", [TvSystem.FireTv, TvSystem.GoogleTv]),
        ("Toshiba", [TvSystem.Vidaa, TvSystem.FireTv, TvSystem.GoogleTv]),
        ("Grundig", [TvSystem.FireTv, TvSystem.GoogleTv]),
        (T("Another brand", "Andere Marke"), [TvSystem.GoogleTv, TvSystem.FireTv, TvSystem.Vidaa, TvSystem.TitanOs, TvSystem.Roku]),
        (T("Streaming stick or box", "Streaming-Stick oder Box"), [TvSystem.FireTv, TvSystem.GoogleTv, TvSystem.AppleTv, TvSystem.Roku]),
    ];

    public static string Name(TvSystem system) => system switch
    {
        TvSystem.Samsung => "Samsung (Tizen)",
        TvSystem.Lg => "LG webOS",
        TvSystem.GoogleTv => "Google TV / Android TV",
        TvSystem.FireTv => "Fire TV",
        TvSystem.AppleTv => "Apple TV",
        TvSystem.Vidaa => "VIDAA",
        TvSystem.TitanOs => "Titan OS",
        TvSystem.Roku => "Roku",
        _ => T("Something else", "Etwas anderes"),
    };

    /// <summary>How to recognise it.</summary>
    public static string Hint(TvSystem system) => system switch
    {
        TvSystem.GoogleTv => T("The home screen says “Google TV”, or there is a Google Play Store.",
            "Auf der Startseite steht „Google TV“, oder es gibt einen Google Play Store."),
        TvSystem.FireTv => T("Amazon's home screen; the remote usually has an Alexa button.",
            "Amazons Startseite; die Fernbedienung hat meist eine Alexa-Taste."),
        TvSystem.AppleTv => T("Apple's box.", "Die Box von Apple."),
        TvSystem.Vidaa => T("“VIDAA” appears when the TV starts or in its settings.",
            "Beim Einschalten oder in den Einstellungen steht „VIDAA“."),
        TvSystem.TitanOs => T("Mostly Philips TVs without Google TV, from about 2024.",
            "Vor allem Philips-TVs ohne Google TV, etwa ab 2024."),
        TvSystem.Roku => T("“Roku” appears when the TV starts.", "Beim Einschalten steht „Roku“."),
        _ => T("None of these.", "Nichts davon."),
    };
}
