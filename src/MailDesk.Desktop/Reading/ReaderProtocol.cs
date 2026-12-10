using System.Globalization;
using System.Text.Json.Nodes;
using MailDesk.Presentation.Reading;

namespace MailDesk.Desktop.Reading;

/// <summary>閱讀頁協定的欄位上限；主機產生的資料超過時代表主機端有錯，整則拒絕而不是截斷後送出。</summary>
public static class ReaderLimits
{
    /// <summary>一個討論串的卡片與摺疊群組合計。</summary>
    public const int Items = 500;

    public const int Attachments = 100;

    public const int Notices = 8;

    public const int NoticeDetails = 10;

    public const int NoticeActions = 4;

    public const int CardActions = 6;

    /// <summary>卡片標頭的警示；每種最多一則。</summary>
    public const int CardWarnings = 4;

    public const int DetailRows = 16;

    /// <summary>名稱、摘要、通知與字串表的文字。</summary>
    public const int Text = 1000;

    /// <summary>時間、大小、標籤這類短文字。</summary>
    public const int ShortText = 200;

    public const int AvatarText = 8;

    /// <summary>詳細標頭一列的值（收件者可能很多）。</summary>
    public const int DetailValue = 20_000;

    /// <summary>框架的內容：截斷後的 HTML 加上以 data: 網址寫入的圖片。</summary>
    public const int FrameContent = 50_000_000;

    public const int FrameCsp = 2000;

    public const int Language = 35;

    /// <summary>信內尋找一次查詢最多的值數（原文，加上之後的正規化值）。</summary>
    public const int FindValues = 4;

    /// <summary>信內尋找每個查詢值的字元數上限。</summary>
    public const int FindValue = 256;

    /// <summary>信內尋找最多標示的命中數；超過時頁面回報已達上限。</summary>
    public const int FindMatches = 999;

    /// <summary>邀請卡片的資料列。</summary>
    public const int InviteRows = 8;

    /// <summary>邀請卡片的說明文字。</summary>
    public const int InviteNotes = 6;

    /// <summary>邀請卡片的回覆按鈕。</summary>
    public const int InviteAnswers = 3;

    /// <summary>邀請卡片列出的時間衝突。</summary>
    public const int InviteConflicts = 3;

    /// <summary>邀請卡片「同時加入行事曆」可以選擇的行事曆。</summary>
    public const int InviteCalendars = 50;

    /// <summary>邀請卡片上與行事曆有關的按鈕（提議新時間、接受或拒絕提議、從行事曆移除）。</summary>
    public const int InviteCommands = 4;
}

/// <summary>主機送給閱讀頁的訊息型別。</summary>
public static class ReaderHostMessages
{
    public const string Init = "init";
    public const string ShowThread = "showThread";
    public const string UpdateCard = "updateCard";
    public const string RemoveCard = "removeCard";
    public const string ScrollToCard = "scrollToCard";
    public const string FocusCard = "focusCard";
    public const string Clear = "clear";

    /// <summary>在討論串已載入的內文中尋找（查詢的值、查詢世代、是否顯示目前的命中）。</summary>
    public const string Find = "find";

    /// <summary>移到下一個命中（最後一個之後回到第一個）。</summary>
    public const string FindNext = "findNext";

    /// <summary>移到上一個命中（第一個之前回到最後一個）。</summary>
    public const string FindPrevious = "findPrevious";

    /// <summary>結束尋找並移除所有標示。</summary>
    public const string ClearFind = "clearFind";
}

/// <summary>閱讀頁送給主機的訊息型別。</summary>
public static class ReaderPageMessages
{
    public const string Ready = "ready";
    public const string Rejected = "rejected";
    public const string ToggleCard = "toggleCard";
    public const string ExpandGroup = "expandGroup";
    public const string ShowHidden = "showHidden";
    public const string NoticeAction = "noticeAction";
    public const string AttachmentAction = "attachmentAction";
    public const string SaveAllAttachments = "saveAllAttachments";
    public const string DetailsToggled = "detailsToggled";

    /// <summary>使用者在頁面中切換了一封郵件的末端引文；帶切換之後是否展開。</summary>
    public const string QuoteToggled = "quoteToggled";

    /// <summary>鍵盤焦點移到某一張卡片之內，或離開所有卡片（郵件識別碼為 null）。</summary>
    public const string CardFocused = "cardFocused";

    /// <summary>按下卡片上的動作（回覆、全部回覆、轉寄、更多、繼續編輯、捨棄、退訂）。</summary>
    public const string CardAction = "cardAction";

    /// <summary>信內尋找的結果：查詢世代、總數、目前是第幾個、是否超過上限。</summary>
    public const string FindResult = "findResult";

    /// <summary>按下邀請卡片上的動作（接受、暫定、拒絕、匯出、開啟地點、前往較新的版本、在行事曆中檢視）。</summary>
    public const string InviteAction = "inviteAction";

    /// <summary>按下邀請卡片上列出的一個時間衝突（卡片上的順序，從 0 起算）：在行事曆中檢視它。</summary>
    public const string InviteConflict = "inviteConflict";

    /// <summary>邀請卡片上「同時加入行事曆」的勾選或行事曆的選擇改變：送出兩者目前的值。</summary>
    public const string InviteCalendar = "inviteCalendar";
}

/// <summary>協定不符時擲出；主機端的錯誤，不應該送出去。</summary>
public sealed class ReaderProtocolException(string message) : InvalidOperationException(message);

/// <summary>
/// 閱讀頁橋接協定的主機端：把閱讀區的模型寫成頁面的訊息欄位、驗證它們符合頁面的規則，
/// 以及讀取頁面送來的訊息。欄位的名稱、型別與上限都與閱讀頁的協定定義相同。
/// </summary>
/// <remarks>
/// 頁面會拒絕任何不合規的訊息，所以主機在送出之前自己先驗證一次：不合規是主機端的錯誤，
/// 在測試中就要被發現，而不是在使用者面前變成空白的閱讀區。
/// </remarks>
public static class ReaderProtocol
{
    /// <summary>頁面的數字是 JavaScript 的數字，超過這個值的整數不再精確。</summary>
    private const long MaxSafeInteger = 9_007_199_254_740_991;

    /// <summary>介面字串表的鍵，與閱讀頁的 <c>string-keys</c> 一致（不多不少）。</summary>
    public static readonly IReadOnlyList<string> StringKeys =
    [
        "PageTitle", "CardList", "ShowHidden", "Draft", "HasAttachments", "DetailsLabel", "MessageContent", "Loading",
        "QuotedText", "Attachments", "OpenAttachment", "SaveAttachment", "CancelDownload", "SaveAllAttachments",
        "NotDownloaded", "Downloading", "Downloaded", "DownloadFailed", "NoticeInfo", "NoticeWarning",
        "MessageActions", "Reply", "ReplyAll", "Forward", "MoreActions", "ContinueDraft", "DiscardDraft", "Unsubscribe", "PreviewAttachment",
    ];

    /// <summary>字串表在頁面上的鍵；順序與 <see cref="StringKeys"/> 相同。</summary>
    private static readonly string[] PageStringKeys =
    [
        "pageTitle", "cardList", "showHidden", "draft", "hasAttachments", "detailsLabel", "messageContent", "loading",
        "quotedText", "attachments", "openAttachment", "saveAttachment", "cancelDownload", "saveAllAttachments",
        "notDownloaded", "downloading", "downloaded", "downloadFailed", "noticeInfo", "noticeWarning",
        "messageActions", "reply", "replyAll", "forward", "moreActions", "continueDraft", "discardDraft", "unsubscribe", "previewAttachment",
    ];

    /// <summary>卡片除了識別碼以外的欄位，依頁面定義的順序。</summary>
    private static readonly string[] CardFields =
    [
        "expanded", "collapsible", "draft", "conflict", "sender", "senderAddress", "avatar", "snippet", "hasAttachments",
        "time", "fullTime", "recipients", "details", "warnings", "notices", "invite", "attachments", "actions", "body",
    ];

    /// <summary>邀請卡片的種類在頁面上的名稱，依 <see cref="ReadingInviteMethod"/> 的順序。</summary>
    private static readonly string[] InviteMethods = ["request", "update", "cancel", "reply", "other", "counter", "declineCounter"];

    /// <summary>邀請卡片資料列的種類在頁面上的名稱，依 <see cref="ReadingInviteRowKind"/> 的順序。</summary>
    private static readonly string[] InviteRowKinds = ["time", "originalTime", "recurrence", "location", "organizer", "attendees"];

    /// <summary>回覆按鈕的識別，依 <see cref="Core.Invites.InviteAnswer"/> 的順序。</summary>
    private static readonly string[] InviteAnswerIds = ["accept", "tentative", "decline"];

    /// <summary>邀請卡片的動作在頁面上的名稱，依 <see cref="ReadingInviteAction"/> 的順序。</summary>
    private static readonly string[] InviteActionNames =
    [
        "accept", "tentative", "decline", "export", "openLocation", "showNewer", "showInCalendar",
        "proposeNewTime", "acceptProposal", "declineProposal", "removeFromCalendar",
    ];

    /// <summary>與行事曆有關的按鈕的識別（<see cref="InviteActionNames"/> 的最後四個）。</summary>
    private static readonly string[] InviteCommandIds = ["proposeNewTime", "acceptProposal", "declineProposal", "removeFromCalendar"];

    /// <summary>卡片動作在頁面上的名稱，依 <see cref="ReadingCardAction"/> 的順序。</summary>
    private static readonly string[] CardActionNames = ["reply", "replyAll", "forward", "more", "continueDraft", "discardDraft", "unsubscribe"];

    /// <summary>卡片標頭的警示在頁面上的名稱，依 <see cref="ReadingCardWarningKind"/> 的順序。</summary>
    private static readonly string[] CardWarningKinds = ["replyTo", "deceptiveLinks"];

    private static readonly string[] NoticeKinds = ["suspicious", "remoteContent", "truncated", "bodyUnavailable", "dataProblem", "converted"];

    private static readonly string[] AttachmentStates = ["notDownloaded", "downloading", "downloaded", "failed"];

    private static readonly string[] AttachmentActions = ["open", "save", "cancel", "preview"];

    private static readonly string[] ColorModes = ["theme", "originalOnPaper", "mailAdapts"];

    private static readonly string[] AttachmentIconNames =
    [
        "file", "image", "audio", "video", "pdf", "document", "spreadsheet", "presentation",
        "archive", "text", "message", "calendar", "executable",
    ];

    /// <summary>頁面可以送給主機的型別與各自允許的欄位（外框以外）；<c>ready</c> 是橋接內建的。</summary>
    public static IReadOnlyDictionary<string, string[]> PageMessageFields { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [ReaderPageMessages.Rejected] = ["reason", "rejectedType", "source"],
        [ReaderPageMessages.ToggleCard] = ["messageId", "expanded"],
        [ReaderPageMessages.ExpandGroup] = ["threadId", "groupId"],
        [ReaderPageMessages.ShowHidden] = ["threadId"],
        [ReaderPageMessages.NoticeAction] = ["messageId", "kind", "action"],
        [ReaderPageMessages.AttachmentAction] = ["messageId", "attachmentId", "action"],
        [ReaderPageMessages.SaveAllAttachments] = ["messageId"],
        [ReaderPageMessages.DetailsToggled] = ["messageId", "open"],
        [ReaderPageMessages.QuoteToggled] = ["messageId", "expanded"],
        [ReaderPageMessages.CardFocused] = ["messageId"],
        [ReaderPageMessages.CardAction] = ["messageId", "action"],
        [ReaderPageMessages.FindResult] = ["generation", "total", "current", "limitReached"],
        [ReaderPageMessages.InviteAction] = ["messageId", "action"],
        [ReaderPageMessages.InviteConflict] = ["messageId", "index"],
        [ReaderPageMessages.InviteCalendar] = ["messageId", "add", "calendarId"],
    };

    /// <summary>邀請卡片的動作在頁面上的名稱對應的動作；名稱不認得時傳回 <see langword="false"/>。</summary>
    public static bool TryReadInviteAction(string? name, out ReadingInviteAction action)
    {
        int index = name is null ? -1 : System.Array.IndexOf(InviteActionNames, name);
        action = index >= 0 ? (ReadingInviteAction)index : default;
        return index >= 0;
    }

    /// <summary>卡片動作在頁面上的名稱對應的動作；名稱不認得時傳回 <see langword="false"/>。</summary>
    public static bool TryReadCardAction(string? name, out ReadingCardAction action)
    {
        int index = name is null ? -1 : System.Array.IndexOf(CardActionNames, name);
        action = index >= 0 ? (ReadingCardAction)index : default;
        return index >= 0;
    }

    /// <summary>
    /// 頁面可以送出的訊息與欄位，以及取代頁面內容的主機訊息（送出之後，頁面依舊內容送來的訊息是過期的）。
    /// </summary>
    public static ReaderBridgeSchema Schema { get; } = new(PageMessageFields, [ReaderHostMessages.ShowThread, ReaderHostMessages.Clear]);

    /// <summary>識別碼的格式：主機的資料列識別碼或 MIME 部分編號，不含會被誤當成標記的字元。</summary>
    public static bool IsIdentifier(string? value) =>
        value is { Length: > 0 and <= 64 } && value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '-');

    /// <summary><c>init</c> 的欄位：介面字串表、介面語言與是否減少動態效果。</summary>
    public static JsonObject Init(Func<string, string> text, CultureInfo language, bool reducedMotion)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(language);
        var strings = new JsonObject();
        for (int index = 0; index < StringKeys.Count; index++)
        {
            strings[PageStringKeys[index]] = text(StringKeys[index]);
        }

        return new JsonObject
        {
            ["strings"] = strings,
            ["language"] = language.Name.Length > 0 ? language.Name : "en",
            ["reducedMotion"] = reducedMotion,
        };
    }

    /// <summary><c>showThread</c> 的欄位。</summary>
    public static JsonObject ShowThread(string threadId, string? hiddenNotice, IReadOnlyList<ReadingItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var list = new JsonArray();
        foreach (ReadingItem item in items)
        {
            list.Add(item switch
            {
                ReadingCardItem card => Card(card.Card),
                ReadingGroupItem group => new JsonObject
                {
                    ["kind"] = "group",
                    ["groupId"] = group.GroupId,
                    ["label"] = group.Label,
                },
                _ => throw new ReaderProtocolException("A thread item is neither a card nor a group."),
            });
        }

        return new JsonObject
        {
            ["threadId"] = threadId,
            ["hidden"] = hiddenNotice is null ? null : new JsonObject { ["text"] = hiddenNotice },
            ["items"] = list,
        };
    }

    /// <summary><c>updateCard</c> 的欄位：郵件識別碼加上卡片的全部欄位。</summary>
    public static JsonObject UpdateCard(ReadingCard card)
    {
        JsonObject fields = Card(card);
        fields.Remove("kind");
        return fields;
    }

    /// <summary>只帶一個郵件識別碼的訊息（<c>removeCard</c>、<c>scrollToCard</c>、<c>focusCard</c>）。</summary>
    public static JsonObject ForMessage(string messageId) => new() { ["messageId"] = messageId };

    /// <summary><c>find</c> 的欄位：查詢世代（頁面的結果原樣帶回）、查詢的值，以及是否設定並捲到目前的命中。</summary>
    public static JsonObject Find(long generation, IReadOnlyList<string> values, bool showCurrent)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new JsonObject
        {
            ["generation"] = generation,
            ["values"] = new JsonArray([.. values.Select(value => (JsonNode)JsonValue.Create(value))]),
            ["showCurrent"] = showCurrent,
        };
    }

    /// <summary>
    /// 驗證一則主機訊息的欄位符合頁面的規則；不符時擲出 <see cref="ReaderProtocolException"/>。
    /// </summary>
    public static void Validate(string type, JsonObject? fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        switch (type)
        {
            case ReaderHostMessages.Init:
                ValidateInit(Require(fields, type));
                break;
            case ReaderHostMessages.ShowThread:
                ValidateShowThread(Require(fields, type));
                break;
            case ReaderHostMessages.UpdateCard:
                ValidateUpdateCard(Require(fields, type));
                break;
            case ReaderHostMessages.RemoveCard:
            case ReaderHostMessages.ScrollToCard:
            case ReaderHostMessages.FocusCard:
                Keys(Require(fields, type), type, ["messageId"]);
                Identifier(Require(fields, type), "messageId");
                break;
            case ReaderHostMessages.Clear:
            case ReaderHostMessages.FindNext:
            case ReaderHostMessages.FindPrevious:
            case ReaderHostMessages.ClearFind:
                if (fields is { Count: > 0 })
                {
                    throw new ReaderProtocolException($"'{type}' takes no fields.");
                }

                break;
            case ReaderHostMessages.Find:
                ValidateFind(Require(fields, type));
                break;
            default:
                throw new ReaderProtocolException($"'{type}' is not a host message.");
        }
    }

    private static JsonObject Card(ReadingCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return new JsonObject
        {
            ["kind"] = "card",
            ["messageId"] = card.Message.Value.ToString(CultureInfo.InvariantCulture),
            ["expanded"] = card.Expanded,
            ["collapsible"] = card.Collapsible,
            ["draft"] = card.Draft,
            ["conflict"] = card.Conflict,
            ["sender"] = card.Sender,
            ["senderAddress"] = card.SenderAddress,
            ["avatar"] = new JsonObject
            {
                ["text"] = card.AvatarText,
                ["color"] = "identity-" + card.AvatarColor.ToString(CultureInfo.InvariantCulture),
            },
            ["snippet"] = card.Snippet,
            ["hasAttachments"] = card.HasAttachments,
            ["time"] = card.Time,
            ["fullTime"] = card.FullTime,
            ["recipients"] = card.Recipients,
            ["details"] = new JsonArray([.. card.Details.Select(row => (JsonNode)new JsonObject
            {
                ["label"] = row.Label,
                ["value"] = row.Value,
            })]),
            ["warnings"] = new JsonArray([.. card.Warnings.Select(warning => (JsonNode)new JsonObject
            {
                ["kind"] = CardWarningKinds[(int)warning.Kind],
                ["text"] = warning.Text,
            })]),
            ["notices"] = new JsonArray([.. card.Notices.Select(Notice)]),
            ["invite"] = Invite(card.Invite),
            ["attachments"] = new JsonArray([.. card.Attachments.Select(Attachment)]),
            ["actions"] = new JsonArray([.. card.Actions.Select(action => (JsonNode)new JsonObject
            {
                ["id"] = CardActionNames[(int)action.Action],
                ["unavailableReason"] = action.UnavailableReason,
            })]),
            ["body"] = Body(card.Body),
        };
    }

    private static JsonNode Notice(ReadingNotice notice) => new JsonObject
    {
        ["kind"] = NoticeKind(notice.Kind),
        ["text"] = notice.Text,
        ["details"] = new JsonArray([.. notice.Details.Select(detail => (JsonNode)JsonValue.Create(detail))]),
        ["actions"] = new JsonArray([.. notice.Actions.Select(action => (JsonNode)new JsonObject
        {
            ["id"] = action.Id,
            ["label"] = action.Label,
        })]),
    };

    private static JsonObject? Invite(ReadingInvite? invite) => invite is null ? null : new JsonObject
    {
        ["method"] = InviteMethods[(int)invite.Method],
        ["methodText"] = invite.MethodText,
        ["title"] = invite.Title,
        ["cancelled"] = invite.Cancelled,
        ["label"] = invite.Label,
        ["rows"] = new JsonArray([.. invite.Rows.Select(row => (JsonNode)new JsonObject
        {
            ["kind"] = InviteRowKinds[(int)row.Kind],
            ["label"] = row.Label,
            ["value"] = row.Value,
            ["link"] = row.IsLink,
        })]),
        ["notes"] = new JsonArray([.. invite.Notes.Select(note => (JsonNode)JsonValue.Create(note))]),
        ["answersLabel"] = invite.AnswersLabel,
        ["answers"] = new JsonArray([.. invite.Answers.Select(answer => (JsonNode)new JsonObject
        {
            ["id"] = InviteAnswerIds[(int)answer.Answer],
            ["label"] = answer.Label,
            ["selected"] = answer.Selected,
        })]),
        ["busy"] = invite.Busy,
        ["newer"] = invite.Newer is { } newer ? new JsonObject { ["text"] = newer.Text, ["actionLabel"] = newer.ActionLabel } : null,
        ["exportLabel"] = invite.ExportLabel,
        ["calendar"] = InviteCalendar(invite.Calendar),
        ["commands"] = new JsonArray([.. invite.Commands.Select(command => (JsonNode)new JsonObject
        {
            ["id"] = InviteActionNames[(int)command.Action],
            ["label"] = command.Label,
        })]),
    };

    private static JsonObject? InviteCalendar(ReadingInviteCalendar? calendar) => calendar is null ? null : new JsonObject
    {
        ["copy"] = calendar.Copy is { } copy
            ? new JsonObject { ["text"] = copy.Text, ["status"] = copy.Status, ["outdated"] = copy.Outdated, ["actionLabel"] = copy.ActionLabel }
            : null,
        ["conflicts"] = calendar.Conflicts is { } conflicts
            ? new JsonObject
            {
                ["text"] = conflicts.Text,
                ["items"] = new JsonArray([.. conflicts.Items.Select(item => (JsonNode)new JsonObject { ["title"] = item.Title, ["time"] = item.Time })]),
            }
            : null,
        ["add"] = calendar.Add is { } add
            ? new JsonObject
            {
                ["label"] = add.Label,
                ["checked"] = add.Checked,
                ["calendarLabel"] = add.CalendarLabel,
                ["calendars"] = new JsonArray([.. add.Calendars.Select(item => (JsonNode)new JsonObject
                {
                    ["id"] = item.Id,
                    ["name"] = item.Name,
                    ["selected"] = item.Selected,
                })]),
            }
            : null,
    };

    private static JsonNode Attachment(ReadingAttachment attachment) => new JsonObject
    {
        ["id"] = attachment.Section,
        ["name"] = attachment.Name,
        ["size"] = attachment.SizeText,
        ["state"] = AttachmentStates[(int)attachment.State],
        ["progress"] = attachment.Progress is { } percent ? JsonValue.Create(percent) : null,
        ["icon"] = attachment.Icon,
    };

    private static JsonObject? Body(ReadingBody body) => body.Kind switch
    {
        ReadingBodyKind.None => null,
        ReadingBodyKind.Loading => new JsonObject { ["kind"] = "loading", ["text"] = body.Text },
        ReadingBodyKind.Message => new JsonObject { ["kind"] = "message", ["text"] = body.Text },
        _ => new JsonObject
        {
            ["kind"] = "frame",
            ["frameContent"] = body.FrameContent,
            ["frameCsp"] = body.FrameCsp,
            ["hasQuote"] = body.HasQuote,
            ["quoteCollapsed"] = body.QuoteCollapsed,
            ["colorMode"] = ColorModes[(int)body.Colors],
        },
    };

    private static string NoticeKind(ReadingNoticeKind kind) => NoticeKinds[(int)kind];

    private static JsonObject Require(JsonObject? fields, string type) =>
        fields ?? throw new ReaderProtocolException($"'{type}' needs fields.");

    private static void ValidateInit(JsonObject fields)
    {
        Keys(fields, ReaderHostMessages.Init, ["strings", "language", "reducedMotion"]);
        JsonObject strings = Object(fields, "strings");
        Keys(strings, "strings", PageStringKeys);
        foreach (string key in PageStringKeys)
        {
            Text(strings, key, ReaderLimits.Text);
        }

        string language = Text(fields, "language", ReaderLimits.Language);
        if (language.Length == 0)
        {
            throw new ReaderProtocolException("The interface language must not be empty.");
        }

        Bool(fields, "reducedMotion");
    }

    private static void ValidateShowThread(JsonObject fields)
    {
        Keys(fields, ReaderHostMessages.ShowThread, ["threadId", "hidden", "items"]);
        Identifier(fields, "threadId");
        if (!fields.ContainsKey("hidden"))
        {
            throw new ReaderProtocolException("'showThread' must have 'hidden'.");
        }

        if (fields["hidden"] is { } hidden)
        {
            JsonObject notice = hidden as JsonObject ?? throw new ReaderProtocolException("'hidden' must be an object or null.");
            Keys(notice, "hidden", ["text"]);
            NonEmpty(notice, "text", ReaderLimits.Text);
        }

        JsonArray items = Array(fields, "items", ReaderLimits.Items);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? item in items)
        {
            JsonObject entry = item as JsonObject ?? throw new ReaderProtocolException("Every thread item must be an object.");
            string kind = Text(entry, "kind", 16);
            if (kind == "group")
            {
                Keys(entry, "group", ["kind", "groupId", "label"]);
                Identifier(entry, "groupId");
                NonEmpty(entry, "label", ReaderLimits.Text);
                Unique(seen, "group:" + Text(entry, "groupId", 64));
            }
            else if (kind == "card")
            {
                Keys(entry, "card", ["kind", "messageId", .. CardFields]);
                Identifier(entry, "messageId");
                ValidateCardFields(entry, requireAll: true);
                Unique(seen, "card:" + Text(entry, "messageId", 64));
            }
            else
            {
                throw new ReaderProtocolException("A thread item is neither a card nor a group.");
            }
        }
    }

    private static void ValidateUpdateCard(JsonObject fields)
    {
        Keys(fields, ReaderHostMessages.UpdateCard, ["messageId", .. CardFields]);
        Identifier(fields, "messageId");
        if (fields.Count == 1)
        {
            throw new ReaderProtocolException("'updateCard' must change at least one field.");
        }

        ValidateCardFields(fields, requireAll: false);
    }

    private static void ValidateCardFields(JsonObject card, bool requireAll)
    {
        foreach (string field in CardFields)
        {
            if (!card.ContainsKey(field))
            {
                if (requireAll)
                {
                    throw new ReaderProtocolException($"A card must have '{field}'.");
                }

                continue;
            }

            switch (field)
            {
                case "expanded" or "collapsible" or "draft" or "hasAttachments":
                    Bool(card, field);
                    break;
                case "sender":
                    NonEmpty(card, field, ReaderLimits.Text);
                    break;
                case "senderAddress" or "snippet" or "recipients":
                    Text(card, field, ReaderLimits.Text);
                    break;
                case "time" or "fullTime":
                    Text(card, field, ReaderLimits.ShortText);
                    break;
                case "avatar":
                    ValidateAvatar(Object(card, field));
                    break;
                case "details":
                    ValidateDetails(Array(card, field, ReaderLimits.DetailRows));
                    break;
                case "warnings":
                    ValidateWarnings(Array(card, field, ReaderLimits.CardWarnings));
                    break;
                case "notices":
                    ValidateNotices(Array(card, field, ReaderLimits.Notices));
                    break;
                case "attachments":
                    ValidateAttachments(Array(card, field, ReaderLimits.Attachments));
                    break;
                case "conflict":
                    if (card[field] is not null)
                    {
                        NonEmpty(card, field, ReaderLimits.Text);
                    }

                    break;
                case "actions":
                    ValidateCardActions(Array(card, field, ReaderLimits.CardActions));
                    break;
                case "invite":
                    ValidateInvite(card[field]);
                    break;
                default:
                    ValidateBody(card["body"]);
                    break;
            }
        }
    }

    private static void ValidateAvatar(JsonObject avatar)
    {
        Keys(avatar, "avatar", ["text", "color"]);
        Text(avatar, "text", ReaderLimits.AvatarText);
        string color = Text(avatar, "color", ReaderLimits.ShortText);
        if (!color.StartsWith("identity-", StringComparison.Ordinal)
            || !int.TryParse(color.AsSpan(9), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            || index is < 1 or > 8)
        {
            throw new ReaderProtocolException("The avatar colour must be identity-1 to identity-8.");
        }
    }

    private static void ValidateDetails(JsonArray rows)
    {
        foreach (JsonNode? node in rows)
        {
            JsonObject row = node as JsonObject ?? throw new ReaderProtocolException("Every detail row must be an object.");
            Keys(row, "detail", ["label", "value"]);
            Text(row, "label", ReaderLimits.ShortText);
            Text(row, "value", ReaderLimits.DetailValue);
        }
    }

    private static void ValidateWarnings(JsonArray warnings)
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in warnings)
        {
            JsonObject warning = node as JsonObject ?? throw new ReaderProtocolException("Every warning must be an object.");
            Keys(warning, "warning", ["kind", "text"]);
            Unique(kinds, OneOf(warning, "kind", CardWarningKinds));
            NonEmpty(warning, "text", ReaderLimits.Text);
        }
    }

    private static void ValidateNotices(JsonArray notices)
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in notices)
        {
            JsonObject notice = node as JsonObject ?? throw new ReaderProtocolException("Every notice must be an object.");
            Keys(notice, "notice", ["kind", "text", "details", "actions"]);
            Unique(kinds, OneOf(notice, "kind", NoticeKinds));
            NonEmpty(notice, "text", ReaderLimits.Text);
            foreach (JsonNode? detail in Array(notice, "details", ReaderLimits.NoticeDetails))
            {
                if (detail is not JsonValue value || !value.TryGetValue(out string? _))
                {
                    throw new ReaderProtocolException("A notice detail must be text.");
                }
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonNode? node2 in Array(notice, "actions", ReaderLimits.NoticeActions))
            {
                JsonObject action = node2 as JsonObject ?? throw new ReaderProtocolException("Every notice action must be an object.");
                Keys(action, "action", ["id", "label"]);
                Identifier(action, "id");
                NonEmpty(action, "label", ReaderLimits.ShortText);
                Unique(ids, (string)action["id"]!);
            }
        }
    }

    private static void ValidateAttachments(JsonArray attachments)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in attachments)
        {
            JsonObject attachment = node as JsonObject ?? throw new ReaderProtocolException("Every attachment must be an object.");
            Keys(attachment, "attachment", ["id", "name", "size", "state", "progress", "icon"]);
            Identifier(attachment, "id");
            Unique(ids, (string)attachment["id"]!);
            NonEmpty(attachment, "name", ReaderLimits.Text);
            Text(attachment, "size", ReaderLimits.ShortText);
            OneOf(attachment, "state", AttachmentStates);
            OneOf(attachment, "icon", AttachmentIconNames);
            if (!attachment.ContainsKey("progress"))
            {
                throw new ReaderProtocolException("An attachment must have 'progress'.");
            }

            if (attachment["progress"] is { } progress)
            {
                if (progress is not JsonValue value || !value.TryGetValue(out double percent) || double.IsNaN(percent) || percent is < 0 or > 100)
                {
                    throw new ReaderProtocolException("The download progress must be null or 0 to 100.");
                }
            }
        }
    }

    private static void ValidateCardActions(JsonArray actions)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in actions)
        {
            JsonObject action = node as JsonObject ?? throw new ReaderProtocolException("Every card action must be an object.");
            Keys(action, "card action", ["id", "unavailableReason"]);
            Unique(ids, OneOf(action, "id", CardActionNames));
            if (!action.ContainsKey("unavailableReason"))
            {
                throw new ReaderProtocolException("A card action must have 'unavailableReason'.");
            }

            if (action["unavailableReason"] is not null)
            {
                NonEmpty(action, "unavailableReason", ReaderLimits.Text);
            }
        }
    }

    /// <summary>邀請卡片是物件或 null；資料列的種類與回覆按鈕的識別各自不重複。</summary>
    private static void ValidateInvite(JsonNode? node)
    {
        if (node is null)
        {
            return;
        }

        JsonObject invite = node as JsonObject ?? throw new ReaderProtocolException("The invite must be an object or null.");
        Keys(invite, "invite", ["method", "methodText", "title", "cancelled", "label", "rows", "notes", "answersLabel", "answers", "busy", "newer", "exportLabel", "calendar", "commands"]);
        OneOf(invite, "method", InviteMethods);
        NonEmpty(invite, "methodText", ReaderLimits.ShortText);
        NonEmpty(invite, "title", ReaderLimits.Text);
        Bool(invite, "cancelled");
        NonEmpty(invite, "label", ReaderLimits.ShortText);
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? item in Array(invite, "rows", ReaderLimits.InviteRows))
        {
            JsonObject row = item as JsonObject ?? throw new ReaderProtocolException("Every invite row must be an object.");
            Keys(row, "invite row", ["kind", "label", "value", "link"]);
            Unique(kinds, OneOf(row, "kind", InviteRowKinds));
            NonEmpty(row, "label", ReaderLimits.ShortText);
            NonEmpty(row, "value", ReaderLimits.Text);
            Bool(row, "link");
        }

        foreach (JsonNode? note in Array(invite, "notes", ReaderLimits.InviteNotes))
        {
            if (note is not JsonValue value || !value.TryGetValue(out string? text) || text.Length > ReaderLimits.Text || text.Trim().Length == 0)
            {
                throw new ReaderProtocolException($"Every invite note must be text of 1 to {ReaderLimits.Text} characters that is not blank.");
            }
        }

        NonEmpty(invite, "answersLabel", ReaderLimits.ShortText);
        var answers = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? item in Array(invite, "answers", ReaderLimits.InviteAnswers))
        {
            JsonObject answer = item as JsonObject ?? throw new ReaderProtocolException("Every invite answer must be an object.");
            Keys(answer, "invite answer", ["id", "label", "selected"]);
            Unique(answers, OneOf(answer, "id", InviteAnswerIds));
            NonEmpty(answer, "label", ReaderLimits.ShortText);
            Bool(answer, "selected");
        }

        Bool(invite, "busy");
        if (!invite.ContainsKey("newer"))
        {
            throw new ReaderProtocolException("An invite must have 'newer'.");
        }

        if (invite["newer"] is { } newerNode)
        {
            JsonObject newer = newerNode as JsonObject ?? throw new ReaderProtocolException("'newer' must be an object or null.");
            Keys(newer, "newer", ["text", "actionLabel"]);
            NonEmpty(newer, "text", ReaderLimits.Text);
            if (!newer.ContainsKey("actionLabel"))
            {
                throw new ReaderProtocolException("'newer' must have 'actionLabel'.");
            }

            if (newer["actionLabel"] is not null)
            {
                NonEmpty(newer, "actionLabel", ReaderLimits.ShortText);
            }
        }

        NonEmpty(invite, "exportLabel", ReaderLimits.ShortText);
        ValidateInviteCalendar(invite);
        var commands = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? item in Array(invite, "commands", ReaderLimits.InviteCommands))
        {
            JsonObject command = item as JsonObject ?? throw new ReaderProtocolException("Every invite command must be an object.");
            Keys(command, "invite command", ["id", "label"]);
            Unique(commands, OneOf(command, "id", InviteCommandIds));
            NonEmpty(command, "label", ReaderLimits.ShortText);
        }
    }

    /// <summary>
    /// 邀請卡片的行事曆區塊是物件或 null；三個部分各自是物件或 null。衝突至少列出一個；可以選擇的行事曆至少一個、識別不重複，
    /// 而且恰好一個是選擇中的。
    /// </summary>
    private static void ValidateInviteCalendar(JsonObject invite)
    {
        if (!invite.ContainsKey("calendar"))
        {
            throw new ReaderProtocolException("An invite must have 'calendar'.");
        }

        if (invite["calendar"] is not { } node)
        {
            return;
        }

        JsonObject calendar = node as JsonObject ?? throw new ReaderProtocolException("'calendar' must be an object or null.");
        Keys(calendar, "calendar", ["copy", "conflicts", "add"]);
        foreach (string part in new[] { "copy", "conflicts", "add" })
        {
            if (!calendar.ContainsKey(part))
            {
                throw new ReaderProtocolException($"'calendar' must have '{part}'.");
            }

            if (calendar[part] is not null and not JsonObject)
            {
                throw new ReaderProtocolException($"'{part}' must be an object or null.");
            }
        }

        if (calendar["copy"] is JsonObject copy)
        {
            Keys(copy, "copy", ["text", "status", "outdated", "actionLabel"]);
            NonEmpty(copy, "text", ReaderLimits.Text);
            OptionalText(copy, "status", ReaderLimits.ShortText);
            OptionalText(copy, "outdated", ReaderLimits.Text);
            OptionalText(copy, "actionLabel", ReaderLimits.ShortText);
        }

        if (calendar["conflicts"] is JsonObject conflicts)
        {
            Keys(conflicts, "conflicts", ["text", "items"]);
            NonEmpty(conflicts, "text", ReaderLimits.Text);
            JsonArray items = Array(conflicts, "items", ReaderLimits.InviteConflicts);
            if (items.Count == 0)
            {
                throw new ReaderProtocolException("'items' must not be empty.");
            }

            foreach (JsonNode? item in items)
            {
                JsonObject conflict = item as JsonObject ?? throw new ReaderProtocolException("Every conflict must be an object.");
                Keys(conflict, "conflict", ["title", "time"]);
                NonEmpty(conflict, "title", ReaderLimits.Text);
                NonEmpty(conflict, "time", ReaderLimits.ShortText);
            }
        }

        if (calendar["add"] is JsonObject add)
        {
            Keys(add, "add", ["label", "checked", "calendarLabel", "calendars"]);
            NonEmpty(add, "label", ReaderLimits.ShortText);
            Bool(add, "checked");
            NonEmpty(add, "calendarLabel", ReaderLimits.ShortText);
            JsonArray calendars = Array(add, "calendars", ReaderLimits.InviteCalendars);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int selected = 0;
            foreach (JsonNode? item in calendars)
            {
                JsonObject choice = item as JsonObject ?? throw new ReaderProtocolException("Every calendar choice must be an object.");
                Keys(choice, "calendar choice", ["id", "name", "selected"]);
                Identifier(choice, "id");
                Unique(ids, (string)choice["id"]!);
                NonEmpty(choice, "name", ReaderLimits.Text);
                Bool(choice, "selected");
                selected += (bool)choice["selected"]! ? 1 : 0;
            }

            if (selected != 1)
            {
                throw new ReaderProtocolException("Exactly one calendar choice must be selected.");
            }
        }
    }

    /// <summary>欄位必須存在，值是 null 或不是空白的文字。</summary>
    private static void OptionalText(JsonObject value, string key, int max)
    {
        if (!value.ContainsKey(key))
        {
            throw new ReaderProtocolException($"'{key}' must be present.");
        }

        if (value[key] is not null)
        {
            NonEmpty(value, key, max);
        }
    }

    private static void ValidateBody(JsonNode? body)
    {
        if (body is null)
        {
            return;
        }

        JsonObject content = body as JsonObject ?? throw new ReaderProtocolException("The body must be an object or null.");
        switch (Text(content, "kind", 16))
        {
            case "loading":
                Keys(content, "body", ["kind", "text"]);
                if (!content.ContainsKey("text"))
                {
                    throw new ReaderProtocolException("A loading body must have 'text'.");
                }

                if (content["text"] is not null)
                {
                    NonEmpty(content, "text", ReaderLimits.Text);
                }

                break;
            case "message":
                Keys(content, "body", ["kind", "text"]);
                NonEmpty(content, "text", ReaderLimits.Text);
                break;
            case "frame":
                Keys(content, "body", ["kind", "frameContent", "frameCsp", "hasQuote", "quoteCollapsed", "colorMode"]);
                Text(content, "frameContent", ReaderLimits.FrameContent);
                NonEmpty(content, "frameCsp", ReaderLimits.FrameCsp);
                Bool(content, "hasQuote");
                Bool(content, "quoteCollapsed");
                OneOf(content, "colorMode", ColorModes);
                break;
            default:
                throw new ReaderProtocolException("The body kind must be loading, message or frame.");
        }
    }

    private static void ValidateFind(JsonObject fields)
    {
        Keys(fields, ReaderHostMessages.Find, ["generation", "values", "showCurrent"]);
        if (fields["generation"] is not JsonValue generation || !generation.TryGetValue(out long value) || value < 0 || value > MaxSafeInteger)
        {
            throw new ReaderProtocolException("'generation' must be a non-negative integer.");
        }

        JsonArray values = Array(fields, "values", ReaderLimits.FindValues);
        if (values.Count == 0)
        {
            throw new ReaderProtocolException("'values' must have at least one entry.");
        }

        foreach (JsonNode? entry in values)
        {
            if (entry is not JsonValue node || !node.TryGetValue(out string? text) || text.Length > ReaderLimits.FindValue || text.Trim().Length == 0)
            {
                throw new ReaderProtocolException($"Every find value must be text of 1 to {ReaderLimits.FindValue} characters that is not blank.");
            }
        }

        Bool(fields, "showCurrent");
    }

    private static void Keys(JsonObject value, string what, IReadOnlyList<string> allowed)
    {
        foreach (KeyValuePair<string, JsonNode?> field in value)
        {
            if (!allowed.Contains(field.Key, StringComparer.Ordinal))
            {
                throw new ReaderProtocolException($"'{what}' must not have '{field.Key}'.");
            }
        }
    }

    private static JsonObject Object(JsonObject value, string key) =>
        value[key] as JsonObject ?? throw new ReaderProtocolException($"'{key}' must be an object.");

    private static JsonArray Array(JsonObject value, string key, int max)
    {
        JsonArray array = value[key] as JsonArray ?? throw new ReaderProtocolException($"'{key}' must be an array.");
        return array.Count <= max ? array : throw new ReaderProtocolException($"'{key}' must have at most {max} entries.");
    }

    private static string Text(JsonObject value, string key, int max)
    {
        if (value[key] is not JsonValue node || !node.TryGetValue(out string? text))
        {
            throw new ReaderProtocolException($"'{key}' must be text.");
        }

        return text.Length <= max ? text : throw new ReaderProtocolException($"'{key}' must be at most {max} characters.");
    }

    private static string NonEmpty(JsonObject value, string key, int max)
    {
        string text = Text(value, key, max);
        return text.Trim().Length > 0 ? text : throw new ReaderProtocolException($"'{key}' must not be empty.");
    }

    private static void Bool(JsonObject value, string key)
    {
        if (value[key] is not JsonValue node || !node.TryGetValue(out bool _))
        {
            throw new ReaderProtocolException($"'{key}' must be true or false.");
        }
    }

    private static string OneOf(JsonObject value, string key, IReadOnlyList<string> allowed)
    {
        string text = Text(value, key, ReaderLimits.ShortText);
        return allowed.Contains(text, StringComparer.Ordinal)
            ? text
            : throw new ReaderProtocolException($"'{key}' must be one of {string.Join(", ", allowed)}.");
    }

    private static void Identifier(JsonObject value, string key)
    {
        if (!IsIdentifier(Text(value, key, 64)))
        {
            throw new ReaderProtocolException($"'{key}' must be an identifier.");
        }
    }

    private static void Unique(HashSet<string> seen, string key)
    {
        if (!seen.Add(key))
        {
            throw new ReaderProtocolException($"'{key}' appears more than once.");
        }
    }
}
