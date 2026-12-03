using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Mime;

/// <summary>
/// 完整摘要到寫入模型的對應：ENVELOPE 與摘要欄位、Gmail 的識別、退訂標頭與預覽文字，
/// 以及 BODYSTRUCTURE 異常時以問題清單回報而不擲出例外。
/// </summary>
public sealed class IncomingMessageMapperTests
{
    private static readonly DateTimeOffset Sent = new(2026, 1, 5, 9, 0, 0, TimeSpan.FromHours(8));
    private static readonly DateTimeOffset Received = new(2026, 1, 5, 1, 0, 3, TimeSpan.Zero);

    [Fact]
    public void Envelope_and_summary_fields_map_to_the_incoming_message()
    {
        var summary = new FullMessageSummary
        {
            Uid = 7,
            InternalDate = Received,
            Size = 4321,
            Envelope = new ImapEnvelope
            {
                Date = Sent,
                Subject = "季度報告",
                From = [new EnvelopeAddress("林小美", "mei@example.com")],
                Sender = [new EnvelopeAddress(null, "assistant@example.com")],
                ReplyTo = [new EnvelopeAddress(null, "reply@example.com")],
                To = [new EnvelopeAddress("Bob", "bob@example.org"), new EnvelopeAddress(" ", "carol@example.net")],
                Cc = [new EnvelopeAddress(null, "dave@example.com")],
                Bcc = [new EnvelopeAddress(null, "hidden@example.org")],
                MessageId = "report-7@example.com",
                InReplyTo = "plan-6@example.com",
            },
            References = ["root-1@example.com", "plan-6@example.com"],
            ListUnsubscribe = "<mailto:leave@example.com?subject=unsubscribe>, <https://lists.example.com/u/opaque-1>",
            ListUnsubscribePost = "List-Unsubscribe=One-Click",
            Body = Text("1", "plain", charset: "utf-8"),
        };

        MessageMapping mapping = IncomingMessageMapper.Map(summary);

        IncomingMessage message = mapping.Message;
        Assert.Empty(mapping.Problems);
        Assert.Null(message.ProviderMessageId);
        Assert.Null(message.ProviderThreadId);
        Assert.Equal("report-7@example.com", message.MessageIdHeader);
        Assert.Equal(["plan-6@example.com"], message.InReplyTo);
        Assert.Equal(["root-1@example.com", "plan-6@example.com"], message.References);
        Assert.Equal("季度報告", message.Subject);
        Assert.Equal(Sent, message.Date);
        Assert.Equal(Received, message.ReceivedAt);
        Assert.Equal(4321, message.Size);
        Assert.Equal([new EmailAddress("林小美", "mei@example.com")], message.Addresses.From);
        Assert.Equal([new EmailAddress("Bob", "bob@example.org"), new EmailAddress(null, "carol@example.net")], message.Addresses.To);
        Assert.Equal([new EmailAddress(null, "dave@example.com")], message.Addresses.Cc);
        Assert.Equal([new EmailAddress(null, "hidden@example.org")], message.Addresses.Bcc);
        Assert.Equal([new EmailAddress(null, "reply@example.com")], message.Addresses.ReplyTo);
        Assert.Equal(summary.ListUnsubscribe, message.ListUnsubscribe);
        Assert.Equal(summary.ListUnsubscribePost, message.ListUnsubscribePost);
        Assert.Equal([new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8", Size = 120, TransferEncoding = "7bit" }], message.Parts);
    }

    [Fact]
    public void Gmail_identifiers_become_decimal_strings_and_group_names_without_an_at_sign_are_not_addresses()
    {
        // Gmail 模式下 MailKit 不解析群組語法，群組名稱成為沒有 @ 的位址；群組的成員照常列入
        var summary = new FullMessageSummary
        {
            Uid = 1,
            GmailMessageId = 1_234_567_890_123_456_789,
            GmailThreadId = 18_000_000_000_000_000_000,
            Envelope = new ImapEnvelope
            {
                Subject = "Team update",
                From = [new EnvelopeAddress(null, "alice@example.com")],
                To = [new EnvelopeAddress(null, "Project Team"), new EnvelopeAddress("One", "one@example.com", "Project Team"), new EnvelopeAddress(null, "undisclosed-recipients")],
            },
            Body = Text("1", "plain"),
        };

        MessageMapping mapping = IncomingMessageMapper.Map(summary);

        Assert.Equal("1234567890123456789", mapping.Message.ProviderMessageId);
        Assert.Equal("18000000000000000000", mapping.Message.ProviderThreadId);
        Assert.Equal([new EmailAddress("One", "one@example.com")], mapping.Message.Addresses.To);
        Assert.Empty(mapping.Problems);
    }

    [Fact]
    public void Absent_optional_values_stay_absent()
    {
        var summary = new FullMessageSummary
        {
            Uid = 1,
            Envelope = new ImapEnvelope { MessageId = "  ", InReplyTo = string.Empty },
            Body = Text("1", "plain"),
        };

        MessageMapping mapping = IncomingMessageMapper.Map(summary);

        IncomingMessage message = mapping.Message;
        Assert.Null(message.MessageIdHeader);
        Assert.Empty(message.InReplyTo);
        Assert.Empty(message.References);
        Assert.Equal(string.Empty, message.Subject);
        Assert.Null(message.Date);
        Assert.Null(message.ReceivedAt);
        Assert.Null(message.Size);
        Assert.Null(message.ListUnsubscribe);
        Assert.Null(message.ListUnsubscribePost);
        Assert.Null(mapping.PreviewSnippet);
        Assert.Empty(mapping.Problems);
    }

    [Fact]
    public void Server_preview_text_becomes_a_collapsed_snippet_of_at_most_400_characters()
    {
        string preview = "  第一行\r\n\r\n第二行\t" + new string('長', 500);
        var summary = new FullMessageSummary { Uid = 1, Envelope = new ImapEnvelope(), Body = Text("1", "plain"), PreviewText = preview };

        MessageMapping mapping = IncomingMessageMapper.Map(summary);

        Assert.Equal(400, mapping.PreviewSnippet!.Length);
        Assert.StartsWith("第一行 第二行 長長", mapping.PreviewSnippet, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_envelope_and_body_structure_map_to_an_empty_message_with_problems()
    {
        var summary = new FullMessageSummary { Uid = 9, InternalDate = Received, Size = 10 };

        MessageMapping mapping = IncomingMessageMapper.Map(summary);

        Assert.Equal(string.Empty, mapping.Message.Subject);
        Assert.Same(MessageAddresses.Empty, mapping.Message.Addresses);
        Assert.Null(mapping.Message.MessageIdHeader);
        Assert.Empty(mapping.Message.Parts);
        Assert.Equal(Received, mapping.Message.ReceivedAt);
        Assert.Equal(
            [new MessageDataProblem(MessageDataIssue.EnvelopeMissing), new MessageDataProblem(MessageDataIssue.BodyStructureMissing)],
            mapping.Problems);
    }

    [Fact]
    public void Invalid_and_duplicate_part_numbers_are_skipped_and_reported()
    {
        BodyStructurePart body = Multipart(
            string.Empty,
            "mixed",
            Text("1", "plain"),
            Text("1", "html"),
            Text("2.x", "plain"),
            Text("0", "plain"),
            Text(string.Empty, "plain"),
            Text("3", "plain"));

        MessageMapping mapping = IncomingMessageMapper.Map(new FullMessageSummary { Uid = 1, Envelope = new ImapEnvelope(), Body = body });

        Assert.Equal(["1", "3"], mapping.Message.Parts.Select(p => p.Section));
        Assert.Equal("text/plain", mapping.Message.Parts[0].ContentType);
        Assert.Equal(
            [
                new MessageDataProblem(MessageDataIssue.DuplicatePartSpecifier, "1"),
                new MessageDataProblem(MessageDataIssue.InvalidPartSpecifier, "2.x"),
                new MessageDataProblem(MessageDataIssue.InvalidPartSpecifier, "0"),
                new MessageDataProblem(MessageDataIssue.InvalidPartSpecifier, "(none)"),
            ],
            mapping.Problems);
    }

    [Fact]
    public void Empty_multipart_and_missing_related_start_are_reported_and_the_rest_is_kept()
    {
        BodyStructurePart related = Multipart("2", "related", Text("2.1", "html"), Image("2.2")) with
        {
            Parameters = [new HeaderParameter("start", "<missing@example.com>")],
        };
        BodyStructurePart body = Multipart(string.Empty, "mixed", Multipart("1", "alternative"), related);

        MessageMapping mapping = IncomingMessageMapper.Map(new FullMessageSummary { Uid = 1, Envelope = new ImapEnvelope(), Body = body });

        Assert.Equal(
            [new MessagePart("2.1", "text/html", PartRole.Body) { Size = 120, TransferEncoding = "7bit" }, new MessagePart("2.2", "image/png", PartRole.Inline) { Size = 300, TransferEncoding = "base64" }],
            mapping.Message.Parts);
        Assert.Equal(
            [new MessageDataProblem(MessageDataIssue.EmptyMultipart, "1"), new MessageDataProblem(MessageDataIssue.RelatedStartNotFound, "2")],
            mapping.Problems);
    }

    [Fact]
    public void Structure_deeper_than_the_limit_keeps_the_shallow_parts_and_reports_once()
    {
        BodyStructurePart deepest = Text(string.Join('.', Enumerable.Repeat("1", 201)), "plain");
        BodyStructurePart nested = deepest;
        for (int depth = 200; depth >= 1; depth--)
        {
            nested = Multipart(string.Join('.', Enumerable.Repeat("1", depth)), "mixed", nested, Text(string.Join('.', Enumerable.Repeat("1", depth)) + ".2", "plain"));
        }

        BodyStructurePart body = Multipart(string.Empty, "mixed", nested, Text("2", "html"));

        MessageMapping mapping = IncomingMessageMapper.Map(new FullMessageSummary { Uid = 1, Envelope = new ImapEnvelope(), Body = body });

        Assert.Contains(mapping.Message.Parts, p => p.Section == "2");
        Assert.Contains(mapping.Message.Parts, p => p.Section == "1.2");
        Assert.DoesNotContain(mapping.Message.Parts, p => p.Section == deepest.PartSpecifier);
        MessageDataProblem problem = Assert.Single(mapping.Problems);
        Assert.Equal(MessageDataIssue.StructureTooDeep, problem.Issue);
    }

    [Fact]
    public void Part_values_are_normalized_and_sizes_are_estimated_from_the_transfer_encoding()
    {
        BodyStructurePart body = Multipart(
            string.Empty,
            "MIXED",
            Text("1", "PLAIN", charset: "\"Big5\"", octets: 1000, encoding: "Quoted-Printable"),
            new BodyStructurePart
            {
                PartSpecifier = "2",
                MediaType = "Application",
                MediaSubtype = "PDF",
                ContentId = " <doc@example.com> ",
                ContentTransferEncoding = "BASE64",
                Octets = 4000,
                FileName = "  plan\r\n\tv2.pdf ",
                Disposition = new BodyDisposition("ATTACHMENT", []),
            },
            new BodyStructurePart { PartSpecifier = "3", MediaType = string.Empty, MediaSubtype = string.Empty, Octets = null });

        MessageMapping mapping = IncomingMessageMapper.Map(new FullMessageSummary { Uid = 1, Envelope = new ImapEnvelope(), Body = body });

        Assert.Equal(
            [
                new MessagePart("1", "text/plain", PartRole.Body) { Charset = "big5", Size = 1000, TransferEncoding = "quoted-printable" },
                new MessagePart("2", "application/pdf", PartRole.Attachment) { FileName = "plan   v2.pdf", ContentId = "doc@example.com", Size = 3000, TransferEncoding = "base64" },
                new MessagePart("3", "application/octet-stream", PartRole.Other),
            ],
            mapping.Message.Parts);
        Assert.Empty(mapping.Problems);
    }

    [Fact]
    public void File_name_left_percent_encoded_by_an_unknown_rfc2231_charset_is_decoded_as_utf8_when_valid()
    {
        // MailKit 解析 BODYSTRUCTURE 時，RFC 2231 的字元集不認得就保留百分比編碼的原文
        BodyStructurePart body = Multipart(
            string.Empty,
            "mixed",
            Attachment("1", "%E5%AD%A3%E5%BA%A6%2Ebin"),
            Attachment("2", "%A9u%AB%D7.bin"),
            Attachment("3", "100% sure.txt"));

        MessageMapping mapping = IncomingMessageMapper.Map(new FullMessageSummary { Uid = 1, Envelope = new ImapEnvelope(), Body = body });

        Assert.Equal(["季度.bin", "%A9u%AB%D7.bin", "100% sure.txt"], mapping.Message.Parts.Select(p => p.FileName));
        Assert.Equal([new MessageDataProblem(MessageDataIssue.UndecodedFileName, "2")], mapping.Problems);
    }

    [Fact]
    public void Unrecognized_charset_is_reported_only_for_body_parts_and_unknown_transfer_encoding_for_any_part()
    {
        BodyStructurePart body = Multipart(
            string.Empty,
            "mixed",
            Text("1", "plain", charset: "x-no-such\r\ncharset"),
            Attachment("2", "data.csv") with { MediaType = "text", MediaSubtype = "csv", Parameters = [new HeaderParameter("charset", "x-no-such")], ContentTransferEncoding = "x-gzip" });

        MessageMapping mapping = IncomingMessageMapper.Map(new FullMessageSummary { Uid = 1, Envelope = new ImapEnvelope(), Body = body });

        Assert.Equal(["x-no-such\r\ncharset", "x-no-such"], mapping.Message.Parts.Select(p => p.Charset));
        Assert.Equal(
            [
                new MessageDataProblem(MessageDataIssue.UnrecognizedCharset, "1", "x-no-such??charset"),
                new MessageDataProblem(MessageDataIssue.UnrecognizedTransferEncoding, "2", "x-gzip"),
            ],
            mapping.Problems);
    }

    private static BodyStructurePart Text(string section, string subtype, string? charset = null, long octets = 120, string? encoding = "7bit") => new()
    {
        PartSpecifier = section,
        MediaType = "text",
        MediaSubtype = subtype,
        Parameters = charset is null ? [] : [new HeaderParameter("charset", charset)],
        ContentTransferEncoding = encoding,
        Octets = octets,
    };

    private static BodyStructurePart Image(string section) => new()
    {
        PartSpecifier = section,
        MediaType = "image",
        MediaSubtype = "png",
        ContentTransferEncoding = "base64",
        Octets = 400,
    };

    private static BodyStructurePart Attachment(string section, string fileName) => new()
    {
        PartSpecifier = section,
        MediaType = "application",
        MediaSubtype = "octet-stream",
        ContentTransferEncoding = "base64",
        Octets = 8,
        FileName = fileName,
        Disposition = new BodyDisposition("attachment", [new HeaderParameter("filename", fileName)]),
    };

    private static BodyStructurePart Multipart(string section, string subtype, params BodyStructurePart[] children) => new()
    {
        PartSpecifier = section,
        MediaType = "multipart",
        MediaSubtype = subtype,
        Children = children,
    };
}
