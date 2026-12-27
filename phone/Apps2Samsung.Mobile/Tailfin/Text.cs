using Apps2Samsung.Mobile.Localization;

namespace Tailfin.Phone;

/// <summary>Tailfin's own sentences, in English and German. Upstream's pages have their language files.</summary>
public static class Text
{
    public static bool German => L10n.CurrentLanguage.StartsWith("de", StringComparison.OrdinalIgnoreCase);

    public static string T(string english, string german) => German ? german : english;
}
