using System.Text;
using System.Text.RegularExpressions;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>討論串中可以作為回覆目標的一封郵件。</summary>
/// <param name="Message">郵件的識別碼。</param>
/// <param name="ReceivedAt">收信時間。</param>
/// <param name="IsDraft">是草稿（本機草稿或伺服器上的草稿郵件）。</param>
/// <param name="IsVisible">在目前的閱讀區中顯示（沒有被隱藏）。</param>
public sealed record ReplyCandidate(MessageId Message, DateTimeOffset ReceivedAt, bool IsDraft, bool IsVisible);

/// <summary>
/// 建立草稿的推導規則：每種草稿的收件者、副本、主旨、身分、References、引文、轉寄標頭、要複製的附件與初始焦點。
/// 只依輸入計算，不讀資料庫、不依目前的時間。
/// </summary>
public static partial class DraftDerivation
{
    private const string MessageAttachmentType = "message/rfc822";

    /// <summary>
    /// 討論串層級的回覆命令的目標：依收信時間最後一封可見、不是草稿的郵件（時間相同時取序列中較後面的）；
    /// 沒有時為 <see langword="null"/>。逐封的命令直接以那一封為目標，不經過這裡。
    /// </summary>
    public static MessageId? SelectReplyTarget(IEnumerable<ReplyCandidate> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ReplyCandidate? best = null;
        foreach (ReplyCandidate candidate in messages)
        {
            if (candidate.IsVisible && !candidate.IsDraft && (best is null || candidate.ReceivedAt >= best.ReceivedAt))
            {
                best = candidate;
            }
        }

        return best?.Message;
    }

    /// <summary>依種類推導新草稿的所有內容。</summary>
    /// <exception cref="ArgumentException">新信以外的種類沒有提供來源郵件。</exception>
    public static DraftSeed Create(DraftRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Kind == DraftKind.New)
        {
            return CreateNew(request);
        }

        SourceMessage source = request.Source
            ?? throw new ArgumentException("A source message is required for replies, forwards and resends.", nameof(request));
        return request.Kind switch
        {
            DraftKind.Reply or DraftKind.ReplyAll => CreateReply(request, source),
            DraftKind.Forward or DraftKind.ForwardAsAttachment => CreateForward(request, source),
            DraftKind.Resend => CreateResend(request, source),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Kind, "Unknown draft kind."),
        };
    }

    /// <summary>寄件者在引言與轉寄標頭中的寫法：名稱加角括號位址，沒有名稱時只有位址。</summary>
    public static string FormatAddress(EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string name = address.DisplayName?.Trim() ?? string.Empty;
        return name.Length == 0 ? address.Address : $"{name} <{address.Address}>";
    }

    /// <summary>
    /// <paramref name="html"/> 中以 <c>cid:</c> 參照的 Content-ID（百分比編碼已解碼、不含角括號），不分大小寫不重複。
    /// </summary>
    public static IReadOnlySet<string> ReferencedContentIds(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in CidReference().Matches(html))
        {
            ids.Add(StripAngles(Uri.UnescapeDataString(match.Groups[1].Value)));
        }

        return ids;
    }

    private static DraftSeed CreateNew(DraftRequest request)
    {
        SendingIdentity? identity = IdentitySelection.ForNewMessage(request.Identities, request.ViewAccount, request.DefaultIdentity);
        MailtoMessage? mailto = request.Mailto;
        DraftAddresses addresses = mailto is null ? DraftAddresses.Empty : new DraftAddresses(mailto.To, mailto.Cc, mailto.Bcc);
        string subject = mailto?.Subject ?? string.Empty;
        return new DraftSeed(
            DraftKind.New,
            request.Format,
            identity?.Account,
            identity,
            addresses,
            subject,
            ShowSubject: true,
            DraftReferences.None,
            Source: null,
            Thread: null,
            Quote: null,
            ForwardHeader: null,
            mailto?.BodyLines ?? [],
            ImportHtml: null,
            PartsToCopy: [],
            Focus(addresses, subject));
    }

    private static DraftSeed CreateReply(DraftRequest request, SourceMessage source)
    {
        MyAddresses me = MyAddresses.From(request.Identities);
        DraftAddresses addresses = request.Kind == DraftKind.ReplyAll
            ? ReplyRecipients.ForReplyAll(source, me)
            : new DraftAddresses(ReplyRecipients.ForReply(source, me), [], []);
        string subject = DraftSubject.ForReply(source.Subject);
        QuoteSource content = request.Content ?? new QuoteSource(string.Empty, string.Empty);
        ComposeFormatting formatting = request.Formatting;
        string attribution = string.Format(
            formatting.Culture,
            formatting.AttributionFormat,
            FormatDate(source.Date, formatting),
            source.From is { } from ? FormatAddress(from) : string.Empty);
        DraftQuote quote = new(source.MessageIdHeader?.Trim() ?? string.Empty, QuoteKind.Reply, attribution, content.Html, content.Text, Collapsed: true);
        return new DraftSeed(
            request.Kind,
            request.Format,
            source.Account,
            IdentitySelection.ForReplyOrForward(source, request.Identities),
            addresses,
            subject,
            ShowSubject: false,
            DraftReferences.FromSource(source),
            source.Message,
            source.Thread,
            quote,
            ForwardHeader: null,
            BodyLines: [],
            ImportHtml: null,
            InlineCopies(source, content.Html),
            Focus(addresses, subject));
    }

    private static DraftSeed CreateForward(DraftRequest request, SourceMessage source)
    {
        string subject = DraftSubject.ForForward(source.Subject);
        DraftReferences references = DraftReferences.FromSource(source);
        DraftQuote? quote = null;
        ForwardHeader? header = null;
        List<SourcePartCopy> parts;
        if (request.Kind == DraftKind.Forward)
        {
            QuoteSource content = request.Content ?? new QuoteSource(string.Empty, string.Empty);
            header = ForwardHeaderOf(source, request.Formatting);
            quote = new DraftQuote(source.MessageIdHeader?.Trim() ?? string.Empty, QuoteKind.Forward, string.Empty, content.Html, content.Text, Collapsed: false);
            parts = [.. AttachmentCopies(source), .. InlineCopies(source, content.Html)];
        }
        else
        {
            parts = [new SourcePartCopy(SourcePartKind.OriginalMessage, string.Empty, null, MessageFileName(source.Subject, request.Formatting), MessageAttachmentType, null)];
        }

        return new DraftSeed(
            request.Kind,
            request.Format,
            source.Account,
            IdentitySelection.ForReplyOrForward(source, request.Identities),
            DraftAddresses.Empty,
            subject,
            ShowSubject: true,
            references with { InReplyTo = null },
            source.Message,
            source.Thread,
            quote,
            header,
            BodyLines: [],
            ImportHtml: null,
            parts,
            Focus(DraftAddresses.Empty, subject));
    }

    private static DraftSeed CreateResend(DraftRequest request, SourceMessage source)
    {
        DraftAddresses addresses = new(source.To, source.Cc, []);
        string importHtml = request.Content is { } content ? ImportHtmlOf(content) : string.Empty;
        return new DraftSeed(
            DraftKind.Resend,
            request.Format,
            source.Account,
            IdentitySelection.ForResend(source, request.Identities),
            addresses,
            source.Subject,
            ShowSubject: true,
            DraftReferences.None,
            source.Message,
            Thread: null,
            Quote: null,
            ForwardHeader: null,
            BodyLines: [],
            importHtml,
            [.. AttachmentCopies(source), .. InlineCopies(source, importHtml)],
            Focus(addresses, source.Subject));
    }

    private static ForwardHeader ForwardHeaderOf(SourceMessage source, ComposeFormatting formatting)
    {
        (string Label, string Value)[] rows =
        [
            (formatting.FromLabel, source.From is { } from ? FormatAddress(from) : string.Empty),
            (formatting.DateLabel, FormatDate(source.Date, formatting)),
            (formatting.SubjectLabel, source.Subject),
            (formatting.ToLabel, string.Join(", ", source.To.Select(FormatAddress))),
            (formatting.CcLabel, string.Join(", ", source.Cc.Select(FormatAddress))),
        ];
        return new ForwardHeader(
            formatting.ForwardTitle,
            [.. rows.Where(row => !string.IsNullOrWhiteSpace(row.Value)).Select(row => new ForwardHeaderRow(row.Label, row.Value))]);
    }

    private static string FormatDate(DateTimeOffset date, ComposeFormatting formatting) =>
        TimeZoneInfo.ConvertTime(date, formatting.TimeZone).ToString(formatting.DateTimeFormat, formatting.Culture);

    private static IEnumerable<SourcePartCopy> AttachmentCopies(SourceMessage source) =>
        source.Attachments.Select(part => new SourcePartCopy(SourcePartKind.Attachment, part.Section, null, part.FileName, part.ContentType, part.Size));

    private static List<SourcePartCopy> InlineCopies(SourceMessage source, string html)
    {
        IReadOnlySet<string> referenced = ReferencedContentIds(html);
        return
        [
            .. source.InlineParts
                .Where(part => part.ContentId is not null && referenced.Contains(StripAngles(part.ContentId)))
                .Select(part => new SourcePartCopy(SourcePartKind.InlineResource, part.Section, StripAngles(part.ContentId!), part.FileName, part.ContentType, part.Size)),
        ];
    }

    private static string MessageFileName(string subject, ComposeFormatting formatting)
    {
        char[] invalid = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];
        StringBuilder name = new(subject.Length);
        foreach (char c in subject)
        {
            name.Append(char.IsControl(c) || invalid.Contains(c) ? '_' : c);
        }

        string stem = name.ToString().Trim().TrimEnd('.');
        return (stem.Length == 0 ? formatting.UntitledMessageFileName : stem) + ".eml";
    }

    /// <summary>再次寄送匯入的 HTML：有 HTML 時直接用；只有純文字時每行轉為一個 HTML 編碼的段落。</summary>
    private static string ImportHtmlOf(QuoteSource content)
    {
        if (content.Html.Length > 0 || content.Text.Length == 0)
        {
            return content.Html;
        }

        StringBuilder html = new();
        foreach (string line in content.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            html.Append("<p>").Append(line.Length == 0 ? "<br>" : System.Net.WebUtility.HtmlEncode(line)).Append("</p>");
        }

        return html.ToString();
    }

    private static ComposeFocus Focus(DraftAddresses addresses, string subject) =>
        addresses.To.Count == 0 ? ComposeFocus.Recipients
        : string.IsNullOrWhiteSpace(subject) ? ComposeFocus.Subject
        : ComposeFocus.Body;

    private static string StripAngles(string contentId)
    {
        string trimmed = contentId.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>' ? trimmed[1..^1] : trimmed;
    }

    [GeneratedRegex("cid:([^\"'\\s<>()]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CidReference();
}
