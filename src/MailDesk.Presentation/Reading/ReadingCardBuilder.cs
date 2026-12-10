using System.Globalization;
using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading.Safety;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Reading;

/// <summary>卡片的動作識別；使用者按下後原樣送回主機。</summary>
internal static class ReadingActions
{
    /// <summary>內文因帳號問題無法下載時，帳號狀態的動作（例如重新登入）的識別：前綴加上動作的名稱。</summary>
    public static string Account(AccountAction action) => "account-" + action;

    public const string ShowRemoteOnce = "remote-once";
    public const string ShowRemoteAlways = "remote-always";
    public const string ShowFullContent = "show-full";
    public const string Retry = "retry";
    public const string ShowOriginal = "show-original";
    public const string ShowConverted = "show-converted";
    public const string ReadAsPlainText = "read-plain";
    public const string ReadFormatted = "read-formatted";
    public const string CopyOriginal = "copy-original";
    public const string CopyDisplayed = "copy-displayed";
}

/// <summary>
/// 把一封郵件的狀態變成閱讀頁上的一張卡片：標頭的各段文字、行內通知、附件列與內文狀態。
/// 文字都在這裡在地化，頁面只負責呈現。
/// </summary>
internal sealed class ReadingCardBuilder(StringTable text, TimeProvider time)
{
    /// <summary>收件者摘要最多列出幾位。</summary>
    private const int NamedRecipients = 3;

    /// <summary>警示中的位址最多的字元數。</summary>
    private const int MaxWarningAddress = 254;

    private static readonly string[] SizeKeys = ["SizeBytes", "SizeKilobytes", "SizeMegabytes", "SizeGigabytes"];

    private readonly StringTable _conversionText = ReadingConversionStrings.Table;
    private readonly StringTable _safetyText = MailSafetyStrings.Table;

    /// <summary>帳號自己的位址（小寫）；收件者摘要與詳細標頭中顯示為「我」。</summary>
    public string SelfAddress { get; set; } = string.Empty;

    /// <summary>台灣繁體顯示的標示提供複製原文與複製顯示的文字（有內文文字的來源與剪貼簿時）。</summary>
    public bool CanCopyText { get; set; }

    /// <summary>顯示中的討論串所屬帳號的同步狀態（與資料夾窗格的帳號節點是同一個）；沒有同步狀態時為 <see langword="null"/>。</summary>
    public AccountStatusViewModel? AccountStatus { get; set; }

    /// <summary>
    /// 帳號目前的狀態本身就說明了問題（停用、需要設定、需要重新登入、需要處理、離線、還原後暫停）時是那個狀態；
    /// 內文因帳號問題無法下載的卡片顯示它的說明與動作。狀態還不知道，或是連線中、同步中、已是最新
    /// （例如下載的連線被拒而同步的連線正常）時為 <see langword="null"/>：卡片只說明帳號目前無法下載，不附動作。
    /// </summary>
    public AccountStatusViewModel? AccountProblem =>
        AccountStatus is { State: { } state } status && AccountStatusText.Icon(state) is not (AccountStatusIcon.None or AccountStatusIcon.Syncing)
            ? status
            : null;

    public ReadingCard Build(ReadingMessageState state, bool collapsible, bool lastDisplayed)
    {
        ThreadMessage message = state.Message;
        DateTimeOffset now = time.GetUtcNow();
        string sender = NameOf(message.From);

        // 草稿卡片只有收件者、摘要與動作：不下載也不顯示內文，沒有通知、附件與詳細標頭
        bool full = state.Expanded && !message.IsDraft;
        return new ReadingCard(message.Id)
        {
            Expanded = state.Expanded,
            Collapsible = collapsible && !lastDisplayed,
            Draft = message.IsDraft,
            Sender = sender.Length > 0 ? sender : text["UnknownSender"],
            SenderAddress = sender == message.From.Address ? string.Empty : message.From.Address,
            AvatarText = Avatar.InitialsFor(message.From.DisplayName, message.From.Address),
            AvatarColor = Avatar.IdentityFor(message.From.Address),
            Snippet = FirstLine(state.DisplaySnippet ?? message.Snippet),
            HasAttachments = message.Attachments.Count > 0,
            Time = ThreadRowText.Time(message.Date, now, time.LocalTimeZone),
            FullTime = ThreadRowText.FullTime(message.Date, time.LocalTimeZone),
            Recipients = RecipientSummary(message),
            Details = full ? Details(message) : [],
            Warnings = message.IsDraft ? [] : Warnings(state),
            Notices = full ? Notices(state) : [],
            Invite = full ? state.InviteCard : null,
            Attachments = full ? Attachments(state) : [],
            Body = full ? Body(state) : ReadingBody.None,
            Conflict = state.Conflict,
            Actions = state.Actions,
        };
    }

    /// <summary>卡片清單頂端的提示：目前的檢視之外（或之內）有幾封郵件被隱藏。</summary>
    public string HiddenNotice(int count, bool viewingDiscarded) =>
        text.Format(viewingDiscarded ? "HiddenElsewhere" : "HiddenDiscarded", count);

    /// <summary>摺疊群組的文字。</summary>
    public string GroupLabel(int count) => text.Format("OlderMessages", count);

    /// <summary>已格式化的大小。</summary>
    public string Size(long bytes)
    {
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < SizeKeys.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return text.Format(SizeKeys[unit], unit == 0 ? bytes : Math.Round(value, value < 10 ? 1 : 0));
    }

    private static string NameOf(EmailAddress address) =>
        string.IsNullOrWhiteSpace(address.DisplayName) ? address.Address : address.DisplayName;

    private static string FirstLine(string snippet)
    {
        int end = snippet.AsSpan().IndexOfAny('\r', '\n');
        return (end < 0 ? snippet : snippet[..end]).Trim();
    }

    private string Mine(EmailAddress address) =>
        string.Equals(address.Address, SelfAddress, StringComparison.OrdinalIgnoreCase) ? text["Me"] : NameOf(address);

    private string Full(EmailAddress address)
    {
        string name = NameOf(address);
        return name == address.Address
            ? address.Address
            : text.Format("AddressWithName", name, address.Address);
    }

    private string RecipientSummary(ThreadMessage message)
    {
        List<EmailAddress> people = [.. message.To, .. message.Cc];
        if (people.Count == 0)
        {
            return text["RecipientsNone"];
        }

        string names = string.Join(text["RecipientSeparator"], people.Take(NamedRecipients).Select(Mine));
        return people.Count <= NamedRecipients
            ? text.Format("RecipientsSome", names)
            : text.Format("RecipientsMore", names, people.Count - NamedRecipients);
    }

    private List<ReadingDetailRow> Details(ThreadMessage message)
    {
        var rows = new List<ReadingDetailRow>(7) { new(text["DetailFrom"], Full(message.From)) };
        if (message.ReplyTo.Count > 0 && !message.ReplyTo.All(address => address == message.From))
        {
            rows.Add(new ReadingDetailRow(text["DetailReplyTo"], Join(message.ReplyTo)));
        }

        if (message.To.Count > 0)
        {
            rows.Add(new ReadingDetailRow(text["DetailTo"], Join(message.To)));
        }

        if (message.Cc.Count > 0)
        {
            rows.Add(new ReadingDetailRow(text["DetailCc"], Join(message.Cc)));
        }

        if (message.Bcc.Count > 0)
        {
            rows.Add(new ReadingDetailRow(text["DetailBcc"], Join(message.Bcc)));
        }

        rows.Add(new ReadingDetailRow(text["DetailDate"], ThreadRowText.FullTime(message.Date, time.LocalTimeZone)));
        if (message.Locations.Count > 0)
        {
            rows.Add(new ReadingDetailRow(text["DetailLocation"], string.Join(text["RecipientSeparator"], message.Locations)));
        }

        return rows;
    }

    private string Join(IReadOnlyList<EmailAddress> addresses) =>
        string.Join(text["RecipientSeparator"], addresses.Select(Full));

    /// <summary>
    /// 標頭的警示：回覆地址的可註冊網域與寄件者不同（只看郵件的標頭，摺疊時也知道），
    /// 以及內容管線算出郵件含有文字與網址不符的連結（產生過框架之後才知道）。
    /// </summary>
    private List<ReadingCardWarning> Warnings(ReadingMessageState state)
    {
        var warnings = new List<ReadingCardWarning>(2);
        IReadOnlyList<EmailAddress> outside = RegistrableDomains.ReplyToOutsideSender(state.Message.From, state.Message.ReplyTo);
        if (outside.Count > 0)
        {
            string first = Clip(outside[0].Address);
            warnings.Add(new ReadingCardWarning(
                ReadingCardWarningKind.ReplyTo,
                outside.Count == 1 ? _safetyText.Format("WarningReplyTo", first) : _safetyText.Format("WarningReplyToMany", first, outside.Count)));
        }

        if (state.Rendered is { DeceptiveLinkCount: > 0 })
        {
            warnings.Add(new ReadingCardWarning(ReadingCardWarningKind.DeceptiveLinks, _safetyText["WarningDeceptiveLinks"]));
        }

        return warnings;
    }

    /// <summary>
    /// 警示中的位址最多這麼長：合法的位址遠短於此，過長的標頭不會讓整張卡片超過閱讀頁的文字上限而被拒絕。
    /// </summary>
    private static string Clip(string address) => address.Length <= MaxWarningAddress ? address : address[..MaxWarningAddress] + "…";

    private List<ReadingNotice> Notices(ReadingMessageState state)
    {
        var notices = new List<ReadingNotice>(5);
        if (Suspicious(state) is { } suspicious)
        {
            notices.Add(suspicious);
        }

        if (RemoteContent(state) is { } remote)
        {
            notices.Add(remote);
        }

        if (state.Rendered is { Truncated: true } && !state.Untruncated)
        {
            notices.Add(new ReadingNotice(
                ReadingNoticeKind.Truncated,
                text["TruncatedNotice"],
                [],
                [new ReadingNoticeAction(ReadingActions.ShowFullContent, text["ShowFullContent"])]));
        }

        if (BodyUnavailable(state) is { } unavailable)
        {
            notices.Add(unavailable);
        }

        if (DataProblems(state) is { } problems)
        {
            notices.Add(problems);
        }

        if (Converted(state) is { } converted)
        {
            notices.Add(converted);
        }

        return notices;
    }

    /// <summary>
    /// 內文的文字被轉換（或可以轉換而正顯示原文）時的標示與切換：顯示原文或顯示台灣繁體、以純文字閱讀或以原本的格式閱讀，
    /// 以及複製原文與複製顯示的文字。轉換不會改變任何文字時（包括關閉、引擎無法使用）沒有這則通知。
    /// </summary>
    private ReadingNotice? Converted(ReadingMessageState state)
    {
        if (state.Rendered is not { ConversionAvailable: true } rendered)
        {
            return null;
        }

        List<ReadingNoticeAction> actions =
        [
            rendered.ConversionApplied
                ? new ReadingNoticeAction(ReadingActions.ShowOriginal, _conversionText["ShowOriginal"])
                : new ReadingNoticeAction(ReadingActions.ShowConverted, _conversionText["ShowConverted"]),
            state.PlainTextReading
                ? new ReadingNoticeAction(ReadingActions.ReadFormatted, _conversionText["ReadFormatted"])
                : new ReadingNoticeAction(ReadingActions.ReadAsPlainText, _conversionText["ReadAsPlainText"]),
        ];
        if (CanCopyText)
        {
            actions.Add(new ReadingNoticeAction(ReadingActions.CopyOriginal, _conversionText["CopyOriginal"]));
            actions.Add(new ReadingNoticeAction(ReadingActions.CopyDisplayed, _conversionText["CopyDisplayed"]));
        }

        return new ReadingNotice(
            ReadingNoticeKind.Converted,
            _conversionText[rendered.ConversionApplied ? "Converted" : "ShowingOriginal"],
            [],
            actions);
    }

    private ReadingNotice? Suspicious(ReadingMessageState state)
    {
        IReadOnlyList<SuspiciousReason> reasons = SuspiciousMessages.Check(new SuspiciousMessageFacts(
            state.Message.From,
            state.Message.ReplyTo,
            state.Message.HasJunkPlacement,
            state.Rendered?.DeceptiveLinkCount ?? 0));
        return reasons.Count == 0
            ? null
            : new ReadingNotice(
                ReadingNoticeKind.Suspicious,
                text["SuspiciousNotice"],
                [.. reasons.Select(reason => text["Suspicious" + reason])],
                []);
    }

    private ReadingNotice? RemoteContent(ReadingMessageState state)
    {
        if (state.Rendered is not { RemoteResourceCount: > 0 } rendered)
        {
            return null;
        }

        List<string> details = rendered.TrackersRemoved > 0 ? [text.Format("TrackersRemoved", rendered.TrackersRemoved)] : [];
        if (state.Message.HasJunkPlacement)
        {
            return new ReadingNotice(ReadingNoticeKind.RemoteContent, text["RemoteBlockedInJunk"], details, []);
        }

        if (rendered.RemoteContentShown)
        {
            return new ReadingNotice(ReadingNoticeKind.RemoteContent, text["RemoteShown"], details, []);
        }

        return new ReadingNotice(
            ReadingNoticeKind.RemoteContent,
            text["RemoteBlocked"],
            details,
            [
                new ReadingNoticeAction(ReadingActions.ShowRemoteOnce, text["RemoteShowOnce"]),
                new ReadingNoticeAction(ReadingActions.ShowRemoteAlways, text.Format("RemoteShowAlways", state.Message.From.Address)),
            ]);
    }

    private ReadingNotice? BodyUnavailable(ReadingMessageState state)
    {
        if (state.Phase != BodyPhase.Unavailable || state.Outcome is not { } outcome)
        {
            return null;
        }

        // 帳號層級的問題不逐封重試：顯示帳號狀態的說明與它可以執行的動作（與資料夾窗格的帳號節點相同）
        if (outcome is ContentOutcome.AccountNotSyncing or ContentOutcome.AccountError && AccountProblem is { } account)
        {
            return new ReadingNotice(
                ReadingNoticeKind.BodyUnavailable,
                text["BodyAccountStatus"],
                [account.Message],
                [.. account.Actions.Select(item => new ReadingNoticeAction(ReadingActions.Account(item.Action), item.Label))]);
        }

        (string key, bool retry) = outcome switch
        {
            ContentOutcome.NeedsConnection => ("BodyNeedsConnection", true),
            ContentOutcome.AccountNotSyncing or ContentOutcome.AccountError => ("BodyAccountProblem", false),
            ContentOutcome.NotOnServer => ("BodyNotOnServer", false),
            _ => ("BodyFailed", true),
        };
        return new ReadingNotice(
            ReadingNoticeKind.BodyUnavailable,
            text[key],
            [],
            retry ? [new ReadingNoticeAction(ReadingActions.Retry, text["Retry"])] : []);
    }

    private ReadingNotice? DataProblems(ReadingMessageState state)
    {
        if (state.Rendered is not { Problems.Count: > 0 } rendered)
        {
            return null;
        }

        IReadOnlyList<string> details =
        [
            .. rendered.Problems
                .Select(problem => problem.Kind)
                .Distinct()
                .Select(kind => text["Problem" + kind]),
        ];
        return new ReadingNotice(ReadingNoticeKind.DataProblem, text["DataProblemNotice"], details, []);
    }

    private ReadingBody Body(ReadingMessageState state)
    {
        if (state.Phase == BodyPhase.Loading)
        {
            bool slow = state.LoadingSince is { } since && time.GetUtcNow() - since >= TimeSpan.FromSeconds(10);
            return new ReadingBody(ReadingBodyKind.Loading) { Text = slow ? text["StillDownloading"] : null };
        }

        if (state.HasNoText && state.Phase == BodyPhase.Ready)
        {
            return new ReadingBody(ReadingBodyKind.Message) { Text = text["NoTextContent"] };
        }

        if (state.Rendered is not { } rendered)
        {
            // 無法顯示的原因已經在行內通知中說明；內文的位置只留一句話
            return new ReadingBody(ReadingBodyKind.Message) { Text = text["BodyUnavailable"] };
        }

        return new ReadingBody(ReadingBodyKind.Frame)
        {
            FrameContent = rendered.FrameContent,
            FrameCsp = rendered.FrameCsp,
            HasQuote = rendered.HasQuote,
            QuoteCollapsed = rendered.QuoteFoldedByDefault,
            Colors = rendered.Colors,
        };
    }

    private List<ReadingAttachment> Attachments(ReadingMessageState state)
    {
        var listed = new List<ReadingAttachment>();
        foreach (AttachmentInfo attachment in state.Message.Attachments)
        {
            listed.Add(Attachment(state, attachment.Section, attachment.FileName, attachment.ContentType, attachment.Size, attachment.IsDownloaded));
        }

        // 沒有寫進內文的內嵌部分（沒有被參照、格式不支援或超過上限）也列在附件列
        foreach (string section in state.Rendered?.InlineSectionsForAttachments ?? [])
        {
            if (state.Message.Attachments.Any(attachment => attachment.Section == section))
            {
                continue;
            }

            InlinePartInfo? part = state.InlineParts.FirstOrDefault(inline => inline.Section == section);
            listed.Add(Attachment(state, section, null, part?.ContentType ?? string.Empty, part?.Size ?? 0, part?.IsDownloaded ?? false));
        }

        return listed;
    }

    private ReadingAttachment Attachment(ReadingMessageState state, string section, string? fileName, string contentType, long? size, bool downloaded)
    {
        AttachmentState progress = state.AttachmentFor(section);
        if (progress.State == ReadingAttachmentState.NotDownloaded && downloaded)
        {
            progress.State = ReadingAttachmentState.Downloaded;
        }

        string name = AttachmentFileNames.ForDisplay(fileName);
        if (name.Length == 0)
        {
            name = AttachmentFileNames.DefaultName(text["AttachmentDefaultName"], contentType);
        }

        return new ReadingAttachment(
            section,
            name,
            Size(size ?? 0),
            progress.State,
            progress.Progress is { } percent ? Math.Round(percent, 1) : null,
            IconFor(contentType, name));
    }

    /// <summary>類型圖示：先看宣告的型別，再看第一段，最後看副檔名。</summary>
    private static string IconFor(string contentType, string fileName)
    {
        string media = contentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        if (AttachmentIcons.ByMediaType.TryGetValue(media, out string? byType))
        {
            return byType;
        }

        string extension = AttachmentFileNames.ActualExtension(fileName);
        if (AttachmentIcons.ByExtension.TryGetValue(extension, out string? byExtension))
        {
            return byExtension;
        }

        string top = media.Split('/', 2)[0];
        return AttachmentIcons.ByTopLevelType.TryGetValue(top, out string? byTop) ? byTop : AttachmentIcons.Fallback;
    }
}

/// <summary>
/// 頭像的文字與識別色。規則與原生頭像相同：名稱的第一個文字或數字，底色由位址的雜湊決定，
/// 同一個位址在任何程序、任何版本都得到相同的色號。
/// </summary>
internal static class Avatar
{
    /// <summary>沒有位址時的中性色號。</summary>
    private const int Neutral = 8;

    public static string InitialsFor(string? name, string? address) =>
        FirstSignificant(name) ?? FirstSignificant(address) ?? string.Empty;

    public static int IdentityFor(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return Neutral;
        }

        uint hash = 2166136261;
        foreach (char character in address.Trim().ToLowerInvariant())
        {
            hash = (hash ^ character) * 16777619;
        }

        // FNV 的低位元混合得很差（只由每個字元的低位元決定），取最高的三個位元選色
        return (int)(hash >> 29) + 1;
    }

    private static string? FirstSignificant(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) || Rune.IsDigit(rune))
            {
                return Rune.ToUpper(rune, CultureInfo.CurrentCulture).ToString();
            }
        }

        return null;
    }
}
