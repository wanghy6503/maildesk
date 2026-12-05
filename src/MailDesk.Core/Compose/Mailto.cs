using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>
/// <c>mailto:</c> 網址解析的結果，交給新信的建立（不直接寄出）。位址依收件者欄位的解析規則拆開，
/// 無法解析的片段保留原文（寄送前檢查會阻擋）。
/// </summary>
/// <param name="To">收件者：網址路徑的位址加上 <c>to</c> 參數的位址。</param>
/// <param name="Cc">副本。</param>
/// <param name="Bcc">密件副本。</param>
/// <param name="Subject">主旨；沒有 <c>subject</c> 參數時為 <see langword="null"/>。</param>
/// <param name="BodyLines">內文的每一行（純文字，每行成為一個段落）；沒有 <c>body</c> 參數時是空的。</param>
public sealed record MailtoMessage(
    IReadOnlyList<EmailAddress> To,
    IReadOnlyList<EmailAddress> Cc,
    IReadOnlyList<EmailAddress> Bcc,
    string? Subject,
    IReadOnlyList<string> BodyLines);

/// <summary>依 RFC 6068 解析 <c>mailto:</c> 網址。</summary>
public static class Mailto
{
    /// <summary>網址最多處理的字元數；超過的部分捨棄。</summary>
    public const int MaxLength = 8000;

    private const string Scheme = "mailto:";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 解析 <c>mailto:</c> 網址：路徑是以逗號分隔的收件者；參數 <c>to</c>、<c>cc</c>、<c>bcc</c>、<c>subject</c>、<c>body</c>
    /// 不分大小寫（位址參數可以重複，主旨與內文採用第一個），其他參數（包含 <c>from</c>、<c>attach</c>）忽略。
    /// 值以百分比編碼的 UTF-8 解碼，解碼失敗時保留原文；<c>+</c> 不是空白。超過 <see cref="MaxLength"/> 個字元時只取前面的部分。
    /// </summary>
    /// <param name="uri">網址文字。</param>
    /// <param name="message">解析的結果；失敗時為 <see langword="null"/>。</param>
    /// <returns>是 <c>mailto:</c> 網址時為 <see langword="true"/>；空白或其他配置時為 <see langword="false"/>，不擲例外。</returns>
    public static bool TryParse(string? uri, [NotNullWhen(true)] out MailtoMessage? message)
    {
        message = null;
        if (uri is null)
        {
            return false;
        }

        string text = uri.Trim();
        if (text.Length > MaxLength)
        {
            text = text[..MaxLength];
        }

        if (!text.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string rest = text[Scheme.Length..];
        int question = rest.IndexOf('?', StringComparison.Ordinal);
        string path = question < 0 ? rest : rest[..question];
        string query = question < 0 ? string.Empty : rest[(question + 1)..];

        List<EmailAddress> to = [.. Addresses(Decode(path))];
        List<EmailAddress> cc = [];
        List<EmailAddress> bcc = [];
        string? subject = null;
        string? body = null;
        foreach (string pair in query.Split('&'))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }

            string name = Decode(pair[..equals]).ToLowerInvariant();
            string value = Decode(pair[(equals + 1)..]);
            switch (name)
            {
                case "to":
                    to.AddRange(Addresses(value));
                    break;
                case "cc":
                    cc.AddRange(Addresses(value));
                    break;
                case "bcc":
                    bcc.AddRange(Addresses(value));
                    break;
                case "subject":
                    subject ??= value;
                    break;
                case "body":
                    body ??= value;
                    break;
            }
        }

        message = new MailtoMessage(to, cc, bcc, subject, body is null ? [] : Lines(body));
        return true;
    }

    private static IEnumerable<EmailAddress> Addresses(string value) =>
        AddressParser.Parse(value).Select(token => token.ToEmailAddress());

    private static string[] Lines(string body) =>
        body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    /// <summary>百分比編碼的 UTF-8 解碼；有不完整的跳脫或不合法的 UTF-8 時傳回原文。</summary>
    private static string Decode(string value)
    {
        if (!value.Contains('%', StringComparison.Ordinal))
        {
            return value;
        }

        StringBuilder result = new(value.Length);
        List<byte> pending = [];
        try
        {
            for (int index = 0; index < value.Length; index++)
            {
                char c = value[index];
                if (c == '%')
                {
                    if (index + 2 >= value.Length
                        || !byte.TryParse(value.AsSpan(index + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte decoded))
                    {
                        return value;
                    }

                    pending.Add(decoded);
                    index += 2;
                    continue;
                }

                Flush(result, pending);
                result.Append(c);
            }

            Flush(result, pending);
            return result.ToString();
        }
        catch (DecoderFallbackException)
        {
            return value;
        }
    }

    private static void Flush(StringBuilder result, List<byte> pending)
    {
        if (pending.Count > 0)
        {
            result.Append(StrictUtf8.GetString([.. pending]));
            pending.Clear();
        }
    }
}
