using System.Globalization;
using System.Resources;
using MailDesk.Core.Compose;

namespace MailDesk.Infrastructure.Compose;

/// <summary>建立草稿時寫進引言、轉寄標頭與檔名的在地化文字，依建立當時的介面語言取用。</summary>
public static class ComposeStrings
{
    private static readonly ResourceManager Resources = new(typeof(ComposeStrings).FullName!, typeof(ComposeStrings).Assembly);

    /// <summary>
    /// 推導需要的在地化文字與格式：引言、轉寄標頭的標題與標籤、日期時間格式與沒有主旨時的檔名，
    /// 以 <paramref name="culture"/> 取用並格式化，日期時間以 <paramref name="timeZone"/> 顯示。
    /// </summary>
    public static ComposeFormatting Formatting(CultureInfo culture, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(timeZone);
        return new ComposeFormatting(
            Get("Attribution", culture),
            Get("ForwardTitle", culture),
            Get("ForwardFrom", culture),
            Get("ForwardDate", culture),
            Get("ForwardSubject", culture),
            Get("ForwardTo", culture),
            Get("ForwardCc", culture),
            Get("DateTimeFormat", culture),
            culture,
            timeZone,
            Get("UntitledMessage", culture));
    }

    private static string Get(string key, CultureInfo culture) =>
        Resources.GetString(key, culture)
        ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");
}
