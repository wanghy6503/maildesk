using AngleSharp.Dom;
using MailDesk.Core.Reading;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 文字與網址不符的連結：判斷的規則與開啟連結前的確認共用一份（<see cref="LinkTextMismatch"/>），
/// 這裡只負責在文件樹上找出 <c>http</c>、<c>https</c> 的連結並計數。
/// </summary>
internal static class DeceptiveLinks
{
    /// <summary><paramref name="root"/> 之中文字與網址不符的 <c>http</c>、<c>https</c> 連結數。</summary>
    public static int Count(IElement root) =>
        MailHtml.Elements(root).Count(element =>
            element.Is("a")
            && element.GetAttribute("href") is { } href
            && Uri.TryCreate(href, UriKind.Absolute, out Uri? target)
            && (target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeHttps)
            && LinkTextMismatch.IsMismatched(element.TextContent, target.IdnHost));
}
