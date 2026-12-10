using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Invites;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 事件編輯的引擎：從原文讀出可以編輯的事件、建立新事件的原文、在任何原文上套用一次編輯（三種範圍）、刪除、分割系列、
/// 復原的快照比較，以及收到取消時從來賓的副本移除。都是純函式：沒有儲存、網路與時鐘（現在的時刻由情境傳入）。
/// </summary>
/// <remarks>
/// <para>
/// 原文逐行修改：只改動需要的行與元件區塊，其他行與原文逐字相同（包括摺行、屬性的順序與大小寫、不是 <c>mailto:</c> 的與會者、
/// 未知的屬性與參數、不能表示的規則與提醒、其他 <c>UID</c> 的元件），不以程式庫的物件模型序列化。重新產生的行以 CRLF 分行，
/// 超過 75 個位元組時摺行。
/// </para>
/// <para>
/// 每次套用都比較看到的值、改成的值與原文目前的值：每個改變的欄位不是看到的值就是改成的值、至少一個仍是看到的值時寫入那些欄位；
/// 都已是改成的值時是早已套用（不寫入、不遞增序號）；有任何一個兩者都不是時是已分歧（不寫入）。沒有改變的欄位保留原文的值，
/// 所以他人修改的其他欄位不會被覆寫。同一筆編輯在自己的結果上重新套用一定是早已套用。
/// </para>
/// <para>
/// 原文是不可信的輸入：太大、結構錯誤或值無法讀取時是無法解讀；重複規則的判斷經過行事曆的展開與它的上限，任何輸入都在有限的步數內結束。
/// </para>
/// </remarks>
public static class CalendarEventEditor
{
    /// <summary>新資源與分割的剩下的部分的產品識別（與回覆邀請的相同）。</summary>
    public const string ProductId = InviteReplyCalendar.ProductId;

    /// <summary>
    /// 讀出事件：<paramref name="occurrence"/> 是重複事件的那一次（不重複時為 <see langword="null"/>）。
    /// 原文無法解讀、沒有這個事件、那一次不存在時為 <see langword="null"/>。
    /// </summary>
    public static CalendarEventSnapshot? Read(string text, string uid, CalendarTime? occurrence, CalendarEditContext context)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(uid);
        ArgumentNullException.ThrowIfNull(context);
        return Guard(
            () =>
            {
                (EditableResource? resource, _) = EditableResource.Load(text, uid, context);
                if (resource is null || (resource.IsRecurring && resource.Slots is null) || resource.Target(occurrence) is not { } target)
                {
                    return null;
                }

                return Snapshot(resource, target);
            },
            null);
    }

    /// <summary>
    /// 新資源的原文：一個事件，計時的帶時區資料庫的 <c>TZID</c> 與它的 <c>VTIMEZONE</c>；有來賓時寫入主辦人與我自己的 <c>ATTENDEE</c>。
    /// </summary>
    public static CalendarApplyResult Create(CalendarEventFields fields, string uid, CalendarEditContext context)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(uid);
        ArgumentNullException.ThrowIfNull(context);
        if (!context.CalendarWritable)
        {
            return new CalendarApplyResult(CalendarApplyStatus.NotAllowed);
        }

        fields = EditValidation.Normalize(fields);
        if (!EditValidation.IsValid(fields, FieldComparison.All, null, context) || (fields.Guests.Count > 0 && context.Organizer is null))
        {
            return new CalendarApplyResult(CalendarApplyStatus.InvalidFields);
        }

        return Guard(() => NewEvent.Create(fields, uid, context), new CalendarApplyResult(CalendarApplyStatus.Unreadable));
    }

    /// <summary>
    /// 在 <paramref name="text"/> 上套用一次編輯（只有這一次或所有的發生；不重複的事件不論範圍都是事件本身）。
    /// 這一次及之後以 <see cref="Split"/> 套用。
    /// </summary>
    public static CalendarApplyResult Update(string text, CalendarEventUpdate update, CalendarEditContext context)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(context);
        return Guard(() => EventUpdates.Update(text, Normalized(update), context), new CalendarApplyResult(CalendarApplyStatus.Unreadable));
    }

    /// <summary>
    /// 刪除：整個事件（不重複的事件或所有的發生）是刪除資源（資源中還有其他事件時只去掉這個事件）；只有這一次加入排除（或去掉那個加入的日期與例外）；
    /// 這一次及之後截止系列。目標目前的任何欄位不是看到的值時已分歧（強制時不比較）；要刪除的已經不存在時是早已套用。
    /// 來賓只能刪除整個事件。
    /// </summary>
    public static CalendarApplyResult Delete(string text, string uid, CalendarTime? occurrence, CalendarEditScope scope, CalendarEventFields seen, CalendarEditContext context)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(uid);
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(context);
        return Guard(() => EventDeletes.Delete(text, uid, occurrence, scope, seen, context), new CalendarApplyResult(CalendarApplyStatus.Unreadable));
    }

    /// <summary>
    /// 這一次及之後：原系列截止在目標之前（<see cref="CalendarSplitResult.Original"/>），剩下的部分是新的資源與新的 <c>UID</c>
    /// （<see cref="CalendarSplitResult.Remainder"/>），帶著之後的例外與排除並套用改變的欄位。兩者以目標的同一次比較決定結果；
    /// 原系列已經截止在目標之前時是早已套用（兩者都不寫入）。
    /// </summary>
    public static CalendarSplitResult Split(string text, CalendarEventUpdate update, string newUid, CalendarEditContext context)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(newUid);
        ArgumentNullException.ThrowIfNull(context);
        return Guard(() => EventSplits.Split(text, Normalized(update), newUid, context), new CalendarSplitResult(CalendarApplyStatus.Unreadable, null, null));
    }

    /// <summary>
    /// 復原（或重做）：<paramref name="current"/> 是伺服器目前的原文，<paramref name="expected"/> 是動作之後的快照，<paramref name="target"/> 是動作之前的快照
    /// （不存在時都是 <see langword="null"/>）。目前的內容等於預期的內容時寫入目標的內容（目標不存在時刪除資源），等於目標的內容時早已套用，
    /// 其他情形已分歧；比較時忽略序號、時間戳記、最後修改時間、產品識別、摺行與屬性的順序。
    /// 寫入的元件的序號不低於伺服器目前的值：主辦人改變來賓看得到的內容時是目前的值加一。
    /// </summary>
    public static CalendarApplyResult Restore(string? current, string? expected, string? target, CalendarEditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Guard(() => ResourceSnapshots.Restore(current, expected, target, context), new CalendarApplyResult(CalendarApplyStatus.Unreadable));
    }

    /// <summary>
    /// 收到主辦人的取消時從來賓的副本移除：整個事件時刪除資源（資源中還有其他事件時只去掉這個事件），某一次時刪除那一次
    /// （與刪除只有這一次相同的做法）。不比較看到的值，也不改序號與時間戳記；已經不存在時是早已套用。只用於我是來賓的事件。
    /// </summary>
    public static CalendarApplyResult ApplyCancellation(string text, string uid, CalendarTime? occurrence, CalendarEditContext context)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(uid);
        ArgumentNullException.ThrowIfNull(context);
        return Guard(() => EventDeletes.Cancel(text, uid, occurrence, context), new CalendarApplyResult(CalendarApplyStatus.Unreadable));
    }

    internal static CalendarEventSnapshot Snapshot(EditableResource resource, EventTarget target)
    {
        bool recurring = resource.IsRecurring;
        bool? first = recurring ? resource.IsFirst(target.Occurrence!.Value) : true;
        CalendarEventFields fields = resource.FieldsOf(target);
        List<IcalLine> rules = resource.Rules;
        bool exrule = resource.Master?.All("EXRULE").Any() == true;
        return new CalendarEventSnapshot(
            resource.Uid,
            recurring || resource.Master is null ? target.Occurrence : null,
            resource.Role,
            recurring,
            recurring && target.Own is not null,
            first == true,
            fields,
            resource.RuleEditable,
            recurring && resource.Rule is null && rules.Count > 0 ? string.Join('\n', rules.Select(line => line.Value)) : null,
            EventAlarms.Read(target.Source.Block, fields.IsAllDay).Editable,
            resource.Role == CalendarEventRole.Organizer && recurring && rules.Count == 1 && !exrule && first == false,
            !recurring || (!exrule && rules.All(line => RecurrenceRules.CanMoveDates(RuleValue.Parse(line.Value ?? string.Empty)))))
        {
            SeriesStart = recurring ? resource.MasterTimes!.Start : null,
            SeriesTimesLocked = recurring && resource.HasThisAndFuture,
            ThisOccurrenceLocked = recurring && EditableResource.StartsRange(target),
        };
    }

    private static CalendarEventUpdate Normalized(CalendarEventUpdate update) =>
        update with { Seen = EditValidation.Normalize(update.Seen), Changed = EditValidation.Normalize(update.Changed) };

    /// <summary>不可信的原文讓程式庫或時間的運算擲出的例外都只代表「無法解讀」。</summary>
    private static T Guard<T>(Func<T> action, T unreadable)
    {
        try
        {
            return action();
        }
        catch (Exception exception) when (CalendarInviteParser.IsParseFailure(exception))
        {
            return unreadable;
        }
    }
}

/// <summary>改成的值的檢查與整理。</summary>
internal static class EditValidation
{
    /// <summary>
    /// 欄位的整理：每年的規則有某日或第幾個星期幾而沒有月份時，月份是開始的月份（沒有月份時依開始日期的月份）；
    /// 沒有某日也沒有第幾個星期幾而月份就是開始的月份時，月份只是重述開始日期，去掉它。看到的值與改成的值都先整理，比較與寫出才一致。
    /// </summary>
    public static CalendarEventFields Normalize(CalendarEventFields fields)
    {
        if (fields.Recurrence is not { Frequency: CalendarFrequency.Yearly } rule)
        {
            return fields;
        }

        int month = fields.Start.Kind switch
        {
            CalendarTimeKind.Date => fields.Start.Date!.Value.Month,
            CalendarTimeKind.Instant => fields.Start.Instant!.Value.Month,
            _ => fields.Start.Floating!.Value.Month,
        };
        bool hasDay = rule.MonthDay is not null || rule.NthWeekday is not null;
        return hasDay && rule.Month is null ? fields with { Recurrence = rule with { Month = month } }
            : !hasDay && rule.Month == month ? fields with { Recurrence = rule with { Month = null } }
            : fields;
    }

    /// <summary>
    /// 改變的欄位的值合法：時間的種類一致、結束不早於開始（全天的結束日晚於開始日）、計時的時區是資料庫的時區（或沒有改變的原時區）；
    /// 新增的來賓的位址有效（原有的與會者不檢查，讓其他用戶端寫入的位址不阻擋修改）；提醒不超過上限而且可以表示；規則的值在範圍內、截止不早於開始。
    /// <paramref name="seen"/> 為 <see langword="null"/> 時是新事件，每位來賓都檢查。
    /// </summary>
    public static bool IsValid(CalendarEventFields changed, IReadOnlyCollection<CalendarFieldKind> kinds, CalendarEventFields? seen, CalendarEditContext context)
    {
        if (kinds.Contains(CalendarFieldKind.Time) && !IsValidTime(changed, seen))
        {
            return false;
        }

        IReadOnlyList<CalendarAttendee> added = seen is null ? changed.Guests : GuestDiff.Between(seen.Guests, changed.Guests).Added;
        if (kinds.Contains(CalendarFieldKind.Guests) && added.Any(guest => !AddressValidation.IsValid(guest.Person.Address.Trim())))
        {
            return false;
        }

        if (kinds.Contains(CalendarFieldKind.Alarms)
            && (changed.Alarms.Distinct().Count() > Math.Max(0, context.MaxAlarms) || changed.Alarms.Any(alarm => !EventAlarms.IsRepresentable(alarm, changed.IsAllDay))))
        {
            return false;
        }

        if (kinds.Contains(CalendarFieldKind.Recurrence) && changed.Recurrence is { } rule
            && (!RecurrenceRules.IsValid(rule, changed.IsAllDay) || (rule.Until is { } until && IsBefore(until, changed.Start))))
        {
            return false;
        }

        return true;
    }

    private static bool IsValidTime(CalendarEventFields changed, CalendarEventFields? seen)
    {
        CalendarTime start = changed.Start;
        CalendarTime end = changed.End;
        if (start.Kind != end.Kind)
        {
            return false;
        }

        bool sameZone = seen is not null && !seen.IsAllDay && string.Equals(seen.TimeZone, changed.TimeZone, StringComparison.Ordinal);
        return start.Kind switch
        {
            CalendarTimeKind.Date => end.Date > start.Date,
            CalendarTimeKind.Instant => end.Instant >= start.Instant && changed.TimeZone is { } zone && (TimeForm.CanonicalZone(zone) is not null || sameZone),
            _ => end.Floating >= start.Floating && (changed.TimeZone is null || sameZone),
        };
    }

    private static bool IsBefore(CalendarTime value, CalendarTime start) => (value.Kind, start.Kind) switch
    {
        (CalendarTimeKind.Date, CalendarTimeKind.Date) => value.Date < start.Date,
        (CalendarTimeKind.Instant, CalendarTimeKind.Instant) => value.Instant < start.Instant,
        (CalendarTimeKind.Floating, CalendarTimeKind.Floating) => value.Floating < start.Floating,
        _ => false,
    };
}
