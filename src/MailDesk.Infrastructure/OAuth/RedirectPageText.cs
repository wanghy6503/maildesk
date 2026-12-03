using System.Globalization;
using System.Resources;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>轉址接收器回應給瀏覽器的頁面文字，依指定的介面文化取用。</summary>
internal static class RedirectPageText
{
    private static readonly ResourceManager Resources = new(typeof(RedirectPageText).FullName!, typeof(RedirectPageText).Assembly);

    public static string CompletedHeading(CultureInfo culture) => Get(nameof(CompletedHeading), culture);

    public static string CompletedMessage(CultureInfo culture) => Get(nameof(CompletedMessage), culture);

    public static string NotCompletedHeading(CultureInfo culture) => Get(nameof(NotCompletedHeading), culture);

    public static string NotCompletedMessage(CultureInfo culture) => Get(nameof(NotCompletedMessage), culture);

    private static string Get(string key, CultureInfo culture) =>
        Resources.GetString(key, culture)
        ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");
}
