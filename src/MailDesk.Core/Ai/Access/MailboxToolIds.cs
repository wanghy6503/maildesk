using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Access;

/// <summary>附件的識別：郵件與它在附件清單中的序號（從 1 開始，依郵件的附件順序）。</summary>
public readonly record struct MailboxAttachmentId(MessageId Message, int Ordinal);

/// <summary>
/// 信箱工具對模型與外部代理使用的識別碼：不透明的文字，前置字串表示種類。
/// 討論串 <c>t:&lt;數字&gt;</c>、郵件 <c>m:&lt;數字&gt;</c>、帳號 <c>a:&lt;數字&gt;</c>、資料夾與標籤 <c>f:&lt;數字&gt;</c>、
/// 提案 <c>p:&lt;數字&gt;</c>、附件 <c>m:&lt;數字&gt;/&lt;序號&gt;</c>。
/// </summary>
/// <remarks>
/// 只接受正規的寫法：小寫的前置字串、ASCII 數字、沒有前導的 0 與正負號、沒有空白，數字是正的 64 位元整數（序號是正的 32 位元整數）。
/// 其他寫法一律剖析失敗；工具把剖析失敗與「不存在」「未授權」視為同一個結果。
/// 對話中引用的識別碼（例如回答中的 <c>t:12</c>）也以這裡剖析，再比對工具實際回傳過的識別碼。
/// </remarks>
public static class MailboxToolIds
{
    public static string Format(ThreadId thread) => Format('t', thread.Value);

    public static string Format(MessageId message) => Format('m', message.Value);

    public static string Format(AccountId account) => Format('a', account.Value);

    public static string Format(FolderId folder) => Format('f', folder.Value);

    public static string Format(AiProposalId proposal) => Format('p', proposal.Value);

    public static string Format(MailboxAttachmentId attachment) =>
        Format(attachment.Message) + "/" + attachment.Ordinal.ToString(CultureInfo.InvariantCulture);

    public static bool TryParseThread([NotNullWhen(true)] string? text, out ThreadId thread)
    {
        bool parsed = TryParse(text, 't', out long value);
        thread = new ThreadId(value);
        return parsed;
    }

    public static bool TryParseMessage([NotNullWhen(true)] string? text, out MessageId message)
    {
        bool parsed = TryParse(text, 'm', out long value);
        message = new MessageId(value);
        return parsed;
    }

    public static bool TryParseAccount([NotNullWhen(true)] string? text, out AccountId account)
    {
        bool parsed = TryParse(text, 'a', out long value);
        account = new AccountId(value);
        return parsed;
    }

    public static bool TryParseFolder([NotNullWhen(true)] string? text, out FolderId folder)
    {
        bool parsed = TryParse(text, 'f', out long value);
        folder = new FolderId(value);
        return parsed;
    }

    public static bool TryParseProposal([NotNullWhen(true)] string? text, out AiProposalId proposal)
    {
        bool parsed = TryParse(text, 'p', out long value);
        proposal = new AiProposalId(value);
        return parsed;
    }

    public static bool TryParseAttachment([NotNullWhen(true)] string? text, out MailboxAttachmentId attachment)
    {
        attachment = default;
        int slash = text?.IndexOf('/', StringComparison.Ordinal) ?? -1;
        if (slash < 0
            || !TryParse(text![..slash], 'm', out long message)
            || !TryParseNumber(text.AsSpan(slash + 1), out long ordinal)
            || ordinal > int.MaxValue)
        {
            return false;
        }

        attachment = new MailboxAttachmentId(new MessageId(message), (int)ordinal);
        return true;
    }

    private static string Format(char prefix, long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        return string.Create(CultureInfo.InvariantCulture, $"{prefix}:{value}");
    }

    private static bool TryParse(string? text, char prefix, out long value)
    {
        value = 0;
        return text is { Length: > 2 } && text[0] == prefix && text[1] == ':' && TryParseNumber(text.AsSpan(2), out value);
    }

    private static bool TryParseNumber(ReadOnlySpan<char> digits, out long value)
    {
        value = 0;
        if (digits.Length is 0 or > 19 || digits[0] is < '1' or > '9')
        {
            return false;
        }

        foreach (char digit in digits)
        {
            if (digit is < '0' or > '9')
            {
                return false;
            }
        }

        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
