using System.Globalization;
using System.Resources;

namespace MailDesk.DesignSystem.Markdown;

/// <summary>受限 Markdown 的呈現元件固有的文字；語言由目前的介面文化決定。</summary>
public static class MarkdownStrings
{
    private static readonly ResourceManager Resources = new(typeof(MarkdownStrings).FullName!, typeof(MarkdownStrings).Assembly);

    /// <summary>連結的右鍵選單：把網址放到剪貼簿。</summary>
    public static string CopyAddress => Get(nameof(CopyAddress));

    /// <summary>沒有替代文字的圖片的佔位文字。</summary>
    public static string Image => Get(nameof(Image));

    /// <summary>無效的引用的說明。</summary>
    public static string InvalidCitation => Get(nameof(InvalidCitation));

    private static string Get(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");
}
