using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Infrastructure.Invites;
using NodaTime;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Calendar.ICalendar;

/// <summary>編輯原文的結果。</summary>
public enum CalendarEditStatus
{
    /// <summary>完成；<see cref="CalendarEditResult.Text"/> 是新的原文。</summary>
    Edited,

    /// <summary>原文或邀請無法解讀（格式錯誤、太大、沒有 <c>UID</c> 或沒有事件）。</summary>
    Unreadable,

    /// <summary>原文中沒有邀請的 <c>UID</c>。</summary>
    DifferentEvent,

    /// <summary>要設定回覆狀態的元件中，帳號的身分都不是與會者。</summary>
    NotAnAttendee,

    /// <summary>
    /// 原文或邀請有 Ical.Net 無法照原樣寫出的內容（不是 <c>mailto:</c> 的主辦人或與會者位址、讀不懂的屬性值）：
    /// 序列化會去掉或改寫它們，等於刪掉伺服器上別人的資料，所以不編輯。
    /// </summary>
    Unsupported,
}

/// <summary>編輯原文的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Text">完成時是新的原文（CRLF 換行）；否則為 <see langword="null"/>。</param>
public sealed record CalendarEditResult(CalendarEditStatus Status, string? Text);

/// <summary>
/// 行事曆資源原文的編輯：加入行事曆的新資源、設定我的回覆狀態、以邀請的版本取代副本中的元件。
/// </summary>
/// <remarks>
/// 以 Ical.Net 的物件模型修改後序列化：其他屬性、<c>VTIMEZONE</c>、<c>VALARM</c> 與未知的屬性都保留，但屬性的順序與摺行可能改變。
/// 只改動每個操作說明的內容：不遞增 <c>SEQUENCE</c>（來賓的回覆不是主辦人的修訂），也不改 <c>DTSTAMP</c>；
/// 原文沒有寫的 <c>UID</c> 與 <c>DTSTAMP</c> 不會被補上。每個操作只處理邀請的那一個 <c>UID</c>，其他 <c>UID</c> 的元件不變。
/// 「邀請」是邀請郵件的行事曆檔：代表的 <c>UID</c> 有整個系列（沒有 <c>RECURRENCE-ID</c> 的事件）時針對整個系列，
/// 只有個別的發生時只針對那幾次。
/// </remarks>
public static class CalendarResourceEditor
{
    /// <summary>
    /// 加入行事曆的新資源的內容：以邀請的行事曆檔為基礎，去掉 <c>METHOD</c>，保留 <c>VTIMEZONE</c> 與所有屬性；
    /// 只留下代表的 <c>UID</c> 的事件（一個資源只能有一個 <c>UID</c>），其他元件去掉。我的回覆狀態另以 <see cref="SetMyAnswer"/> 設定。
    /// </summary>
    public static CalendarEditResult ForNewResource(string invitation)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        return Edit(() =>
        {
            if (Load(invitation) is not { } calendar || CalendarInviteParser.EventsOf(calendar) is not ({ } uid, var events))
            {
                return Failed(CalendarEditStatus.Unreadable);
            }

            if (!IsFaithful(calendar, invitation))
            {
                return Failed(CalendarEditStatus.Unsupported);
            }

            calendar.Properties.Remove("METHOD");
            foreach (ICalendarObject child in calendar.Children.ToList())
            {
                if (child is not VTimeZone && !events.Any(item => ReferenceEquals(item, child)))
                {
                    Remove(calendar, child);
                }
            }

            return Serialized(calendar);
        });
    }

    /// <summary>
    /// 在 <paramref name="resource"/>（我的副本，或 <see cref="ForNewResource"/> 的結果）上設定我的 <c>ATTENDEE</c> 的 <c>PARTSTAT</c> 並去掉 <c>RSVP</c>。
    /// 「我」是 <paramref name="myAddresses"/> 中第一個出現在那個元件的與會者裡的身分。
    /// </summary>
    /// <remarks>
    /// 邀請針對整個系列時改系列與每個例外：使用者回覆的是整個系列，所以例外原有的回覆也一併改成這個答案。
    /// 邀請只針對某一次時只改那一次的例外（以 <c>RECURRENCE-ID</c> 代表的時刻或日期比對）；副本中沒有那一次的例外時，
    /// 以邀請的那個事件新增為例外，<c>RECURRENCE-ID</c> 改寫成與系列的 <c>DTSTART</c> 相同的值型別與時區，
    /// 並帶上它使用的 <c>VTIMEZONE</c>。系列與其他例外不變。
    /// </remarks>
    public static CalendarEditResult SetMyAnswer(string resource, string invitation, IReadOnlyList<string> myAddresses, InviteAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(invitation);
        ArgumentNullException.ThrowIfNull(myAddresses);
        return Edit(() =>
        {
            if (Load(resource) is not { } copy || Load(invitation) is not { } invite || CalendarInviteParser.EventsOf(invite) is not ({ } uid, var invited))
            {
                return Failed(CalendarEditStatus.Unreadable);
            }

            if (!IsFaithful(copy, resource) || !IsFaithful(invite, invitation))
            {
                return Failed(CalendarEditStatus.Unsupported);
            }

            List<CalendarEvent> mine = [.. copy.Events.Where(item => item.Uid == uid)];
            if (mine.Count == 0)
            {
                return Failed(CalendarEditStatus.DifferentEvent);
            }

            List<CalendarEvent> targets = invited.Any(item => item.RecurrenceIdentifier is null)
                ? mine
                : [.. invited.Select(occurrence => Matching(copy, mine, invite, occurrence) ?? AddException(copy, mine, invite, occurrence))];
            bool answered = false;
            foreach (CalendarEvent target in targets)
            {
                answered |= SetAnswer(target, myAddresses, answer);
            }

            return answered ? Serialized(copy) : Failed(CalendarEditStatus.NotAnAttendee);
        });
    }

    /// <summary>
    /// 以邀請的版本取代副本中對應的元件：邀請針對整個系列時，副本中這個 <c>UID</c> 的系列與所有例外換成邀請中這個 <c>UID</c> 的所有事件；
    /// 只針對某一次時，換掉（或新增）那一次的例外，<c>RECURRENCE-ID</c> 改寫成與系列的 <c>DTSTART</c> 一致。
    /// 邀請的事件使用的 <c>VTIMEZONE</c> 一併帶入：副本已有同名而內容不同的定義、而且仍有其他元件使用時，
    /// 帶入的定義與它的值改用不衝突的名稱。我的回覆狀態另以 <see cref="SetMyAnswer"/> 設定。
    /// </summary>
    public static CalendarEditResult ReplaceWithInvitation(string copy, string invitation)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(invitation);
        return Edit(() =>
        {
            if (Load(copy) is not { } calendar || Load(invitation) is not { } invite || CalendarInviteParser.EventsOf(invite) is not ({ } uid, var invited))
            {
                return Failed(CalendarEditStatus.Unreadable);
            }

            if (!IsFaithful(calendar, copy) || !IsFaithful(invite, invitation))
            {
                return Failed(CalendarEditStatus.Unsupported);
            }

            List<CalendarEvent> mine = [.. calendar.Events.Where(item => item.Uid == uid)];
            if (mine.Count == 0)
            {
                return Failed(CalendarEditStatus.DifferentEvent);
            }

            if (invited.Any(item => item.RecurrenceIdentifier is null))
            {
                foreach (CalendarEvent item in mine)
                {
                    Remove(calendar, item);
                }

                List<CalendarEvent> added = [.. invited.Select(item => Clone(item))];
                foreach (CalendarEvent item in added)
                {
                    calendar.Children.Add(item);
                }

                CarryTimeZones(calendar, invite, added);
            }
            else
            {
                foreach (CalendarEvent occurrence in invited)
                {
                    if (Matching(calendar, mine, invite, occurrence) is { } existing)
                    {
                        Remove(calendar, existing);
                        mine.RemoveAll(item => ReferenceEquals(item, existing));
                    }

                    mine.Add(AddException(calendar, mine, invite, occurrence));
                }
            }

            return Serialized(calendar);
        });
    }

    private static CalendarEditResult Failed(CalendarEditStatus status) => new(status, null);

    private static CalendarEditResult Edit(Func<CalendarEditResult> edit)
    {
        try
        {
            return edit();
        }
        catch (Exception exception) when (CalendarInviteParser.IsParseFailure(exception))
        {
            return Failed(CalendarEditStatus.Unreadable);
        }
    }

    private static IcalCalendar? Load(string text) =>
        text.Length == 0 || text.Length > CalendarResourceParser.MaxLength || !CalendarInviteParser.HasUid(text) ? null : IcalText.Load(text);

    /// <summary>
    /// Ical.Net 序列化時會照原樣寫出檔案的每個屬性：讀不懂的屬性值（載入後是空的值）會被去掉；主辦人與與會者的位址只有 <c>mailto:</c>
    /// 會照原樣寫出（見 <see cref="IcalText.HasOnlyMailAddresses"/>）。
    /// </summary>
    private static bool IsFaithful(IcalCalendar calendar, string text) =>
        IcalText.HasOnlyMailAddresses(text)
        && calendar.Properties.Concat(Everything(calendar).SelectMany(component => component.Properties)).All(property => property.Values.All(value => value is not null));

    /// <summary>行事曆檔中所有的元件，包括 <c>VTIMEZONE</c> 與子元件。</summary>
    private static IEnumerable<CalendarComponent> Everything(IcalCalendar calendar) => calendar.Children.OfType<CalendarComponent>().SelectMany(Tree);

    private static CalendarEditResult Serialized(IcalCalendar calendar)
    {
        string text = new CalendarSerializer().SerializeToString(calendar) ?? string.Empty;
        return text.Length > 0 ? new CalendarEditResult(CalendarEditStatus.Edited, text) : Failed(CalendarEditStatus.Unreadable);
    }

    /// <summary>副本中與邀請的那一次相同的例外：以兩份檔案各自解析的 <c>RECURRENCE-ID</c>（時刻、日期或牆上時間）比對。</summary>
    private static CalendarEvent? Matching(IcalCalendar copy, List<CalendarEvent> mine, IcalCalendar invite, CalendarEvent occurrence)
    {
        CalendarTime wanted = new CalendarTimeZoneResolver(invite).TimeOf(occurrence.RecurrenceIdentifier!.StartTime);
        var zones = new CalendarTimeZoneResolver(copy);
        return mine.FirstOrDefault(item => item.RecurrenceIdentifier is { } identifier && Same(zones.TimeOf(identifier.StartTime), wanted));
    }

    /// <summary>同一次發生：都是時刻時比較時刻；有一邊是日期時比較日期；其他比較牆上時間。</summary>
    private static bool Same(CalendarTime first, CalendarTime second)
    {
        if (first.Instant is { } one && second.Instant is { } two)
        {
            return one == two;
        }

        if (first.Date is not null || second.Date is not null)
        {
            return DayOf(first) == DayOf(second);
        }

        return WallOf(first, TimeOnly.MinValue) == WallOf(second, TimeOnly.MinValue);
    }

    private static DateOnly DayOf(CalendarTime time) => time.Date ?? DateOnly.FromDateTime(WallOf(time, TimeOnly.MinValue));

    /// <summary>牆上時間：時刻是它原時區的牆上時間，日期是那一天的 <paramref name="time"/>。</summary>
    private static DateTime WallOf(CalendarTime time, TimeOnly timeOfDay) =>
        time.Instant?.DateTime ?? time.Floating ?? time.Date!.Value.ToDateTime(timeOfDay);

    /// <summary>以邀請的那一次新增為副本的例外，<c>RECURRENCE-ID</c> 改寫成系列的形式，並帶上它使用的 <c>VTIMEZONE</c>。</summary>
    private static CalendarEvent AddException(IcalCalendar copy, List<CalendarEvent> mine, IcalCalendar invite, CalendarEvent occurrence)
    {
        CalendarEvent added = Clone(occurrence);
        RecurrenceIdentifier? identifier = null;
        if (mine.FirstOrDefault(item => item.RecurrenceIdentifier is null)?.DtStart is { } seriesStart)
        {
            CalendarTime invited = new CalendarTimeZoneResolver(invite).TimeOf(occurrence.RecurrenceIdentifier!.StartTime);
            identifier = new RecurrenceIdentifier(SeriesForm(seriesStart, new CalendarTimeZoneResolver(copy), invited), occurrence.RecurrenceIdentifier.Range);

            // 改寫後的 RECURRENCE-ID 指向副本自己的時區，帶入邀請的時區（與可能的改名）時不能動到它，所以之後才放回去。
            // 以屬性名稱移除之後 Ical.Net 無法再設定同名的屬性，所以以設定為空值的方式移除
            added.RecurrenceIdentifier = null;
        }

        copy.Children.Add(added);
        CarryTimeZones(copy, invite, [added]);
        if (identifier is not null)
        {
            added.RecurrenceIdentifier = identifier;
        }

        return added;
    }

    /// <summary>
    /// 把 <paramref name="identifier"/> 寫成與系列的 <c>DTSTART</c> 相同的形式：日期、UTC、同一個 <c>TZID</c> 的牆上時間，或浮動。
    /// </summary>
    private static CalDateTime SeriesForm(CalDateTime seriesStart, CalendarTimeZoneResolver zones, CalendarTime identifier)
    {
        TimeOnly seriesTime = seriesStart.Time ?? TimeOnly.MinValue;
        if (!seriesStart.HasTime)
        {
            return new CalDateTime(DayOf(identifier));
        }

        if (seriesStart.IsUtc)
        {
            DateTime utc = identifier.Instant?.UtcDateTime ?? WallOf(identifier, seriesTime);
            return new CalDateTime(DateOnly.FromDateTime(utc), TimeOnly.FromDateTime(utc), CalDateTime.UtcTzId);
        }

        string? tzid = string.IsNullOrEmpty(seriesStart.TzId) ? null : seriesStart.TzId;
        if (identifier.Instant is { } instant && zones.Resolve(tzid) is { } zone)
        {
            LocalDateTime local = Instant.FromDateTimeOffset(instant).InZone(zone).LocalDateTime;
            return new CalDateTime(local.Date.ToDateOnly(), local.TimeOfDay.ToTimeOnly(), tzid);
        }

        DateTime wall = WallOf(identifier, seriesTime);
        return new CalDateTime(DateOnly.FromDateTime(wall), TimeOnly.FromDateTime(wall), tzid);
    }

    /// <summary>設定事件中我的回覆狀態並去掉 <c>RSVP</c>；我不是這個事件的與會者時傳回 <see langword="false"/>。</summary>
    private static bool SetAnswer(CalendarEvent item, IReadOnlyList<string> myAddresses, InviteAnswer answer)
    {
        // Ical.Net 讀不懂的與會者是空的項目，清單的索引與數量也不一致，所以只以列舉取出讀得懂的
        List<Attendee> attendees = [.. item.Attendees.OfType<Attendee>()];
        foreach (string address in myAddresses)
        {
            if (attendees.FirstOrDefault(attendee => CalendarInviteParser.AddressOf(attendee.Value) is { Length: > 0 } value && AddressEquivalence.AreEquivalent(value, address)) is { } mine)
            {
                mine.ParticipationStatus = answer switch
                {
                    InviteAnswer.Accepted => "ACCEPTED",
                    InviteAnswer.Tentative => "TENTATIVE",
                    _ => "DECLINED",
                };
                mine.Parameters.Remove("RSVP");
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 把 <paramref name="added"/> 使用、而定義在邀請中的 <c>VTIMEZONE</c> 帶入副本。副本已有同名的定義時：內容相同（或名稱由資料庫辨識）的沿用；
    /// 內容不同而副本中沒有其他元件使用的，換成邀請的定義；仍有其他元件使用的，帶入的定義與 <paramref name="added"/> 中的值改用不衝突的名稱。
    /// </summary>
    private static void CarryTimeZones(IcalCalendar copy, IcalCalendar invite, List<CalendarEvent> added)
    {
        HashSet<CalendarComponent> addedTree = new(added.SelectMany(Tree), ReferenceEqualityComparer.Instance);
        var invited = new CalendarTimeZoneResolver(invite);
        foreach (string tzid in addedTree.SelectMany(ZonedValues.TimeZoneIds).Distinct(StringComparer.Ordinal).ToList())
        {
            string name = TimeZoneNames.Normalize(tzid);
            if (Definition(invite, name) is not { } source)
            {
                continue;
            }

            if (Definition(copy, name) is not { } existing)
            {
                copy.Children.Add(Clone(source));
                continue;
            }

            if (new CalendarTimeZoneResolver(copy).Resolve(tzid)?.Id == invited.Resolve(tzid)?.Id)
            {
                continue;
            }

            bool usedElsewhere = ZonedValues.Components(copy)
                .Where(component => !addedTree.Contains(component))
                .SelectMany(ZonedValues.TimeZoneIds)
                .Any(other => TimeZoneNames.Normalize(other) == name);
            if (!usedElsewhere)
            {
                Remove(copy, existing);
                copy.Children.Add(Clone(source));
                continue;
            }

            string renamed = Enumerable.Range(1, copy.TimeZones.Count + 1)
                .Select(number => $"{name} {number}")
                .First(candidate => Definition(copy, candidate) is null);
            foreach (CalendarComponent component in addedTree)
            {
                ZonedValues.Rewrite(component, value => TimeZoneNames.Normalize(value.TzId!) == name ? new CalDateTime(value.Date, value.Time, renamed) : value);
            }

            // VTimeZone.TzId 的設定會以全域的時區解析查詢新的名稱（查不到時擲出例外），所以直接設定屬性
            VTimeZone carried = Clone(source);
            carried.Properties.Set("TZID", renamed);
            copy.Children.Add(carried);
        }
    }

    /// <summary>
    /// 移除這個元件本身。Ical.Net 的事件以 <c>UID</c> 判斷相等（系列與它的例外「相等」），集合的移除會拿掉第一個相同 <c>UID</c> 的元件，
    /// 依位置的存取在元件種類混合時也不可靠，所以以參考比對留下其他的元件、依原來的順序重新放回。
    /// </summary>
    private static void Remove(IcalCalendar calendar, ICalendarObject component)
    {
        List<ICalendarObject> kept = [.. calendar.Children.Where(child => !ReferenceEquals(child, component))];
        calendar.Children.Clear();
        foreach (ICalendarObject child in kept)
        {
            calendar.Children.Add(child);
        }
    }

    private static T Clone<T>(T component)
        where T : CalendarComponent =>
        component.Copy<T>() ?? throw new InvalidOperationException("The component could not be copied.");

    private static VTimeZone? Definition(IcalCalendar calendar, string name) =>
        calendar.TimeZones.FirstOrDefault(item => item.TzId is { } id && TimeZoneNames.Normalize(id) == name);

    private static IEnumerable<CalendarComponent> Tree(CalendarComponent component) =>
        [component, .. component.Children.OfType<CalendarComponent>().SelectMany(Tree)];
}
