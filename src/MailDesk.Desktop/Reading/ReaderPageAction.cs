using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Nodes;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Reading;

namespace MailDesk.Desktop.Reading;

/// <summary>閱讀頁送來的一個使用者動作，欄位的值都已驗證。</summary>
/// <param name="Type">訊息型別（<see cref="ReaderPageMessages"/>）。</param>
public sealed record ReaderPageAction(string Type)
{
    /// <summary>動作作用的郵件。</summary>
    public MessageId Message { get; init; }

    /// <summary>討論串的識別（<c>expandGroup</c>、<c>showHidden</c>）。</summary>
    public string ThreadId { get; init; } = string.Empty;

    /// <summary>摺疊群組的識別（<c>expandGroup</c>）。</summary>
    public string GroupId { get; init; } = string.Empty;

    /// <summary>展開與否（<c>toggleCard</c>）、詳細標頭是否展開（<c>detailsToggled</c>），或末端引文是否展開（<c>quoteToggled</c>）。</summary>
    public bool Expanded { get; init; }

    /// <summary>通知的種類（<c>noticeAction</c>）。</summary>
    public ReadingNoticeKind NoticeKind { get; init; }

    /// <summary>通知的動作識別（<c>noticeAction</c>）。</summary>
    public string NoticeAction { get; init; } = string.Empty;

    /// <summary>附件的部分編號（<c>attachmentAction</c>）。</summary>
    public string AttachmentId { get; init; } = string.Empty;

    /// <summary>附件的動作（<c>attachmentAction</c>）。</summary>
    public ReadingAttachmentAction AttachmentAction { get; init; }

    /// <summary>有焦點的郵件（<c>cardFocused</c>）；焦點離開所有卡片時為 <see langword="null"/>。</summary>
    public MessageId? FocusedMessage { get; init; }

    /// <summary>卡片的動作（<c>cardAction</c>），作用在 <see cref="Message"/>。</summary>
    public ReadingCardAction CardAction { get; init; }

    /// <summary>信內尋找的結果（<c>findResult</c>）。</summary>
    public ReadingFindResult? FindResult { get; init; }

    /// <summary>邀請卡片的動作（<c>inviteAction</c>），作用在 <see cref="Message"/>。</summary>
    public ReadingInviteAction InviteAction { get; init; }

    /// <summary>邀請卡片上列出的第幾個時間衝突（<c>inviteConflict</c>，從 0 起算）。</summary>
    public int ConflictIndex { get; init; }

    /// <summary>「同時加入行事曆」勾選中（<c>inviteCalendar</c>）。</summary>
    public bool AddToCalendar { get; init; }

    /// <summary>選擇的行事曆（<c>inviteCalendar</c>）。</summary>
    public CalendarId Calendar { get; init; }
}

/// <summary>讀取閱讀頁送來的訊息：外框已由橋接驗證，這裡驗證每個欄位的值。</summary>
public static class ReaderPageActions
{
    private static readonly string[] NoticeKinds = ["suspicious", "remoteContent", "truncated", "bodyUnavailable", "dataProblem", "converted"];

    private static readonly string[] AttachmentActions = ["open", "save", "cancel", "preview"];

    /// <summary>讀取一則頁面訊息；欄位不合規時傳回 <see langword="false"/>（呼叫端記錄並忽略）。</summary>
    public static bool TryRead(ReaderMessage message, [NotNullWhen(true)] out ReaderPageAction? action)
    {
        ArgumentNullException.ThrowIfNull(message);
        action = null;
        JsonObject fields = message.Fields;
        switch (message.Type)
        {
            case ReaderPageMessages.ToggleCard:
                if (Message(fields, out MessageId toggled) && Flag(fields, "expanded", out bool expanded))
                {
                    action = new ReaderPageAction(message.Type) { Message = toggled, Expanded = expanded };
                }

                break;

            case ReaderPageMessages.ExpandGroup:
                if (Identifier(fields, "threadId", out string? thread) && Identifier(fields, "groupId", out string? group))
                {
                    action = new ReaderPageAction(message.Type) { ThreadId = thread, GroupId = group };
                }

                break;

            case ReaderPageMessages.ShowHidden:
                if (Identifier(fields, "threadId", out string? shown))
                {
                    action = new ReaderPageAction(message.Type) { ThreadId = shown };
                }

                break;

            case ReaderPageMessages.NoticeAction:
                if (Message(fields, out MessageId noticed)
                    && OneOf(fields, "kind", NoticeKinds, out int kind)
                    && Identifier(fields, "action", out string? chosen))
                {
                    action = new ReaderPageAction(message.Type)
                    {
                        Message = noticed,
                        NoticeKind = (ReadingNoticeKind)kind,
                        NoticeAction = chosen,
                    };
                }

                break;

            case ReaderPageMessages.AttachmentAction:
                if (Message(fields, out MessageId attached)
                    && Identifier(fields, "attachmentId", out string? attachment)
                    && OneOf(fields, "action", AttachmentActions, out int which))
                {
                    action = new ReaderPageAction(message.Type)
                    {
                        Message = attached,
                        AttachmentId = attachment,
                        AttachmentAction = (ReadingAttachmentAction)which,
                    };
                }

                break;

            case ReaderPageMessages.SaveAllAttachments:
                if (Message(fields, out MessageId saved))
                {
                    action = new ReaderPageAction(message.Type) { Message = saved };
                }

                break;

            case ReaderPageMessages.DetailsToggled:
                if (Message(fields, out MessageId detailed) && Flag(fields, "open", out bool open))
                {
                    action = new ReaderPageAction(message.Type) { Message = detailed, Expanded = open };
                }

                break;

            case ReaderPageMessages.QuoteToggled:
                if (Message(fields, out MessageId quoted) && Flag(fields, "expanded", out bool quoteExpanded))
                {
                    action = new ReaderPageAction(message.Type) { Message = quoted, Expanded = quoteExpanded };
                }

                break;

            case ReaderPageMessages.CardFocused:
                if (fields["messageId"] is null && fields.ContainsKey("messageId"))
                {
                    action = new ReaderPageAction(message.Type) { FocusedMessage = null };
                }
                else if (Message(fields, out MessageId focused))
                {
                    action = new ReaderPageAction(message.Type) { Message = focused, FocusedMessage = focused };
                }

                break;

            case ReaderPageMessages.CardAction:
                if (Message(fields, out MessageId acted)
                    && fields["action"] is JsonValue chosenAction
                    && chosenAction.TryGetValue(out string? actionName)
                    && ReaderProtocol.TryReadCardAction(actionName, out ReadingCardAction cardAction))
                {
                    action = new ReaderPageAction(message.Type) { Message = acted, CardAction = cardAction };
                }

                break;

            case ReaderPageMessages.FindResult:
                if (ReadFindResult(fields) is { } result)
                {
                    action = new ReaderPageAction(message.Type) { FindResult = result };
                }

                break;

            case ReaderPageMessages.InviteAction:
                if (Message(fields, out MessageId invited)
                    && fields["action"] is JsonValue inviteValue
                    && inviteValue.TryGetValue(out string? inviteName)
                    && ReaderProtocol.TryReadInviteAction(inviteName, out ReadingInviteAction inviteAction))
                {
                    action = new ReaderPageAction(message.Type) { Message = invited, InviteAction = inviteAction };
                }

                break;

            case ReaderPageMessages.InviteConflict:
                if (Message(fields, out MessageId conflicted)
                    && fields["index"] is JsonValue indexValue
                    && indexValue.TryGetValue(out int index)
                    && index >= 0 && index < ReaderLimits.InviteConflicts)
                {
                    action = new ReaderPageAction(message.Type) { Message = conflicted, ConflictIndex = index };
                }

                break;

            case ReaderPageMessages.InviteCalendar:
                if (Message(fields, out MessageId calendarMessage)
                    && Flag(fields, "add", out bool add)
                    && Identifier(fields, "calendarId", out string? calendarText)
                    && long.TryParse(calendarText, NumberStyles.None, CultureInfo.InvariantCulture, out long calendar))
                {
                    action = new ReaderPageAction(message.Type) { Message = calendarMessage, AddToCalendar = add, Calendar = new CalendarId(calendar) };
                }

                break;

            default:
                // rejected 由呼叫端記錄；其他型別不會通過橋接的登記
                break;
        }

        return action is not null;
    }

    /// <summary>查詢世代不是負數；總數在 0 到上限之間；目前的位置是 null 或 1 到總數之間。</summary>
    private static ReadingFindResult? ReadFindResult(JsonObject fields)
    {
        if (fields["generation"] is not JsonValue generationValue || !generationValue.TryGetValue(out long generation) || generation < 0
            || fields["total"] is not JsonValue totalValue || !totalValue.TryGetValue(out int total) || total < 0 || total > ReaderLimits.FindMatches
            || !Flag(fields, "limitReached", out bool limitReached)
            || !fields.ContainsKey("current"))
        {
            return null;
        }

        int? current = null;
        if (fields["current"] is { } currentNode)
        {
            if (currentNode is not JsonValue currentValue || !currentValue.TryGetValue(out int position) || position < 1 || position > total)
            {
                return null;
            }

            current = position;
        }

        return new ReadingFindResult(generation, total, current, limitReached);
    }

    private static bool Message(JsonObject fields, out MessageId message)
    {
        message = default;
        if (!Identifier(fields, "messageId", out string? text)
            || !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value))
        {
            return false;
        }

        message = new MessageId(value);
        return true;
    }

    private static bool Identifier(JsonObject fields, string key, [NotNullWhen(true)] out string? value)
    {
        value = fields[key] is JsonValue node && node.TryGetValue(out string? text) && ReaderProtocol.IsIdentifier(text) ? text : null;
        return value is not null;
    }

    private static bool Flag(JsonObject fields, string key, out bool value)
    {
        if (fields[key] is JsonValue node && node.TryGetValue(out bool flag))
        {
            value = flag;
            return true;
        }

        value = false;
        return false;
    }

    private static bool OneOf(JsonObject fields, string key, string[] allowed, out int index)
    {
        index = fields[key] is JsonValue node && node.TryGetValue(out string? text) ? System.Array.IndexOf(allowed, text) : -1;
        return index >= 0;
    }
}
