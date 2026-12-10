using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 新事件的原文：<c>VCALENDAR</c>（版本、產品識別、曆法）加上一個事件：<c>UID</c>、時間戳記、建立時間、序號 0、開始與結束、標題、
/// 有值時的地點與描述、顯示為、規則、有來賓時的主辦人與與會者、提醒。計時的事件帶時區資料庫的 <c>TZID</c> 與它的定義
/// （涵蓋開始的年份到結束或截止的年份，沒有結束的系列再加 2 年）。
/// </summary>
internal static class NewEvent
{
    public static CalendarApplyResult Create(CalendarEventFields fields, string uid, CalendarEditContext context)
    {
        TimeForm form = fields.IsAllDay ? TimeForm.Date
            : fields.Start.Kind == CalendarTimeKind.Floating ? TimeForm.Floating
            : TimeForm.ForDatabaseZone(fields.TimeZone!)!;
        IcalDocument document = IcalDocument.Parse("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:" + CalendarEventEditor.ProductId + "\r\nCALSCALE:GREGORIAN\r\nEND:VCALENDAR\r\n")!;
        string stamp = IcalValues.Stamp(context.Now);
        DateTime start = form.Wall(fields.Start, TimeOnly.MinValue);
        DateTime end = form.Wall(fields.End, TimeOnly.MinValue);
        List<IcalNode> items =
        [
            IcalLine.Compose(["UID"], IcalValues.Escape(uid)),
            IcalLine.Compose(["DTSTAMP"], stamp),
            IcalLine.Compose(["CREATED"], stamp),
            IcalLine.Compose(["SEQUENCE"], "0"),
            Time("DTSTART", form, start),
            Time("DTEND", form, end),
            IcalLine.Compose(["SUMMARY"], IcalValues.Escape(fields.Summary)),
        ];
        if (fields.Location.Length > 0)
        {
            items.Add(IcalLine.Compose(["LOCATION"], IcalValues.Escape(fields.Location)));
        }

        if (fields.Description.Length > 0)
        {
            items.Add(IcalLine.Compose(["DESCRIPTION"], IcalValues.Escape(fields.Description)));
        }

        items.Add(IcalLine.Compose(["TRANSP"], fields.Transparency == CalendarTransparency.Free ? "TRANSPARENT" : "OPAQUE"));
        string? rule = fields.Recurrence is { } recurrence ? RecurrenceRules.Format(recurrence, form, null) : null;
        if (rule is not null)
        {
            items.Add(IcalLine.Compose(["RRULE"], rule));
        }

        if (fields.Guests.Count > 0 && context.Organizer is { } organizer)
        {
            items.Add(EventGuests.OrganizerLine(organizer));
            items.Add(EventGuests.ChairLine(organizer));
            HashSet<string> added = new(StringComparer.Ordinal) { Core.Compose.AddressEquivalence.Normalize(organizer.Address) };
            items.AddRange(fields.Guests.Where(guest => added.Add(Core.Compose.AddressEquivalence.Normalize(guest.Person.Address))).Select(EventGuests.GuestLine));
        }

        items.AddRange(EventAlarms.Blocks(fields.Alarms, context.WriteNoAlarmPlaceholder));
        document.Root.Items.Add(EventAlarms.Component("VEVENT", [.. items]));

        if (form.Kind == TimeFormKind.Zoned && form.ZoneParameter is { } zone)
        {
            (int from, int to) = TimeZoneDefinitions.Coverage(start.Year, end.Year, rule is null ? [] : [rule]);
            TimeZoneDefinitions.Ensure(document.Root, zone, from, to);
        }

        return new CalendarApplyResult(CalendarApplyStatus.Applied, document.ToText()) { ChangedFields = FieldComparison.All };
    }

    private static IcalLine Time(string name, TimeForm form, DateTime wall)
    {
        (IReadOnlyList<string> parameters, string value) = form.Format(wall);
        return IcalLine.Compose([name, .. parameters], value);
    }
}
