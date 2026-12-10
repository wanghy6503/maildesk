using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>事件可以編輯的欄位，比較看到的值與改成的值時的單位。</summary>
public enum CalendarEditField
{
    Summary,
    Location,
    Description,

    /// <summary>開始、結束、全天與時區一起。</summary>
    Time,
    Transparency,
    Guests,
    Alarms,
    Recurrence,
}

/// <summary>
/// 兩份欄位值的比較，與編輯服務判斷「有改變的欄位」的方式相同：文字逐字（換行統一為 LF）、時間以確切的時刻
/// （全天比較日期、浮動比較牆上時間）加上時區的名稱、來賓以位址與角色的集合（不比較回覆狀態與順序）、提醒以「開始前多久」的集合、
/// 規則以正規化的值。
/// </summary>
public static class CalendarEventFieldsComparison
{
    /// <summary>不同的欄位，依 <see cref="CalendarEditField"/> 的順序。</summary>
    public static IReadOnlyList<CalendarEditField> Differences(CalendarEventFields seen, CalendarEventFields changed)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(changed);
        List<CalendarEditField> fields = [];
        if (!SameText(seen.Summary, changed.Summary))
        {
            fields.Add(CalendarEditField.Summary);
        }

        if (!SameText(seen.Location, changed.Location))
        {
            fields.Add(CalendarEditField.Location);
        }

        if (!SameText(seen.Description, changed.Description))
        {
            fields.Add(CalendarEditField.Description);
        }

        if (!SameTime(seen.Start, changed.Start) || !SameTime(seen.End, changed.End) || !string.Equals(seen.TimeZone, changed.TimeZone, StringComparison.Ordinal))
        {
            fields.Add(CalendarEditField.Time);
        }

        if (seen.Transparency != changed.Transparency)
        {
            fields.Add(CalendarEditField.Transparency);
        }

        if (!SameGuests(seen.Guests, changed.Guests))
        {
            fields.Add(CalendarEditField.Guests);
        }

        if (!seen.Alarms.Select(alarm => alarm.Offset).ToHashSet().SetEquals(changed.Alarms.Select(alarm => alarm.Offset)))
        {
            fields.Add(CalendarEditField.Alarms);
        }

        if (seen.Recurrence != changed.Recurrence)
        {
            fields.Add(CalendarEditField.Recurrence);
        }

        return fields;
    }

    /// <summary>來賓看得到的改變（只改提醒或「顯示為」時不寄邀請、不改序號）。</summary>
    public static bool IsVisibleToGuests(CalendarEditField field) => field is not (CalendarEditField.Alarms or CalendarEditField.Transparency);

    /// <summary>文字逐字比較，換行統一為 LF。</summary>
    public static bool SameText(string first, string second) =>
        string.Equals(NormalizeLineBreaks(first), NormalizeLineBreaks(second), StringComparison.Ordinal);

    /// <summary>換行統一為 LF（文字框以 CRLF 換行）。</summary>
    public static string NormalizeLineBreaks(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    /// <summary>兩個時間的表示相同而且指同一個時刻、日期或牆上時間。</summary>
    public static bool SameTime(CalendarTime first, CalendarTime second) =>
        first.Kind == second.Kind && first.Kind switch
        {
            CalendarTimeKind.Instant => first.Instant!.Value.UtcDateTime == second.Instant!.Value.UtcDateTime,
            CalendarTimeKind.Date => first.Date == second.Date,
            _ => first.Floating == second.Floating,
        };

    /// <summary>來賓的位址（等價形式）與角色的集合相同；不是電子郵件位址的與會者以名稱比較。</summary>
    public static bool SameGuests(IReadOnlyList<CalendarAttendee> first, IReadOnlyList<CalendarAttendee> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return first.Select(Key).ToHashSet().SetEquals(second.Select(Key));
    }

    private static (string Address, CalendarAttendeeRole Role) Key(CalendarAttendee guest) =>
        (guest.Person.Address.Length > 0 ? AddressEquivalence.Normalize(guest.Person.Address) : "\n" + (guest.Person.Name ?? string.Empty), guest.Role);
}
