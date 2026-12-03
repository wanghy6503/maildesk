using System.Text;
using MailKit;
using MimeKit;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>把 MailKit 的摘要轉成配接器的型別，讓同步執行者與 MIME 建模不必依賴 MailKit。</summary>
internal static class SummaryMapper
{
    public const string ListUnsubscribeHeader = "List-Unsubscribe";
    public const string ListUnsubscribePostHeader = "List-Unsubscribe-Post";

    public static ImapFlagSet? ToFlags(MessageFlags? flags)
    {
        if (flags is not { } value)
        {
            return null;
        }

        ImapFlagSet result = ImapFlagSet.None;
        if ((value & MessageFlags.Seen) != 0)
        {
            result |= ImapFlagSet.Seen;
        }

        if ((value & MessageFlags.Answered) != 0)
        {
            result |= ImapFlagSet.Answered;
        }

        if ((value & MessageFlags.Flagged) != 0)
        {
            result |= ImapFlagSet.Flagged;
        }

        if ((value & MessageFlags.Deleted) != 0)
        {
            result |= ImapFlagSet.Deleted;
        }

        if ((value & MessageFlags.Draft) != 0)
        {
            result |= ImapFlagSet.Draft;
        }

        return result;
    }

    public static FlagSummary ToFlagSummary(IMessageSummary summary, bool usesLabels) => new()
    {
        Uid = summary.UniqueId.Id,
        Flags = ToFlags(summary.Flags),
        Keywords = [.. summary.Keywords],
        ModSeq = summary.ModSeq,
        Labels = usesLabels ? Labels(summary) : null,
    };

    public static FullMessageSummary ToFullSummary(IMessageSummary summary, bool usesLabels) => new()
    {
        Uid = summary.UniqueId.Id,
        Flags = ToFlags(summary.Flags),
        Keywords = [.. summary.Keywords],
        ModSeq = summary.ModSeq,
        InternalDate = summary.InternalDate,
        Size = summary.Size,
        Envelope = summary.Envelope is { } envelope ? ToEnvelope(envelope) : null,
        Body = summary.Body is { } body ? ToBody(body) : null,
        References = summary.References is { } references ? [.. references] : [],
        ListUnsubscribe = RawHeader(summary.Headers, ListUnsubscribeHeader),
        ListUnsubscribePost = RawHeader(summary.Headers, ListUnsubscribePostHeader),
        PreviewText = summary.PreviewText,
        GmailMessageId = usesLabels ? summary.GMailMessageId : null,
        GmailThreadId = usesLabels ? summary.GMailThreadId : null,
        Labels = usesLabels ? Labels(summary) : null,
    };

    public static ImapEnvelope ToEnvelope(Envelope envelope) => new()
    {
        Date = envelope.Date,
        Subject = envelope.Subject,
        From = Addresses(envelope.From),
        Sender = Addresses(envelope.Sender),
        ReplyTo = Addresses(envelope.ReplyTo),
        To = Addresses(envelope.To),
        Cc = Addresses(envelope.Cc),
        Bcc = Addresses(envelope.Bcc),
        InReplyTo = envelope.InReplyTo,
        MessageId = envelope.MessageId,
    };

    /// <summary>
    /// 郵件最上層的結構。不是多部分的郵件，本文就是第 1 部分（以 <c>BODY.PEEK[1]</c> 下載）；
    /// MailKit 以空字串表示最上層，這裡改成 <c>1</c>，讓每個非多部分的部分編號都能直接用來下載。
    /// </summary>
    public static BodyStructurePart ToBody(BodyPart body)
    {
        BodyStructurePart root = ToPart(body);
        return !root.IsMultipart && root.PartSpecifier.Length == 0 ? root with { PartSpecifier = "1" } : root;
    }

    public static BodyStructurePart ToPart(BodyPart part)
    {
        var result = new BodyStructurePart
        {
            PartSpecifier = part.PartSpecifier,
            MediaType = part.ContentType.MediaType,
            MediaSubtype = part.ContentType.MediaSubtype,
            Parameters = Parameters(part.ContentType.Parameters),
        };

        switch (part)
        {
            case BodyPartMultipart multipart:
                return result with
                {
                    Disposition = Disposition(multipart.ContentDisposition),
                    ContentLanguage = multipart.ContentLanguage ?? [],
                    ContentLocation = multipart.ContentLocation?.OriginalString,
                    Children = [.. multipart.BodyParts.Select(ToPart)],
                };
            case BodyPartBasic basic:
                result = result with
                {
                    ContentId = basic.ContentId,
                    ContentDescription = basic.ContentDescription,
                    ContentTransferEncoding = basic.ContentTransferEncoding,
                    ContentMd5 = basic.ContentMd5,
                    Disposition = Disposition(basic.ContentDisposition),
                    ContentLanguage = basic.ContentLanguage ?? [],
                    ContentLocation = basic.ContentLocation?.OriginalString,
                    Octets = basic.Octets,
                    FileName = basic.FileName,
                };
                return basic switch
                {
                    BodyPartText text => result with { Lines = text.Lines },
                    BodyPartMessage message => result with
                    {
                        Lines = message.Lines,
                        MessageEnvelope = message.Envelope is { } envelope ? ToEnvelope(envelope) : null,
                        MessageBody = message.Body is { } body ? ToPart(body) : null,
                    },
                    _ => result,
                };
            default:
                return result;
        }
    }

    /// <summary>標頭展開折行後的原始值（不解碼）；沒有這個標頭時為 <see langword="null"/>。</summary>
    private static string? RawHeader(HeaderList? headers, string field)
    {
        Header? header = headers?.FirstOrDefault(h => string.Equals(h.Field, field, StringComparison.OrdinalIgnoreCase));
        if (header is null)
        {
            return null;
        }

        string raw = Encoding.UTF8.GetString(header.RawValue);
        var unfolded = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            // 折行是 CRLF（或 LF）緊接著空白；展開時去掉換行、保留空白
            if (raw[i] == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n')
            {
                continue;
            }

            if (raw[i] == '\n')
            {
                continue;
            }

            unfolded.Append(raw[i]);
        }

        return unfolded.ToString().Trim();
    }

    private static IReadOnlyList<GmailLabel> Labels(IMessageSummary summary) =>
        summary.GMailLabels is { } labels ? [.. labels.Select(GmailLabel.Classify)] : [];

    private static IReadOnlyList<HeaderParameter> Parameters(ParameterList parameters) =>
        [.. parameters.Select(p => new HeaderParameter(p.Name, p.Value))];

    private static BodyDisposition? Disposition(ContentDisposition? disposition) =>
        disposition is null ? null : new BodyDisposition(disposition.Disposition, Parameters(disposition.Parameters));

    private static List<EnvelopeAddress> Addresses(InternetAddressList list)
    {
        var result = new List<EnvelopeAddress>();
        AddAddresses(result, list, null);
        return result;
    }

    private static void AddAddresses(List<EnvelopeAddress> result, InternetAddressList list, string? group)
    {
        foreach (InternetAddress address in list)
        {
            switch (address)
            {
                case MailboxAddress mailbox:
                    result.Add(new EnvelopeAddress(string.IsNullOrEmpty(mailbox.Name) ? null : mailbox.Name, mailbox.Address, group));
                    break;
                case GroupAddress members:
                    AddAddresses(result, members.Members, members.Name);
                    break;
                default:
                    break;
            }
        }
    }
}
