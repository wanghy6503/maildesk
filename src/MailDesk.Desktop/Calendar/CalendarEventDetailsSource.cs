using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 事件的詳情：讀出資源的原文（本機有尚未同步的內容時用它），以行事曆的解析器取得那一次發生的事件元件（例外優先，其次是系列），
/// 再從原文讀出系列的重複規則（事件元件只記錄是否重複）。原文不離開這個類別，也不記錄在日誌中。
/// </summary>
internal sealed class CalendarEventDetailsSource(CalendarStore store, TimeProvider time) : ICalendarEventDetailsSource
{
    public async Task<CalendarEventDetails?> GetAsync(CalendarOccurrence occurrence, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        StoredResource? resource = await store.GetResourceAsync(occurrence.Resource, cancellationToken).ConfigureAwait(false);
        string? text = resource?.LocalContent ?? resource?.Content;
        if (text is null)
        {
            return null;
        }

        StoredCalendar? calendar = await store.GetCalendarAsync(occurrence.Calendar, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> addresses = calendar is null ? [] : await store.GetMyAddressesAsync(calendar.Account, cancellationToken).ConfigureAwait(false);
        CalendarEventGroup? group = CalendarResourceParser.Parse(text, addresses).Groups
            .FirstOrDefault(candidate => string.Equals(candidate.Uid, occurrence.Uid, StringComparison.Ordinal));
        if (group is null)
        {
            return null;
        }

        CalendarEventComponent? series = group.Components.FirstOrDefault(component => component.RecurrenceId is null);
        CalendarEventComponent component = (occurrence.RecurrenceId is { } id ? group.Components.FirstOrDefault(candidate => candidate.RecurrenceId == id) : null)
            ?? series
            ?? group.Components[0];
        bool recurring = series?.IsRecurring == true;
        return new CalendarEventDetails
        {
            Description = component.Description,
            Organizer = component.Organizer,
            Attendees = component.Attendees,
            TimeZone = component.TimeZone,
            RecurrenceRule = recurring ? RecurrenceRule(text, occurrence.Uid) : null,
            SeriesStart = recurring ? LocalDate(series!.Start, time.LocalTimeZone) : null,
        };
    }

    /// <summary>
    /// 系列（同一個 <c>UID</c>、沒有 <c>RECURRENCE-ID</c> 的 <c>VEVENT</c>）的第一個 <c>RRULE</c> 的值；沒有時為 <see langword="null"/>。
    /// 先把折行接回去，再逐行讀屬性的名稱，不解讀其他內容。
    /// </summary>
    internal static string? RecurrenceRule(string text, string uid)
    {
        string unfolded = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n ", string.Empty, StringComparison.Ordinal).Replace("\n\t", string.Empty, StringComparison.Ordinal);
        int depth = 0;
        string? eventUid = null;
        string? rule = null;
        bool exception = false;
        foreach (string line in unfolded.Split('\n'))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            string name = line[..colon];
            int semicolon = name.IndexOf(';', StringComparison.Ordinal);
            name = (semicolon < 0 ? name : name[..semicolon]).Trim().ToUpperInvariant();
            string value = line[(colon + 1)..].Trim();
            if (name == "BEGIN" && value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                depth = 1;
                (eventUid, rule, exception) = (null, null, false);
            }
            else if (depth == 1 && name == "BEGIN")
            {
                depth = 2;
            }
            else if (depth >= 2 && name == "BEGIN")
            {
                depth++;
            }
            else if (depth >= 2 && name == "END")
            {
                depth--;
            }
            else if (depth == 1 && name == "END" && value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                depth = 0;
                if (!exception && rule is not null && string.Equals(eventUid, uid, StringComparison.Ordinal))
                {
                    return rule;
                }
            }
            else if (depth == 1)
            {
                switch (name)
                {
                    case "UID":
                        eventUid = value;
                        break;
                    case "RECURRENCE-ID":
                        exception = true;
                        break;
                    case "RRULE":
                        rule ??= value;
                        break;
                }
            }
        }

        return null;
    }

    private static DateOnly LocalDate(CalendarTime start, TimeZoneInfo zone) => start.Kind switch
    {
        CalendarTimeKind.Date => start.Date!.Value,
        CalendarTimeKind.Floating => DateOnly.FromDateTime(start.Floating!.Value),
        _ => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start.Instant!.Value, zone).DateTime),
    };
}
