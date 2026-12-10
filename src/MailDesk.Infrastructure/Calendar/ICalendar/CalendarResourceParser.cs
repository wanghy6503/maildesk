using System.Text;
using System.Text.RegularExpressions;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.Mime;
using NodaTime;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Calendar.ICalendar;

/// <summary>
/// 行事曆資源的解析：原文 → 依 <c>UID</c> 分組的正規化事件元件（系列與每個例外各一個）。
/// </summary>
/// <remarks>
/// 原文是不可信的輸入：超過上限的不讀取內容；格式錯誤、沒有 <c>UID</c> 或沒有可以使用的事件時傳回「無法解讀」，不擲出例外。
/// 沒有 <c>UID</c> 或沒有 <c>DTSTART</c> 的事件無法比對與放上行事曆，略過；沒有 <c>DTSTAMP</c> 的事件沒有時間戳記。
/// 重複規則不在這裡展開。
/// </remarks>
public static partial class CalendarResourceParser
{
    /// <summary>可以解析的原文的最大字元數。</summary>
    public const int MaxLength = CalendarInviteParser.MaxLength;

    /// <summary>描述的純文字的最大字元數。</summary>
    public const int MaxDescriptionLength = 64 * 1024;

    /// <summary>解析一個資源的原文。</summary>
    /// <param name="text">原文。</param>
    /// <param name="myAddresses">帳號的身分的位址，依身分的排序；以第一個出現在與會者裡的作為「我」。</param>
    public static CalendarParseResult Parse(string text, IReadOnlyList<string> myAddresses)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(myAddresses);
        if (text.Length > MaxLength)
        {
            return CalendarParseResult.TooLarge;
        }

        // Ical.Net 為沒有 UID 的事件自動產生一個；整份都沒有 UID 的資源無法比對與寫回
        if (text.Length == 0 || !CalendarInviteParser.HasUid(text))
        {
            return CalendarParseResult.Unreadable;
        }

        try
        {
            return IcalText.Load(text) is { } calendar ? Read(calendar, myAddresses) : CalendarParseResult.Unreadable;
        }
        catch (Exception exception) when (CalendarInviteParser.IsParseFailure(exception))
        {
            return CalendarParseResult.Unreadable;
        }
    }

    private static CalendarParseResult Read(IcalCalendar calendar, IReadOnlyList<string> myAddresses)
    {
        var zones = new CalendarTimeZoneResolver(calendar);
        Dictionary<string, List<CalendarEventComponent>> groups = new(StringComparer.Ordinal);
        List<string> order = [];
        foreach (CalendarEvent item in calendar.Events)
        {
            // 只有空白的 UID 與沒有 UID 一樣：邀請卡片選代表的事件時也略過它，兩邊才會取同一組
            if (string.IsNullOrWhiteSpace(item.Uid) || item.DtStart is null)
            {
                continue;
            }

            if (!groups.TryGetValue(item.Uid, out List<CalendarEventComponent>? components))
            {
                components = [];
                groups[item.Uid] = components;
                order.Add(item.Uid);
            }

            components.Add(Normalize(item, zones, myAddresses));
        }

        return order.Count == 0
            ? CalendarParseResult.Unreadable
            : CalendarParseResult.Readable([.. order.Select(uid => new CalendarEventGroup(uid, groups[uid]))]);
    }

    private static CalendarEventComponent Normalize(CalendarEvent item, CalendarTimeZoneResolver zones, IReadOnlyList<string> myAddresses)
    {
        CalDateTime start = item.DtStart!;
        CalendarTime from = zones.TimeOf(start);
        // Ical.Net 讀不懂的與會者（例如不是網址的值）是空的項目，清單的索引也與數量不一致，所以只以列舉取出讀得懂的
        List<CalendarAttendee> attendees =
        [
            .. item.Attendees.OfType<Attendee>().Select(attendee => new CalendarAttendee(
                new InvitePerson(CalendarInviteParser.NameOf(attendee.CommonName), CalendarInviteParser.AddressOf(attendee.Value)),
                RoleOf(attendee.Role),
                CalendarInviteParser.ParticipationOf(attendee.ParticipationStatus))),
        ];
        (string? myAddress, CalendarAttendee? mine) = Mine(attendees, myAddresses);

        return new CalendarEventComponent
        {
            Uid = item.Uid!,
            RecurrenceId = item.RecurrenceIdentifier is { } identifier ? zones.TimeOf(identifier.StartTime) : null,
            IsThisAndFuture = item.RecurrenceIdentifier?.Range == RecurrenceRange.ThisAndFuture,
            Start = from,
            End = zones.EndOf(start, item.DtEnd, item.Duration),
            TimeZone = start.HasTime && !start.IsUtc && !string.IsNullOrEmpty(start.TzId) ? start.TzId : null,
            ResolvedTimeZone = from.Instant is null ? null : start.IsUtc ? DateTimeZone.Utc.Id : zones.Resolve(start.TzId)?.Id,
            Summary = item.Summary?.Trim() ?? string.Empty,
            Location = item.Location?.Trim() ?? string.Empty,
            Description = DescriptionOf(item),
            Status = item.Status?.Trim().ToUpperInvariant() switch
            {
                "TENTATIVE" => CalendarEventStatus.Tentative,
                "CANCELLED" => CalendarEventStatus.Cancelled,
                _ => CalendarEventStatus.Confirmed,
            },
            Transparency = string.Equals(item.Transparency?.Trim(), "TRANSPARENT", StringComparison.OrdinalIgnoreCase) ? CalendarTransparency.Free : CalendarTransparency.Busy,
            Organizer = item.Organizer is { } organizer
                ? new InvitePerson(CalendarInviteParser.NameOf(organizer.CommonName), CalendarInviteParser.AddressOf(organizer.Value))
                : null,
            Attendees = attendees,
            MyAddress = myAddress,
            MyParticipation = mine?.Participation,
            Sequence = Math.Max(0, item.Sequence),
            Stamp = item.DtStamp is { } stamp ? UtcOf(zones.TimeOf(stamp)) : null,
            IsRecurring = item.Properties.ContainsKey("RRULE") || item.Properties.ContainsKey("RDATE"),
        };
    }

    /// <summary>身分中第一個出現在與會者裡的位址（依身分的排序），與那位與會者。</summary>
    private static (string? Address, CalendarAttendee? Attendee) Mine(List<CalendarAttendee> attendees, IReadOnlyList<string> myAddresses)
    {
        foreach (string address in myAddresses)
        {
            if (attendees.FirstOrDefault(attendee => attendee.Person.Address.Length > 0 && AddressEquivalence.AreEquivalent(attendee.Person.Address, address)) is { } attendee)
            {
                return (address, attendee);
            }
        }

        return (null, null);
    }

    private static CalendarAttendeeRole RoleOf(string? role) => role?.Trim().ToUpperInvariant() switch
    {
        "CHAIR" => CalendarAttendeeRole.Chair,
        "OPT-PARTICIPANT" => CalendarAttendeeRole.Optional,
        "NON-PARTICIPANT" => CalendarAttendeeRole.NonParticipant,
        _ => CalendarAttendeeRole.Required,
    };

    /// <summary>時間戳記應該是 UTC；寫成浮動或全天時當作 UTC 的牆上時間。</summary>
    private static DateTimeOffset UtcOf(CalendarTime time) =>
        time.Instant?.ToUniversalTime()
        ?? new DateTimeOffset(time.Floating ?? time.Date!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary>
    /// 描述的純文字：<c>DESCRIPTION</c> 含有 HTML 標記時去掉標記；沒有 <c>DESCRIPTION</c> 而有 HTML 版本（<c>X-ALT-DESC</c>）時以它轉成純文字。
    /// 換行統一為 LF，超過上限的截斷。
    /// </summary>
    private static string DescriptionOf(CalendarEvent item)
    {
        string text = item.Description ?? string.Empty;
        bool html = HtmlTag().IsMatch(text);
        if (string.IsNullOrWhiteSpace(text)
            && item.Properties["X-ALT-DESC"] is { Value: string alternative } property
            && (property.Parameters.Get("FMTTYPE") ?? string.Empty).Contains("html", StringComparison.OrdinalIgnoreCase))
        {
            text = alternative;
            html = true;
        }

        text = (html ? PlainText(text) : text).ReplaceLineEndings("\n").Trim();
        if (text.Length <= MaxDescriptionLength)
        {
            return text;
        }

        int length = char.IsHighSurrogate(text[MaxDescriptionLength - 1]) ? MaxDescriptionLength - 1 : MaxDescriptionLength;
        return text[..length];
    }

    /// <summary>HTML 轉成純文字：換行與區塊的結尾成為換行，每行合併連續的空白，連續的空行只留一行。</summary>
    private static string PlainText(string html)
    {
        string text = HtmlText.ToPlainText(LineBreak().Replace(html, "\n")).ReplaceLineEndings("\n");
        var result = new StringBuilder(text.Length);
        bool blank = true;
        foreach (string line in text.Split('\n'))
        {
            string trimmed = Spaces().Replace(line, " ").Trim();
            if (trimmed.Length == 0 && blank)
            {
                continue;
            }

            result.Append(trimmed).Append('\n');
            blank = trimmed.Length == 0;
        }

        return result.ToString();
    }

    [GeneratedRegex(@"</?[a-zA-Z][a-zA-Z0-9]*(?:\s[^<>]*)?/?>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"<br\s*/?>|</(?:p|div|li|tr|h[1-6]|ul|ol|table|blockquote)\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"[^\S\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
