using Ical.Net;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;

namespace MailDesk.Infrastructure.Calendar.Expansion;

/// <summary>一個資源的展開共用的工作量上限：每評估一段規則就扣掉估計的工作量，用完之後不再評估。</summary>
/// <param name="units">工作量的單位數；一個單位大約是 Ical.Net 產生或檢查一個候選日期的時間。</param>
internal sealed class ExpansionBudget(double units)
{
    /// <summary>
    /// 一個資源的展開可以使用的工作量：大約數百毫秒。最簡單的規則（沒有 <c>COUNT</c>）快速前進 200,000 次增量之後仍然付得起視窗中的評估；
    /// 從很久以前逐一走到視窗的 <c>COUNT</c> 規則付得起十萬次以上的增量（每天的約兩百七十年、每小時的約十七年）。
    /// </summary>
    public const double PerResource = 300_000;

    public double Remaining { get; private set; } = units;

    public bool TryCharge(double amount)
    {
        if (amount > Remaining)
        {
            return false;
        }

        Remaining -= amount;
        return true;
    }

    public void Exhaust() => Remaining = 0;
}

/// <summary>規則的評估停止的原因。</summary>
internal enum RuleStop
{
    /// <summary>到了要求的範圍的結束。</summary>
    RangeEnd,

    /// <summary>規則本身結束了（<c>COUNT</c> 用完、過了 <c>UNTIL</c>，或超出可以表示的日期）。</summary>
    Exhausted,

    /// <summary>因為上限而提早停止：增量的估計、工作量、連續不符合的增量、日期數量，或規則無法評估。</summary>
    Limited,
}

/// <summary>評估的結果：範圍中的牆上時間（遞增），與停止的原因。</summary>
internal sealed record RuleSlots(List<DateTime> Walls, RuleStop Stop);

/// <summary>
/// 以 Ical.Net 的規則評估產生一個 <c>RRULE</c> 在一段牆上時間中的日期。
/// </summary>
/// <remarks>
/// <para>
/// 規則一律以浮動的牆上時間評估（開始時間不帶時區），由呼叫端再依系列的時區換成確切的時刻：iCalendar 的重複規則本來就是在
/// 本地時間上展開，不存在或重複的本地時間再依時區解讀。Ical.Net 以帶時區的值評估時以確切的時間加減小時：每小時的規則遇到
/// 日光節約時間結束的那一小時會一直停在同一個牆上時間而不會結束，日光節約時間開始的那一天以 <c>BYHOUR</c> 展開的時間也會差一小時；
/// 以浮動時間評估沒有這些問題，也不需要查任何時區，檔內自訂的時區名稱不會讓評估擲出例外。
/// </para>
/// <para>
/// 輸入是不可信的，評估受這些上限約束（任何規則都在有限的步數內結束）：
/// 以「從開始到範圍結束的跨度 ÷ 頻率 × 間隔」估計增量的次數，超過 200,000 次的只評估到第 200,000 次為止；
/// 以規則的 <c>BY</c> 部分估計每次增量的工作量，扣除資源共用的工作量上限（<see cref="ExpansionBudget"/>），不夠的只評估付得起的部分；
/// 把評估的期限（<c>UNTIL</c>）設在範圍的結束，Ical.Net 不會走到範圍之外；連續不符合的增量上限 1,000 次。
/// <c>BY</c> 部分的重複值先去掉：它們不改變規則的意義，卻會讓 Ical.Net 產生重複的候選並把它們算進 <c>COUNT</c>。
/// </para>
/// </remarks>
internal sealed class RuleEvaluation
{
    /// <summary>估計的增量次數的上限。</summary>
    public const int MaxIncrements = 200_000;

    /// <summary>連續不符合的增量的上限。</summary>
    public const int MaxUnmatchedIncrements = 1_000;

    /// <summary>Ical.Net 可以處理的最早與最晚的牆上時間（留一點餘裕給增量的運算）。</summary>
    public static readonly DateTime MinWall = new(2, 1, 1);

    public static readonly DateTime MaxWall = new(9998, 12, 31);

    private static readonly EvaluationOptions Options = new() { MaxUnmatchedIncrementsLimit = MaxUnmatchedIncrements };

    private readonly RecurrenceRule _rule;
    private readonly CalDateTime _seed;
    private readonly DateTime _start;
    private readonly DateTime? _until;
    private readonly long _stepTicks;
    private readonly double _workPerIncrement;
    private readonly double _datesPerIncrement;
    private readonly bool _singlePeriod;

    private RuleEvaluation(RecurrenceRule rule, CalDateTime seed, DateTime start, DateTime? until, long stepTicks, bool singlePeriod, (double Work, double Dates) perIncrement)
    {
        _rule = rule;
        _seed = seed;
        _start = start;
        _until = until;
        _stepTicks = stepTicks;
        _singlePeriod = singlePeriod;
        (_workPerIncrement, _datesPerIncrement) = perIncrement;
    }

    /// <summary>以秒或分鐘重複（只展開第一次發生）。</summary>
    public bool IsTooFrequent => _rule.Frequency < FrequencyType.Hourly;

    /// <summary>
    /// 規則有結束，而且在增量的上限內走得完：<c>UNTIL</c> 在上限之內，或 <c>COUNT</c> 不超過上限內最多能產生的日期數。
    /// </summary>
    public bool CanFinish =>
        (_until is { } until && Increments(_start, until) <= MaxIncrements)
        || (_rule.Count is { } count && count <= (MaxIncrements * _datesPerIncrement) + 1);

    /// <summary>
    /// 準備評估一個規則。<paramref name="start"/> 是系列開始的牆上時間（全天的系列是午夜），<paramref name="until"/> 是規則的
    /// <c>UNTIL</c> 換成系列的牆上時間（含）；沒有時為 <see langword="null"/>。規則無法評估（間隔不是正數）時為 <see langword="null"/>。
    /// </summary>
    public static RuleEvaluation? Create(RecurrenceRule rule, DateTime start, bool hasTime, DateTime? until)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Interval < 1 || start < MinWall || start > MaxWall)
        {
            return null;
        }

        // 一次增量就超出可以表示的範圍時只有第一個週期有日期。Ical.Net 以 32 位元整數計算一次增量的天數（週乘以 7），
        // 間隔很大時溢位、往回走而永遠不會前進；所以間隔限制在剛好超出範圍的值（意義相同），評估時也不快速前進
        long unit = StepTicks(rule.Frequency);
        long range = (MaxWall - MinWall).Ticks;
        int interval = (int)Math.Min(rule.Interval, (range / unit) + 1);
        var copy = new RecurrenceRule(rule.Frequency, interval)
        {
            Count = rule.Count,
            FirstDayOfWeek = rule.FirstDayOfWeek,
            BySecond = [.. rule.BySecond.Distinct()],
            ByMinute = [.. rule.ByMinute.Distinct()],
            ByHour = [.. rule.ByHour.Distinct()],
            ByDay = [.. rule.ByDay.DistinctBy(day => (day.DayOfWeek, day.Offset))],
            ByMonthDay = [.. rule.ByMonthDay.Distinct()],
            ByYearDay = [.. rule.ByYearDay.Distinct()],
            ByWeekNo = [.. rule.ByWeekNo.Distinct()],
            ByMonth = [.. rule.ByMonth.Distinct()],
            BySetPosition = [.. rule.BySetPosition.Distinct()],
        };
        CalDateTime seed = hasTime ? new CalDateTime(start, null, true) : new CalDateTime(DateOnly.FromDateTime(start));
        return new RuleEvaluation(copy, seed, start, until, unit * interval, unit * interval >= range, WorkPerIncrement(copy, hasTime));
    }

    /// <summary>
    /// 牆上時間在 [<paramref name="from"/>, <paramref name="to"/>) 中的日期，遞增。不早於 <paramref name="countFrom"/> 的日期超過
    /// <paramref name="maxWalls"/> 個時停止（標示為受限）；更早的不計入，但仍然傳回（長的事件可能延伸到之後）。
    /// </summary>
    public RuleSlots Evaluate(DateTime from, DateTime to, int maxWalls, DateTime countFrom, ExpansionBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(budget);
        List<DateTime> walls = [];
        if (_rule.Count is < 1 || (_until is { } until && until < from))
        {
            return new RuleSlots(walls, RuleStop.Exhausted);
        }

        // 有 UNTIL 的規則不會超過它，估計只算到那裡
        from = Max(from, _start);
        to = Min(to, _until is { } last && last < MaxWall.AddDays(-1) ? last.AddDays(1) : MaxWall);
        if (to <= from)
        {
            return new RuleSlots(walls, RuleStop.RangeEnd);
        }

        // 增量次數的估計：從開始到範圍的結束；上限在範圍開始之前時不評估（也不扣工作量）
        double total = Increments(_start, to);
        DateTime end = total > MaxIncrements ? Advance(_start, MaxIncrements) : to;
        if (end <= from)
        {
            return new RuleSlots(walls, RuleStop.Limited);
        }

        // 工作量：有 COUNT 的從開始逐一走到範圍；沒有的先快速前進到範圍的開始（每次增量一個單位），範圍中的增量才產生候選
        bool counted = _rule.Count is not null;
        double before = counted ? 0 : Math.Min(Increments(_start, from), MaxIncrements);
        double inside = Math.Min(Increments(_start, end), MaxIncrements) - before + 2;
        double cost = counted ? (before + inside) * _workPerIncrement : before + (inside * _workPerIncrement);
        if (!budget.TryCharge(cost))
        {
            // 只評估付得起的部分（從開始算的增量次數）；連範圍中的一次都付不起時不評估，也不扣工作量（留給同一個資源的其他規則）
            double remaining = budget.Remaining;
            double affordable = counted
                ? Math.Floor(remaining / _workPerIncrement) - 1
                : remaining < before ? 0 : before + Math.Floor((remaining - before) / _workPerIncrement) - 1;
            if (affordable < 1 || Advance(_start, affordable) <= from)
            {
                return new RuleSlots(walls, RuleStop.Limited);
            }

            budget.Exhaust();
            end = Min(end, Advance(_start, affordable));
        }

        if (end <= from)
        {
            return new RuleSlots(walls, end < to ? RuleStop.Limited : RuleStop.RangeEnd);
        }

        // 評估的期限：規則本身的 UNTIL 與範圍的結束中較早的一個；Ical.Net 在期限之後一天內停止尋找
        bool ownEnd = _until is { } own && own <= end;
        _rule.Until = new CalDateTime(ownEnd ? _until!.Value : end, null, true);
        CalDateTime? periodStart = counted || _singlePeriod || from <= _start ? null : new CalDateTime(from, null, true);
        int limit = _rule.Count ?? int.MaxValue;
        int yielded = 0;
        int counting = 0;
        try
        {
            foreach (Period period in new RecurrencePatternEvaluator(_rule).Evaluate(_seed, periodStart, Options))
            {
                if ((yielded & 0x3FF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                DateTime wall = period.StartTime.Value;
                yielded++;

                // 開始的時間一律算作第一次發生：它不符合規則時，COUNT 中屬於規則的少一次
                if (counted && yielded == 1 && wall != _start)
                {
                    limit--;
                }

                if (yielded > limit)
                {
                    return new RuleSlots(walls, RuleStop.Exhausted);
                }

                if (wall >= end)
                {
                    return new RuleSlots(walls, end < to ? RuleStop.Limited : RuleStop.RangeEnd);
                }

                if (wall < from)
                {
                    continue;
                }

                walls.Add(wall);
                if (wall >= countFrom && ++counting > maxWalls)
                {
                    return new RuleSlots(walls, RuleStop.Limited);
                }
            }
        }
        catch (EvaluationLimitExceededException)
        {
            return new RuleSlots(walls, RuleStop.Limited);
        }
        catch (EvaluationOutOfRangeException)
        {
            return new RuleSlots(walls, RuleStop.Exhausted);
        }
        catch (Exception exception) when (exception is EvaluationException or ArgumentException or InvalidOperationException or OverflowException or FormatException)
        {
            return new RuleSlots(walls, RuleStop.Limited);
        }

        // 列舉自然結束：COUNT 用完或過了規則本身的 UNTIL 是規則結束；否則是到了評估的期限
        bool exhausted = ownEnd || (counted && yielded >= limit);
        return new RuleSlots(walls, exhausted ? RuleStop.Exhausted : end < to ? RuleStop.Limited : RuleStop.RangeEnd);
    }

    /// <summary>
    /// 每次增量的工作量（Ical.Net 產生與檢查的候選日期數量的上限）與產生的日期數量的上限：依 iCalendar 重複規則的展開與限制表，模擬 Ical.Net 逐一套用
    /// <c>BY</c> 部分時每一步的數量；限制的步驟以檢查的次數計算。空的清單由開始的時間補上一個值（與 Ical.Net 相同）。
    /// </summary>
    private static (double Work, double Dates) WorkPerIncrement(RecurrenceRule rule, bool hasTime)
    {
        FrequencyType frequency = rule.Frequency;
        int second = hasTime ? Defaulted(rule.BySecond.Count, frequency > FrequencyType.Secondly) : 1;
        int minute = hasTime ? Defaulted(rule.ByMinute.Count, frequency > FrequencyType.Minutely) : 1;
        int hour = hasTime ? Defaulted(rule.ByHour.Count, frequency > FrequencyType.Hourly) : 1;
        int day = rule.ByDay.Count;
        int monthDay = rule.ByMonthDay.Count;
        int yearDay = rule.ByYearDay.Count;
        int weekNo = rule.ByWeekNo.Count;
        int month = rule.ByMonth.Count;
        bool ordinals = rule.ByDay.Any(item => item.Offset is not null);
        if (day == 0)
        {
            day = frequency == FrequencyType.Weekly || (weekNo > 0 && monthDay == 0 && yearDay == 0) ? 1 : 0;
            monthDay = frequency > FrequencyType.Weekly && weekNo == 0 && yearDay == 0 && monthDay == 0 ? 1 : monthDay;
            month = frequency > FrequencyType.Monthly && weekNo == 0 && yearDay == 0 && month == 0 ? 1 : month;
        }

        // 每一個部分：展開（true）、限制（false）、不適用（null），依頻率；月與年的 BYDAY 在有 BYMONTHDAY 或 BYYEARDAY 時是限制
        bool?[] parts = frequency switch
        {
            FrequencyType.Secondly => [false, null, false, false, false, false, false, false],
            FrequencyType.Minutely => [false, null, false, false, false, false, false, true],
            FrequencyType.Hourly => [false, null, false, false, false, false, true, true],
            FrequencyType.Daily => [false, null, null, false, false, true, true, true],
            FrequencyType.Weekly => [false, null, null, null, true, true, true, true],
            FrequencyType.Monthly => [false, null, null, true, monthDay == 0 && yearDay == 0, true, true, true],
            _ => [true, true, true, true, monthDay == 0 && yearDay == 0, true, true, true],
        };

        double count = 1;
        double work = 0;
        bool expanded = false;
        Step(parts[0], month);
        if (parts[1] is not null && weekNo > 0)
        {
            count *= weekNo * 7;
            expanded = true;
            work += 2 * count;
        }

        Step(parts[2], yearDay, once: true);
        Step(parts[3], monthDay, once: true);
        if (parts[4] is { } days && day > 0)
        {
            // 一個星期幾在範圍中對應的日期數：週 1、月 5、年 53
            int perDay = frequency is FrequencyType.Daily or FrequencyType.Weekly || weekNo > 0 ? 1 : frequency == FrequencyType.Monthly || month > 0 ? 5 : 53;
            if (days && !expanded)
            {
                count *= day * perDay;
                expanded = true;
                work += count;
            }
            else
            {
                work += count * day * (ordinals ? perDay : 1);
            }
        }

        Step(parts[5], hour);
        Step(parts[6], minute);
        Step(parts[7], second);
        if (rule.BySetPosition.Count > 0)
        {
            work += count;
        }

        return (Math.Max(1, work), count);

        void Step(bool? part, int size, bool once = false)
        {
            if (part is not { } expand || size == 0)
            {
                return;
            }

            if (expand && !(once && expanded))
            {
                count *= size;
                expanded |= once;
                work += count;
            }
            else
            {
                work += count * (once ? size : 1);
            }
        }
    }

    private static int Defaulted(int count, bool filled) => count == 0 && filled ? 1 : count;

    /// <summary>一次增量的長度（取最短的月與年，估計的次數只會偏多）。</summary>
    private static long StepTicks(FrequencyType frequency) => frequency switch
    {
        FrequencyType.Secondly => TimeSpan.TicksPerSecond,
        FrequencyType.Minutely => TimeSpan.TicksPerMinute,
        FrequencyType.Hourly => TimeSpan.TicksPerHour,
        FrequencyType.Daily => TimeSpan.TicksPerDay,
        FrequencyType.Weekly => 7 * TimeSpan.TicksPerDay,
        FrequencyType.Monthly => 28 * TimeSpan.TicksPerDay,
        _ => 365 * TimeSpan.TicksPerDay,
    };

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private double Increments(DateTime from, DateTime to) => to <= from ? 0 : Math.Ceiling((double)(to - from).Ticks / _stepTicks);

    private DateTime Advance(DateTime from, double increments)
    {
        double ticks = increments * _stepTicks;
        return ticks >= (MaxWall - from).Ticks ? MaxWall : from.AddTicks((long)ticks);
    }
}
