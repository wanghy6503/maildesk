using System.Globalization;
using System.Resources;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 收件者輸入元件固有的文字（欄位的位址數量、建議清單的名稱、不支援的位址），來自同名的資源檔。
/// 欄位名稱這類內容由呼叫端以屬性提供。語言由目前執行緒的介面文化決定。
/// </summary>
public static class RecipientInputStrings
{
    private static readonly ResourceManager Resources = new(typeof(RecipientInputStrings).FullName!, typeof(RecipientInputStrings).Assembly);

    public static string Suggestions => Get(nameof(Suggestions));

    /// <exception cref="MissingManifestResourceException">索引鍵不存在；缺少的文字是程式錯誤，不以索引鍵代替顯示。</exception>
    public static string Get(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");

    /// <summary>欄位的輔助名稱：欄位名稱加上位址數量，例如「收件者，2 個位址」。</summary>
    public static string FieldName(string? label, int count) => string.Format(
        CultureInfo.CurrentCulture,
        Get(count switch
        {
            0 => "FieldEmpty",
            1 => "FieldOne",
            _ => "FieldMany",
        }),
        label,
        count);
}
