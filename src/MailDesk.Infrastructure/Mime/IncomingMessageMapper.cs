using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Mime;

/// <summary>把 IMAP 配接器的完整摘要轉成寫入儲存的郵件。純函式：不連線、不讀寫資料庫。</summary>
public static class IncomingMessageMapper
{
    /// <summary>
    /// 對應一封新郵件：ENVELOPE 的位址、Message-ID、In-Reply-To、主旨與 Date，摘要的 References、INTERNALDATE、大小與退訂標頭，
    /// 使用標籤的帳號的 X-GM-MSGID 與 X-GM-THRID（十進位字串），以及由 BODYSTRUCTURE 判定角色的 MIME 部分。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 位址中沒有 <c>@</c> 的值不是位址（Gmail 模式下 MailKit 不解析群組語法，群組名稱會成為這樣的值），不列入；群組的成員照常列入。
    /// In-Reply-To 取自 ENVELOPE，只有一個值。主旨與顯示名稱是 MailKit 依 RFC 2047 解碼後的文字。
    /// </para>
    /// <para>
    /// 單一郵件的資料問題不會讓這個方法擲出例外：沒有 ENVELOPE 時主旨是空字串、沒有位址與識別；沒有 BODYSTRUCTURE 時沒有 MIME 部分；
    /// 結構異常的部分被略過。這些都記錄在 <see cref="MessageMapping.Problems"/>，由呼叫端以 UID 記錄日誌，郵件照常寫入。
    /// </para>
    /// </remarks>
    /// <param name="summary">配接器抓取的完整摘要。</param>
    public static MessageMapping Map(FullMessageSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var problems = new List<MessageDataProblem>();

        ImapEnvelope? envelope = summary.Envelope;
        if (envelope is null)
        {
            problems.Add(new MessageDataProblem(MessageDataIssue.EnvelopeMissing));
        }

        IReadOnlyList<MessagePart> parts = [];
        if (summary.Body is { } body)
        {
            parts = PartRoles.Classify(body, problems);
        }
        else
        {
            problems.Add(new MessageDataProblem(MessageDataIssue.BodyStructureMissing));
        }

        var message = new IncomingMessage
        {
            ProviderMessageId = summary.GmailMessageId?.ToString(CultureInfo.InvariantCulture),
            ProviderThreadId = summary.GmailThreadId?.ToString(CultureInfo.InvariantCulture),
            MessageIdHeader = string.IsNullOrWhiteSpace(envelope?.MessageId) ? null : envelope.MessageId,
            InReplyTo = string.IsNullOrWhiteSpace(envelope?.InReplyTo) ? [] : [envelope.InReplyTo],
            References = summary.References,
            Subject = envelope?.Subject ?? string.Empty,
            Addresses = envelope is null ? MessageAddresses.Empty : Addresses(envelope),
            Date = envelope?.Date,
            ReceivedAt = summary.InternalDate,
            Size = summary.Size,
            Parts = parts,
            ListUnsubscribe = summary.ListUnsubscribe,
            ListUnsubscribePost = summary.ListUnsubscribePost,
        };
        return new MessageMapping(message, MessageSnippet.FromPreviewText(summary.PreviewText), problems);
    }

    private static MessageAddresses Addresses(ImapEnvelope envelope) => new()
    {
        From = Addresses(envelope.From),
        To = Addresses(envelope.To),
        Cc = Addresses(envelope.Cc),
        Bcc = Addresses(envelope.Bcc),
        ReplyTo = Addresses(envelope.ReplyTo),
    };

    private static EmailAddress[] Addresses(IReadOnlyList<EnvelopeAddress> addresses) =>
    [
        .. addresses
            .Where(a => a.Address.Contains('@', StringComparison.Ordinal))
            .Select(a => new EmailAddress(string.IsNullOrWhiteSpace(a.Name) ? null : a.Name.Trim(), a.Address.Trim())),
    ];
}
