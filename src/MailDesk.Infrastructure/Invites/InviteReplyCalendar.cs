using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.ICalendar;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Invites;

/// <summary>
/// 由邀請的行事曆檔組成 iTIP 的 <c>REPLY</c>：方法是 <c>REPLY</c>、產品識別是 MailDesk 自己的；
/// 代表事件的 <c>UID</c> 的每個事件（整個系列與個別的發生）只留下我自己的一位與會者與答案，
/// <c>UID</c>、<c>SEQUENCE</c>、<c>ORGANIZER</c>、時間與 <c>RECURRENCE-ID</c> 沿用，<c>DTSTAMP</c> 是現在。
/// </summary>
/// <remarks>
/// 主辦人不需要的內容不寄回：描述（含 HTML 版本）、附件與提醒；其他元件（待辦、日誌、空閒時段）與其他 <c>UID</c> 的事件也移除。
/// 事件使用的 <c>VTIMEZONE</c> 保留，所以時間的意義不變。
/// </remarks>
public static class InviteReplyCalendar
{
    /// <summary>回覆的產品識別。</summary>
    public const string ProductId = "-//MailDesk//MailDesk//EN";

    /// <summary>組成回覆的行事曆檔。</summary>
    /// <param name="original">邀請的行事曆檔。</param>
    /// <param name="me">回覆的與會者：寄件身分的名稱與位址。</param>
    /// <param name="answer">答案。</param>
    /// <param name="now">回覆的時間（<c>DTSTAMP</c>）。</param>
    /// <returns>CRLF 換行的行事曆檔；邀請無法解析或沒有事件時為 <see langword="null"/>。</returns>
    public static string? Build(string original, EmailAddress me, InviteAnswer answer, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(me);
        if (original.Length == 0 || original.Length > CalendarInviteParser.MaxLength || !CalendarInviteParser.HasUid(original))
        {
            return null;
        }

        try
        {
            // 同一行的多個日期在載入時逐一比對是否重複（數量的平方），先拆成每行一個值；同名的屬性可以重複，回覆中仍是同樣的日期
            if (IcalCalendar.Load(IcalText.SingleValuedDates(original)) is not { } calendar)
            {
                return null;
            }

            // 與邀請卡片取同一組事件：沒有 UID 的事件不帶著程式庫填入的亂數 UID 被當成代表的事件
            IcalText.RemoveInventedEventUids(calendar, original);
            return Reply(calendar, me, answer, now);
        }
        catch (Exception exception) when (CalendarInviteParser.IsParseFailure(exception))
        {
            return null;
        }
    }

    private static string? Reply(IcalCalendar calendar, EmailAddress me, InviteAnswer answer, DateTimeOffset now)
    {
        (string? uid, List<CalendarEvent> events) = CalendarInviteParser.EventsOf(calendar);
        if (uid is null)
        {
            return null;
        }

        calendar.Method = "REPLY";
        calendar.ProductId = ProductId;
        foreach (ICalendarObject child in calendar.Children.ToList())
        {
            if (child is not VTimeZone && !(child is CalendarEvent item && events.Contains(item)))
            {
                calendar.Children.Remove(child);
            }
        }

        var stamp = new CalDateTime(now.UtcDateTime, "UTC", hasTime: true);
        foreach (CalendarEvent item in events)
        {
            Attendee? existing = item.Attendees.FirstOrDefault(attendee =>
                AddressEquivalence.AreEquivalent(CalendarInviteParser.AddressOf(attendee.Value), me.Address));
            var mine = new Attendee("mailto:" + me.Address)
            {
                CommonName = existing?.CommonName ?? (string.IsNullOrWhiteSpace(me.DisplayName) ? null : me.DisplayName.Trim()),
                ParticipationStatus = Status(answer),
            };
            if (existing?.Role is { Length: > 0 } role)
            {
                mine.Role = role;
            }

            foreach (Attendee attendee in item.Attendees.ToList())
            {
                item.Attendees.Remove(attendee);
            }

            item.Attendees.Add(mine);
            item.DtStamp = stamp;
            item.Properties.Remove("DESCRIPTION");
            item.Properties.Remove("X-ALT-DESC");
            item.Properties.Remove("ATTACH");
            item.Alarms.Clear();
        }

        string text = new CalendarSerializer().SerializeToString(calendar) ?? string.Empty;
        return text.Length > 0 ? text : null;
    }

    private static string Status(InviteAnswer answer) => answer switch
    {
        InviteAnswer.Accepted => "ACCEPTED",
        InviteAnswer.Tentative => "TENTATIVE",
        _ => "DECLINED",
    };
}
