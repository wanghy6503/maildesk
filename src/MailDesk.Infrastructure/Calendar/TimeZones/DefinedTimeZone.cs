using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using NodaTime;
using NodaTime.TimeZones;
using IcalPeriod = Ical.Net.DataTypes.Period;

namespace MailDesk.Infrastructure.Calendar.TimeZones;

/// <summary>
/// 由檔內 <c>VTIMEZONE</c> 的觀測規則（<c>STANDARD</c>、<c>DAYLIGHT</c>）建立的時區。
/// </summary>
/// <remarks>
/// 每個觀測的開始時刻（onset）是 <c>DTSTART</c>、每個 <c>RDATE</c>，以及每年的 <c>RRULE</c> 產生的日期；開始時刻的牆上時間以
/// 開始之前的位移（<c>TZOFFSETFROM</c>）換算。某個時刻的位移是開始時刻不晚於它的觀測中最晚開始的那一個的 <c>TZOFFSETTO</c>；
/// 比所有開始時刻都早時用最早的觀測的 <c>TZOFFSETFROM</c>。
/// <para>
/// 檔案是不可信的輸入：只處理每年一次的規則（日光節約的規則都是這種：某月的第幾個星期幾、最後一個星期幾、某天之後的第一個星期幾、
/// 固定的日期），其他規則只以 <c>DTSTART</c> 與 <c>RDATE</c> 計算；觀測與日期的數量有上限；任何時刻的計算只看少數幾個年度，
/// 所以 <c>DTSTART</c> 在 1601 年、規則沒有結束也立即完成。
/// </para>
/// </remarks>
internal sealed class DefinedTimeZone : DateTimeZone
{
    /// <summary>合成的識別碼的前置字串：不是任何 IANA 名稱，也不會與資料庫的名稱混淆。</summary>
    public const string IdPrefix = "X-MailDesk-";

    private const int MaxObservances = 100;

    private const int MaxDatesPerObservance = 1_000;

    /// <summary>每年的規則找前後的開始時刻時最多看幾個年度（有些年度沒有那一天，例如第 5 個星期日）。</summary>
    private const int MaxYearProbes = 8;

    /// <summary>位移的合理範圍；超過的觀測不採用。</summary>
    private static readonly TimeSpan OffsetLimit = TimeSpan.FromHours(18);

    private readonly Observance[] _observances;

    private readonly Observance _first;

    private DefinedTimeZone(string id, Observance[] observances, Observance first)
        : base(id, false, observances.Min(item => Offset.Min(item.From, item.To)), observances.Max(item => Offset.Max(item.From, item.To)))
    {
        _observances = observances;
        _first = first;
    }

    /// <summary>
    /// 把 <c>VTIMEZONE</c> 轉成時區：沒有可以使用的觀測時為 <see langword="null"/>；所有觀測的位移都相同時是固定位移的時區；
    /// 否則是以觀測規則計算的時區，識別碼由規則的內容雜湊而成，所以內容相同的定義得到同一個識別碼。
    /// </summary>
    public static DateTimeZone? From(VTimeZone component)
    {
        ArgumentNullException.ThrowIfNull(component);
        List<Observance> observances = [];
        foreach (VTimeZoneInfo info in component.TimeZoneInfos.Take(MaxObservances))
        {
            if (Observance.Read(info) is { } observance)
            {
                observances.Add(observance);
            }
        }

        if (observances.Count == 0)
        {
            return null;
        }

        if (observances.All(item => item.To == observances[0].To))
        {
            return ForOffset(observances[0].To);
        }

        Observance first = observances.MinBy(item => item.Earliest(Instant.MinValue) ?? Instant.MaxValue)!;
        return new DefinedTimeZone(IdPrefix + Hash(observances), [.. observances], first);
    }

    /// <inheritdoc/>
    public override ZoneInterval GetZoneInterval(Instant instant)
    {
        Observance? current = null;
        Instant? start = null;
        Instant? end = null;
        foreach (Observance observance in _observances)
        {
            if (observance.Latest(instant) is { } onset && (start is null || onset > start))
            {
                start = onset;
                current = observance;
            }

            if (observance.Earliest(instant) is { } next && (end is null || next < end))
            {
                end = next;
            }
        }

        return current is null
            ? new ZoneInterval(_first.Name ?? Id, null, end, _first.From, Offset.Zero)
            : new ZoneInterval(current.Name ?? Id, start, end, current.To, current.Savings);
    }

    private static string Hash(List<Observance> observances)
    {
        var canonical = new StringBuilder();
        foreach (Observance observance in observances)
        {
            observance.Describe(canonical);
            canonical.Append('\n');
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexStringLower(hash, 0, 8);
    }

    private static bool IsUsable(TimeSpan offset) => offset.Duration() < OffsetLimit && offset.Ticks % TimeSpan.TicksPerSecond == 0;

    /// <summary>某一年中的那一天。</summary>
    /// <param name="Weekday">星期幾；固定日期時為 <see langword="null"/>。</param>
    /// <param name="Ordinal">第幾個星期幾（負數由月底倒數）；0 表示 <paramref name="MonthDays"/> 中第一個是那個星期幾的日子。</param>
    /// <param name="MonthDays">候選的日子（負數由月底倒數），由小到大；固定日期時只有一個。</param>
    private sealed record DaySelector(IsoDayOfWeek? Weekday, int Ordinal, IReadOnlyList<int> MonthDays)
    {
        public LocalDate? In(int year, int month)
        {
            int days = CalendarSystem.Iso.GetDaysInMonth(year, month);
            if (Weekday is not { } weekday)
            {
                int day = MonthDays[0] > 0 ? MonthDays[0] : days + MonthDays[0] + 1;
                return day >= 1 && day <= days ? new LocalDate(year, month, day) : null;
            }

            if (Ordinal > 0)
            {
                int first = 1 + (((int)weekday - (int)new LocalDate(year, month, 1).DayOfWeek + 7) % 7);
                int day = first + ((Ordinal - 1) * 7);
                return day <= days ? new LocalDate(year, month, day) : null;
            }

            if (Ordinal < 0)
            {
                int last = days - (((int)new LocalDate(year, month, days).DayOfWeek - (int)weekday + 7) % 7);
                int day = last + ((Ordinal + 1) * 7);
                return day >= 1 ? new LocalDate(year, month, day) : null;
            }

            foreach (int candidate in MonthDays.Select(item => item > 0 ? item : days + item + 1).Order())
            {
                if (candidate >= 1 && candidate <= days && new LocalDate(year, month, candidate).DayOfWeek == weekday)
                {
                    return new LocalDate(year, month, candidate);
                }
            }

            return null;
        }

        public override string ToString() =>
            string.Create(CultureInfo.InvariantCulture, $"{Weekday}:{Ordinal}:{string.Join(',', MonthDays)}");
    }

    /// <summary>每年一次的規則：第 k 次在 <c>FirstYear + k × Interval</c> 年。</summary>
    private sealed class YearlyRule
    {
        private static readonly Instant FirstSupported = Instant.FromUtc(2, 1, 1, 0, 0);

        private static readonly Instant LastSupported = Instant.FromUtc(9997, 12, 31, 0, 0);

        private readonly LocalDateTime _start;
        private readonly Offset _from;
        private readonly int _interval;
        private readonly int _month;
        private readonly DaySelector _day;
        private readonly Instant? _until;
        private readonly long? _lastIndex;

        private YearlyRule(LocalDateTime start, Offset from, int interval, int month, DaySelector day, Instant? until, long? lastIndex)
        {
            _start = start;
            _from = from;
            _interval = interval;
            _month = month;
            _day = day;
            _until = until;
            _lastIndex = lastIndex;
        }

        /// <summary>規則是可以處理的每年規則時建立；否則為 <see langword="null"/>（觀測只以 <c>DTSTART</c> 與 <c>RDATE</c> 計算）。</summary>
        public static YearlyRule? From(RecurrenceRule? rule, LocalDateTime start, Offset from)
        {
            if (rule is not { Frequency: FrequencyType.Yearly }
                || rule.BySecond.Count > 0 || rule.ByMinute.Count > 0 || rule.ByHour.Count > 0 || rule.ByYearDay.Count > 0
                || rule.ByWeekNo.Count > 0 || rule.BySetPosition.Count > 0 || rule.ByMonth.Count > 1)
            {
                return null;
            }

            int month = rule.ByMonth.Count == 1 ? rule.ByMonth[0] : start.Month;
            if (month is < 1 or > 12 || rule.ByMonthDay.Any(day => day is 0 or < -31 or > 31) || Day(rule, start) is not { } day)
            {
                return null;
            }

            Instant? until = rule.Until is { } value ? Until(value, from) : null;
            long? lastIndex = rule.Count is { } count ? Math.Max(0, count - 1) : null;
            return new YearlyRule(start, from, Math.Max(1, rule.Interval), month, day, until, lastIndex);
        }

        /// <summary>不晚於 <paramref name="instant"/> 的最後一個開始時刻。</summary>
        public Instant? Latest(Instant instant)
        {
            long high = ((long)YearOf(instant) + 1 - _start.Year) / _interval;
            if (_lastIndex is { } last)
            {
                high = Math.Min(high, last);
            }

            if (_until is { } until)
            {
                high = Math.Min(high, ((long)YearOf(until) + 1 - _start.Year) / _interval);
            }

            for (long index = high; index >= 0 && index > high - MaxYearProbes; index--)
            {
                if (OnsetAt(index) is { } onset && onset <= instant)
                {
                    return onset;
                }
            }

            return null;
        }

        /// <summary>晚於 <paramref name="instant"/> 的第一個開始時刻。</summary>
        public Instant? Earliest(Instant instant)
        {
            long low = Math.Max(0, (long)Math.Ceiling(((double)YearOf(instant) - 1 - _start.Year) / _interval));
            for (long index = low; index < low + MaxYearProbes && (_lastIndex is not { } last || index <= last); index++)
            {
                if (OnsetAt(index) is { } onset && onset > instant)
                {
                    return onset;
                }
            }

            return null;
        }

        public void Describe(StringBuilder text) =>
            text.Append(CultureInfo.InvariantCulture, $"Y{_start.ToDateTimeUnspecified().Ticks}/{_interval}/{_month}/{_day}/{_until?.ToUnixTimeTicks()}/{_lastIndex}");

        private static DaySelector? Day(RecurrenceRule rule, LocalDateTime start)
        {
            if (rule.ByDay.Count == 0)
            {
                return rule.ByMonthDay.Count switch
                {
                    0 => new DaySelector(null, 0, [start.Day]),
                    1 => new DaySelector(null, 0, [rule.ByMonthDay[0]]),
                    _ => null,
                };
            }

            if (rule.ByDay.Count > 1)
            {
                return null;
            }

            WeekDay weekday = rule.ByDay[0];
            IsoDayOfWeek day = weekday.DayOfWeek == DayOfWeek.Sunday ? IsoDayOfWeek.Sunday : (IsoDayOfWeek)(int)weekday.DayOfWeek;
            int ordinal = weekday.Offset ?? 0;
            if (ordinal != 0 && Math.Abs(ordinal) <= 5 && rule.ByMonthDay.Count == 0)
            {
                return new DaySelector(day, ordinal, []);
            }

            return ordinal == 0 && rule.ByMonthDay.Count > 0 ? new DaySelector(day, 0, [.. rule.ByMonthDay.Order()]) : null;
        }

        private static Instant Until(CalDateTime value, Offset from)
        {
            if (value.IsUtc)
            {
                return Instant.FromDateTimeUtc(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc));
            }

            // 日期的期限包含那一整天
            return value.HasTime
                ? LocalDateTime.FromDateTime(value.Value).WithOffset(from).ToInstant()
                : LocalDate.FromDateOnly(value.Date).PlusDays(1).AtMidnight().WithOffset(from).ToInstant() - NodaTime.Duration.Epsilon;
        }

        private static int YearOf(Instant instant) =>
            instant < FirstSupported ? 1 : instant > LastSupported ? 9998 : instant.InUtc().Year;

        private Instant? OnsetAt(long index)
        {
            long year = _start.Year + (index * _interval);
            if (year < 1 || year > 9998 || _day.In((int)year, _month) is not { } date)
            {
                return null;
            }

            LocalDateTime local = date + _start.TimeOfDay;
            if (local <= _start)
            {
                return null;
            }

            Instant onset = local.WithOffset(_from).ToInstant();
            return _until is { } until && onset > until ? null : onset;
        }
    }

    /// <summary>一個觀測（<c>STANDARD</c> 或 <c>DAYLIGHT</c>）。</summary>
    private sealed class Observance
    {
        private readonly Instant[] _dates;
        private readonly YearlyRule? _rule;
        private readonly bool _isDaylight;

        private Observance(Offset from, Offset to, bool isDaylight, string? name, Instant[] dates, YearlyRule? rule)
        {
            From = from;
            To = to;
            _isDaylight = isDaylight;
            Name = name;
            _dates = dates;
            _rule = rule;
        }

        /// <summary>開始之前的位移。</summary>
        public Offset From { get; }

        /// <summary>這個觀測的位移。</summary>
        public Offset To { get; }

        /// <summary>時區的縮寫（<c>TZNAME</c>）；沒有時為 <see langword="null"/>。</summary>
        public string? Name { get; }

        /// <summary>日光節約時間比標準時間多出的位移。</summary>
        public Offset Savings => _isDaylight && To > From ? To - From : Offset.Zero;

        public static Observance? Read(VTimeZoneInfo info)
        {
            if (info.OffsetTo?.Offset is not { } to || info.DtStart is not { } start)
            {
                return null;
            }

            TimeSpan from = info.OffsetFrom?.Offset ?? to;
            if (!IsUsable(to) || !IsUsable(from))
            {
                return null;
            }

            Offset before = Offset.FromTimeSpan(from);
            LocalDateTime startLocal = LocalDateTime.FromDateTime(start.Value);
            List<Instant> dates = [startLocal.WithOffset(before).ToInstant()];
            foreach (ICalendarProperty property in info.Properties.AllOf("RDATE"))
            {
                foreach (IEnumerable<IcalPeriod> periods in property.Values.OfType<IEnumerable<IcalPeriod>>())
                {
                    foreach (IcalPeriod period in periods.Take(MaxDatesPerObservance - dates.Count + 1))
                    {
                        dates.Add(period.StartTime.IsUtc
                            ? Instant.FromDateTimeUtc(DateTime.SpecifyKind(period.StartTime.Value, DateTimeKind.Utc))
                            : LocalDateTime.FromDateTime(period.StartTime.Value).WithOffset(before).ToInstant());
                    }
                }
            }

            bool isDaylight = string.Equals(info.Name, "DAYLIGHT", StringComparison.OrdinalIgnoreCase);
            string? name = string.IsNullOrWhiteSpace(info.TimeZoneName) ? null : info.TimeZoneName.Trim();
            return new Observance(Offset.FromTimeSpan(from), Offset.FromTimeSpan(to), isDaylight, name, [.. dates.Distinct().Order()], YearlyRule.From(info.RecurrenceRule, startLocal, before));
        }

        public Instant? Latest(Instant instant)
        {
            int index = Array.BinarySearch(_dates, instant);
            int at = index >= 0 ? index : ~index - 1;
            Instant? fixedDate = at >= 0 ? _dates[at] : null;
            Instant? ruled = _rule?.Latest(instant);
            return fixedDate is null ? ruled : ruled is null ? fixedDate : Instant.Max(fixedDate.Value, ruled.Value);
        }

        public Instant? Earliest(Instant instant)
        {
            int index = Array.BinarySearch(_dates, instant);
            int at = index >= 0 ? index + 1 : ~index;
            Instant? fixedDate = at < _dates.Length ? _dates[at] : null;
            Instant? ruled = _rule?.Earliest(instant);
            return fixedDate is null ? ruled : ruled is null ? fixedDate : Instant.Min(fixedDate.Value, ruled.Value);
        }

        public void Describe(StringBuilder text)
        {
            text.Append(CultureInfo.InvariantCulture, $"{(_isDaylight ? 'D' : 'S')}{From.Seconds}>{To.Seconds}|");
            text.AppendJoin(',', _dates.Select(date => date.ToUnixTimeTicks()));
            text.Append('|');
            _rule?.Describe(text);
        }
    }
}
