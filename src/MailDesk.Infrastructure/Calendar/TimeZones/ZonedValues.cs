using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using IcalCalendar = Ical.Net.Calendar;
using IcalPeriod = Ical.Net.DataTypes.Period;

namespace MailDesk.Infrastructure.Calendar.TimeZones;

/// <summary>
/// 元件中帶時區的值：屬性的值是時間（<c>DTSTART</c>、<c>DTEND</c>、<c>DUE</c> 等）、<c>RECURRENCE-ID</c>，
/// 或時間的清單（<c>EXDATE</c>、<c>RDATE</c>）。「帶時區」是有時刻、不是 UTC、而且有 <c>TZID</c>。
/// </summary>
/// <remarks>
/// 只讀取值的日期、時刻與 <c>TZID</c>：Ical.Net 對時區無法辨識的值做其他運算（包括轉成字串）會擲出例外。
/// 一個屬性可以有多個值（Ical.Net 把同名的時間清單合併在一個屬性中），所以一律讀取所有的值。
/// </remarks>
internal static class ZonedValues
{
    /// <summary>行事曆檔中 <c>VTIMEZONE</c> 以外的所有元件（包括子元件，例如提醒）。</summary>
    public static IEnumerable<CalendarComponent> Components(IcalCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        Stack<CalendarComponent> pending = new(calendar.Children.OfType<CalendarComponent>().Reverse());
        while (pending.TryPop(out CalendarComponent? component))
        {
            if (component is VTimeZone)
            {
                continue;
            }

            yield return component;
            foreach (CalendarComponent child in component.Children.OfType<CalendarComponent>().Reverse())
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>元件本身（不含子元件）的值使用的 <c>TZID</c>，可能重複。</summary>
    public static IEnumerable<string> TimeZoneIds(CalendarComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        foreach (ICalendarProperty property in component.Properties)
        {
            foreach (CalDateTime value in property.Values.SelectMany(Values))
            {
                if (IsZoned(value))
                {
                    yield return value.TzId!;
                }
            }
        }
    }

    /// <summary>
    /// 以 <paramref name="map"/> 改寫元件本身（不含子元件）的每個帶時區的值；其他的值不變。
    /// <c>EXDATE</c> 與 <c>RDATE</c> 有帶時區的值時整個屬性重新建立（屬性的順序可能改變）。
    /// </summary>
    public static void Rewrite(CalendarComponent component, Func<CalDateTime, CalDateTime> map)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(map);
        foreach (CalendarProperty property in component.Properties.OfType<CalendarProperty>().ToList())
        {
            switch (property.Value)
            {
                case CalDateTime value when IsZoned(value):
                    Replace(property, map(value));
                    break;
                case RecurrenceIdentifier identifier when IsZoned(identifier.StartTime):
                    CalDateTime start = map(identifier.StartTime);
                    property.SetValue(new RecurrenceIdentifier(start, identifier.Range));
                    SetZoneParameter(property, start);
                    break;
            }
        }

        if (component is RecurringComponent recurring)
        {
            RewriteDates(recurring, "EXDATE", map);
            RewriteDates(recurring, "RDATE", map);
        }
    }

    private static bool IsZoned(CalDateTime value) => value.HasTime && !value.IsUtc && !string.IsNullOrEmpty(value.TzId);

    private static IEnumerable<CalDateTime> Values(object? value) => value switch
    {
        CalDateTime date => [date],
        RecurrenceIdentifier identifier => [identifier.StartTime],
        IEnumerable<IcalPeriod> periods => periods.SelectMany(period => period.EndTime is { } end ? [period.StartTime, end] : new[] { period.StartTime }),
        _ => [],
    };

    private static void Replace(CalendarProperty property, CalDateTime value)
    {
        property.SetValue(value);
        SetZoneParameter(property, value);
    }

    private static void SetZoneParameter(CalendarProperty property, CalDateTime value)
    {
        if (IsZoned(value))
        {
            property.Parameters.Set("TZID", value.TzId);
        }
        else
        {
            property.Parameters.Remove("TZID");
        }
    }

    private static void RewriteDates(RecurringComponent component, string name, Func<CalDateTime, CalDateTime> map)
    {
        List<CalendarProperty> properties = [.. component.Properties.AllOf(name).OfType<CalendarProperty>()];
        List<IcalPeriod> periods = [.. properties.SelectMany(property => property.Values.OfType<IEnumerable<IcalPeriod>>()).SelectMany(list => list)];
        if (!periods.Any(period => IsZoned(period.StartTime)))
        {
            return;
        }

        foreach (CalendarProperty property in properties)
        {
            component.Properties.Remove(property);
        }

        CalDateTime Mapped(CalDateTime value) => IsZoned(value) ? map(value) : value;
        foreach (IcalPeriod period in periods)
        {
            CalDateTime start = Mapped(period.StartTime);
            if (name == "EXDATE")
            {
                component.ExceptionDates.Add(start);
            }
            else if (period.EndTime is { } end)
            {
                component.RecurrenceDates.Add(new IcalPeriod(start, Mapped(end)));
            }
            else if (period.Duration is { } duration)
            {
                component.RecurrenceDates.Add(new IcalPeriod(start, duration));
            }
            else
            {
                component.RecurrenceDates.Add(start);
            }
        }
    }
}
