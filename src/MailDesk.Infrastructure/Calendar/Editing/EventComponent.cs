using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ical.Net.DataTypes;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Infrastructure.Mime;
using NodaTime;
using IcalDuration = Ical.Net.DataTypes.Duration;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>一個 <c>VEVENT</c> 區塊：直接讀取它自己的屬性行（不含提醒等子元件的行）。</summary>
internal sealed class EventComponent(IcalBlock block)
{
    public IcalBlock Block { get; } = block;

    /// <summary><c>UID</c> 的值（還原跳脫，不去掉空白，與程式庫相同）；沒有時為 <see langword="null"/>。</summary>
    public string? Uid => First("UID")?.Value is { } value ? IcalValues.Unescape(value) : null;

    public bool HasRecurrenceId => First("RECURRENCE-ID") is not null;

    /// <summary><c>SEQUENCE</c>；沒有或無法讀取時是 0。</summary>
    public int Sequence => int.TryParse(First("SEQUENCE")?.Value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? Math.Max(0, value) : 0;

    /// <summary>有重複的規則（<c>RRULE</c>）或日期（<c>RDATE</c>）。</summary>
    public bool IsRecurring => Block.Lines.Any(line => line.Is("RRULE") || line.Is("RDATE"));

    public IcalLine? First(string name) => Block.Lines.FirstOrDefault(line => line.Is(name));

    public IEnumerable<IcalLine> All(string name) => Block.Lines.Where(line => line.Is(name));
}

/// <summary>一個事件元件的時間：開始的寫法、開始、結束與例外的識別。</summary>
/// <param name="Form"><c>DTSTART</c> 的寫法。</param>
/// <param name="Start">開始。</param>
/// <param name="End">結束（沒有 <c>DTEND</c> 時以 <c>DURATION</c> 計算，兩者都沒有時計時的等於開始、全天的是隔天）。</param>
/// <param name="RecurrenceId">例外取代的那一次；系列與不重複的事件為 <see langword="null"/>。</param>
/// <param name="IsThisAndFuture">例外帶 <c>RANGE=THISANDFUTURE</c>。</param>
/// <param name="UsesDuration">以 <c>DURATION</c> 而不是 <c>DTEND</c> 表示結束。</param>
internal sealed record ComponentTimes(TimeForm Form, CalendarTime Start, CalendarTime End, CalendarTime? RecurrenceId, bool IsThisAndFuture, bool UsesDuration)
{
    /// <summary>開始的牆上時間（在開始的寫法中）。</summary>
    public DateTime StartWall => Form.Wall(Start, TimeOnly.MinValue);
}

/// <summary>
/// 一份原文中事件元件的讀取：時間經過檔案的時區層（與資源的解析相同的規則），文字欄位的整理與資源的解析相同
/// （標題與地點去掉前後空白，描述是純文字）。
/// </summary>
internal sealed partial class EventReader(CalendarTimeZoneResolver zones)
{
    public CalendarTimeZoneResolver Zones { get; } = zones;

    /// <summary>
    /// 一個日期或日期時間的值：沒有時刻的是日期；帶 <c>Z</c> 的是 UTC（忽略 <c>TZID</c>）；時區可以由檔案的時區層解析的是那個時區中的時刻
    /// （不存在的牆上時間往後移、重複的取較早的一次）；其他是浮動的牆上時間。與時區層讀取程式庫的時間的結果相同，但不必為每個值建立程式庫的物件
    /// （有數千個例外的原文中這是主要的成本）。值無法讀取時為 <see langword="null"/>。
    /// </summary>
    public CalendarTime? TimeOf(string value, string? tzid)
    {
        if (!IcalValues.TryParse(value, out DateTime wall, out bool hasTime, out bool isUtc))
        {
            return null;
        }

        if (!hasTime)
        {
            return CalendarTime.OnDate(DateOnly.FromDateTime(wall));
        }

        if (isUtc)
        {
            return CalendarTime.At(new DateTimeOffset(wall, TimeSpan.Zero));
        }

        return Zones.Resolve(tzid) is { } zone
            ? CalendarTime.At(CalendarTimeZoneResolver.Moment(zone.AtLeniently(LocalDateTime.FromDateTime(wall))))
            : CalendarTime.FloatingAt(wall);
    }

    /// <summary>屬性行的第一個值（<c>DTSTART</c>、<c>RECURRENCE-ID</c> 等）。</summary>
    public CalendarTime? TimeOf(IcalLine line) => line.Value is { } value ? TimeOf(value, ZoneOf(line)) : null;

    /// <summary>
    /// 元件的時間；沒有 <c>DTSTART</c> 或任何時間的值無法讀取時為 <see langword="null"/>（程式庫也無法讀取這樣的原文）。
    /// 結束與資源的解析相同：沒有 <c>DTEND</c> 時以 <c>DURATION</c> 計算（交給時區層），兩者都沒有時計時的等於開始、全天的是隔天；
    /// 結束早於開始（或種類不同）時以開始為準，全天的至少一天。
    /// </summary>
    public ComponentTimes? Times(EventComponent component)
    {
        if (component.First("DTSTART") is not { Value: { } startText } startLine
            || TimeForm.Of(startLine, Zones) is not { } form
            || TimeOf(startLine) is not { } start)
        {
            return null;
        }

        CalendarTime end;
        bool usesDuration = false;
        if (component.First("DTEND") is { } endLine)
        {
            if (endLine.Value is not { } endText || TimeOf(endText, ZoneOf(endLine)) is not { } parsed)
            {
                return null;
            }

            end = EndAfter(start, parsed);
        }
        else if (component.First("DURATION") is { } durationLine)
        {
            if (durationLine.Value is not { } durationText || IcalDuration.Parse(durationText.Trim()) is not { } duration || ValueOf(startText, ZoneOf(startLine)) is not { } value)
            {
                return null;
            }

            end = Zones.EndOf(value, null, duration);
            usesDuration = true;
        }
        else
        {
            end = start.Date is { } day ? CalendarTime.OnDate(day.AddDays(1)) : start;
        }

        CalendarTime? recurrenceId = null;
        bool thisAndFuture = false;
        if (component.First("RECURRENCE-ID") is { } identifier)
        {
            if (TimeOf(identifier) is not { } value)
            {
                return null;
            }

            recurrenceId = value;
            thisAndFuture = IsThisAndFuture(identifier);
        }

        return new ComponentTimes(form, start, end, recurrenceId, thisAndFuture, usesDuration);
    }

    /// <summary>例外的識別帶 <c>RANGE=THISANDFUTURE</c>。</summary>
    public static bool IsThisAndFuture(IcalLine identifier) =>
        identifier.ParameterValues("RANGE").Any(range => string.Equals(range.Trim(), "THISANDFUTURE", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <c>EXDATE</c> 或 <c>RDATE</c> 的每個值（期間取開始）與它所在的行；無法讀取的值略過。
    /// </summary>
    public IEnumerable<(IcalLine Line, CalendarTime Time)> Dates(EventComponent component, string name)
    {
        foreach (IcalLine line in component.All(name))
        {
            string? tzid = ZoneOf(line);
            foreach (string value in (line.Value ?? string.Empty).Split(','))
            {
                int slash = value.IndexOf('/', StringComparison.Ordinal);
                if (TimeOf(slash < 0 ? value : value[..slash], tzid) is { } time)
                {
                    yield return (line, time);
                }
            }
        }
    }

    public static string Summary(EventComponent component) => Text(component.First("SUMMARY")).Trim();

    public static string Location(EventComponent component) => Text(component.First("LOCATION")).Trim();

    public static CalendarTransparency Transparency(EventComponent component) =>
        string.Equals(component.First("TRANSP")?.Value?.Trim(), "TRANSPARENT", StringComparison.OrdinalIgnoreCase) ? CalendarTransparency.Free : CalendarTransparency.Busy;

    /// <summary>
    /// 描述的純文字：含有 HTML 標記時去掉標記；沒有描述而有 HTML 版本（<c>X-ALT-DESC</c>）時以它轉成純文字；換行統一為 LF，超過上限的截斷。
    /// </summary>
    public static string Description(EventComponent component)
    {
        string text = Text(component.First("DESCRIPTION"));
        bool html = HtmlTag().IsMatch(text);
        if (string.IsNullOrWhiteSpace(text)
            && component.First("X-ALT-DESC") is { } alternative
            && alternative.ParameterValues("FMTTYPE").Any(type => type.Contains("html", StringComparison.OrdinalIgnoreCase)))
        {
            text = Text(alternative);
            html = true;
        }

        text = (html ? PlainText(text) : text).ReplaceLineEndings("\n").Trim();
        int limit = CalendarResourceParser.MaxDescriptionLength;
        if (text.Length <= limit)
        {
            return text;
        }

        return text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
    }

    /// <summary>屬性行的 <c>TZID</c> 參數（去掉引號）；沒有時為 <see langword="null"/>。</summary>
    public static string? ZoneOf(IcalLine line) => line.ParameterValues("TZID").FirstOrDefault() is { } tzid && tzid.Trim().Length > 0 ? tzid : null;

    private static string Text(IcalLine? line) => line?.Value is { } value ? IcalValues.Unescape(value) : string.Empty;

    /// <summary>
    /// 有 <c>DTEND</c> 時的結束：全天的事件取結束的日期（晚於開始日時，否則是隔天）；計時的事件取結束，早於開始或種類不同時以開始為準。
    /// </summary>
    private static CalendarTime EndAfter(CalendarTime start, CalendarTime end)
    {
        if (start.Date is { } startDate)
        {
            DateOnly endDate = end.Date ?? DateOnly.FromDateTime(end.Floating ?? end.Instant!.Value.DateTime);
            return CalendarTime.OnDate(endDate > startDate ? endDate : startDate.AddDays(1));
        }

        bool later = (start.Kind, end.Kind) switch
        {
            (CalendarTimeKind.Instant, CalendarTimeKind.Instant) => end.Instant >= start.Instant,
            (CalendarTimeKind.Floating, CalendarTimeKind.Floating) => end.Floating >= start.Floating,
            _ => false,
        };
        return later ? end : start;
    }

    /// <summary>值換成程式庫的時間物件，交給時區層解讀；值無法讀取時為 <see langword="null"/>。</summary>
    private static CalDateTime? ValueOf(string value, string? tzid)
    {
        if (!IcalValues.TryParse(value, out DateTime wall, out bool hasTime, out bool isUtc))
        {
            return null;
        }

        return !hasTime ? new CalDateTime(DateOnly.FromDateTime(wall))
            : isUtc ? new CalDateTime(wall, "UTC", hasTime: true)
            : new CalDateTime(wall, tzid, hasTime: true);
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
