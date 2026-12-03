using System.Globalization;
using System.Resources;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>管線寫進框架文件的文字，依指定的介面文化取用。</summary>
internal static class RenderingStrings
{
    private static readonly ResourceManager Resources = new(typeof(RenderingStrings).FullName!, typeof(RenderingStrings).Assembly);

    /// <summary>取代無法處理的內文部分的說明。</summary>
    public static string PartFailed(CultureInfo culture) => Get(nameof(PartFailed), culture);

    private static string Get(string key, CultureInfo culture) =>
        Resources.GetString(key, culture)
        ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");
}
