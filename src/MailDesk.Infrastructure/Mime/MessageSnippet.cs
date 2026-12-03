using System.Text;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Mime;

/// <summary>一個內文部分解碼後的文字。</summary>
/// <param name="ContentType">部分的內容類型（MIME 部分記錄的值），<c>text/html</c> 時先去掉標記。</param>
/// <param name="Text">依字元集解碼後的文字（<see cref="BodyTextDecoder"/> 的結果）。</param>
public readonly record struct DecodedBodyPart(string ContentType, string Text);

/// <summary>郵件的摘要：清單中主旨下方的一段文字。</summary>
public static class MessageSnippet
{
    /// <summary>摘要最多的字元數，與儲存的上限相同。</summary>
    public const int MaxLength = MailStore.MaxSnippetLength;

    /// <summary>
    /// 由內文產生摘要：各內文部分依序轉成文字（HTML 去掉標記、指令碼、樣式並解碼字元參照），以空白相接，
    /// 連續的空白合併成一個，取前 <see cref="MaxLength"/> 個字元；不把代理字組從中間切開。沒有文字時是空字串。
    /// </summary>
    /// <param name="bodyParts">內文部分，依部分編號排列。</param>
    public static string FromBody(IEnumerable<DecodedBodyPart> bodyParts)
    {
        ArgumentNullException.ThrowIfNull(bodyParts);
        var snippet = new StringBuilder(MaxLength + 1);
        foreach (DecodedBodyPart part in bodyParts)
        {
            ArgumentNullException.ThrowIfNull(part.Text);
            string text = IsHtml(part.ContentType) ? HtmlText.ToPlainText(part.Text) : part.Text;
            if (AppendCollapsed(snippet, text))
            {
                break;
            }
        }

        return Truncate(snippet);
    }

    /// <summary>
    /// 伺服器提供的預覽文字作為摘要，只在內文下載之前使用：連續的空白合併成一個，取前 <see cref="MaxLength"/> 個字元。
    /// 沒有預覽文字或只有空白時為 <see langword="null"/>（郵件還沒有摘要）。
    /// </summary>
    public static string? FromPreviewText(string? previewText)
    {
        if (string.IsNullOrWhiteSpace(previewText))
        {
            return null;
        }

        var snippet = new StringBuilder(MaxLength + 1);
        AppendCollapsed(snippet, previewText);
        return Truncate(snippet);
    }

    private static bool IsHtml(string? contentType) =>
        contentType is not null && contentType.Trim().StartsWith("text/html", StringComparison.OrdinalIgnoreCase);

    /// <summary>附加文字並合併空白；開頭與結尾的空白都去掉。已經超過上限時回傳 <see langword="true"/>，不必再處理後面的部分。</summary>
    private static bool AppendCollapsed(StringBuilder snippet, string text)
    {
        bool space = snippet.Length > 0;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = snippet.Length > 0;
                continue;
            }

            if (space)
            {
                snippet.Append(' ');
                space = false;
            }

            snippet.Append(c);
            if (snippet.Length > MaxLength)
            {
                return true;
            }
        }

        return false;
    }

    private static string Truncate(StringBuilder snippet)
    {
        if (snippet.Length <= MaxLength)
        {
            return snippet.ToString();
        }

        int length = char.IsHighSurrogate(snippet[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return snippet.ToString(0, length);
    }
}
