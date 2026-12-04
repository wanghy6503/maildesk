using MailDesk.Core.Reading;

namespace MailDesk.Presentation.Reading.Links;

/// <summary>連結的文字與它實際前往的網址是否相符。</summary>
public static class LinkText
{
    /// <summary>
    /// 連結的文字看起來是網址（以 <c>http://</c>、<c>https://</c>、<c>www.</c> 開頭，或是網域的形式），
    /// 而它的主機名稱與實際的主機名稱不同時，傳回文字中的主機名稱（Unicode 形式）；相符或文字不像網址時傳回 <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// 判斷的規則與內容管線的「文字與網址不符」是同一條（<see cref="LinkTextMismatch"/>）：
    /// 兩邊都去掉開頭的 <c>www.</c> 再以 ASCII（punycode）形式比較，實際的主機是文字主機的子網域時視為相符。
    /// </remarks>
    /// <param name="text">連結的文字；沒有時傳入 <see langword="null"/>。</param>
    /// <param name="asciiHost">實際網址的主機名稱（punycode，小寫）。</param>
    public static string? MismatchedHost(string? text, string asciiHost) =>
        LinkTextMismatch.MismatchedAsciiHost(text, asciiHost) is { } shown ? LinkTarget.UnicodeOf(shown) : null;
}
