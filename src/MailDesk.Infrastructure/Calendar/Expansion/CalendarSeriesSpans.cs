using MailDesk.Core.Calendar;
using NodaTime;

namespace MailDesk.Infrastructure.Calendar.Expansion;

/// <summary>
/// 系列跨度的計算：第一次發生的開始到最後一次發生的結束，由原文在本機計算。
/// </summary>
/// <remarks>
/// <para>
/// 開始是系列中所有可能的開始中最早的：系列的開始、每個 <c>RDATE</c> 與每個例外的開始（例外可以移到開始之前）。
/// 結束只有在規則都有結束（<c>COUNT</c> 或 <c>UNTIL</c>）時計算：展開整個系列（套用 <c>EXDATE</c>、例外與 <c>THISANDFUTURE</c>）取最晚的結束，
/// <c>RDATE</c> 與移到最後一次之後的例外一併計入；有沒有結束的規則，或展開受到上限限制（與檢視的展開相同的增量與工作量上限）時沒有結束。
/// 沒有重複的事件是它自己的開始與結束；沒有系列元件、只有例外時是例外中最早的開始到最晚的結束。
/// </para>
/// <para>
/// 全天與浮動的時間沒有確切的時刻：開始以最早的時區（UTC+14）、結束以最晚的時區（UTC−12）換算，本機時區改變之後保存的跨度仍然涵蓋它們。
/// 跨度只用來篩選範圍查詢，寬一點只會多展開，不會漏掉；時間接近可以表示的範圍兩端（不合理的輸入）時取範圍的兩端。
/// </para>
/// </remarks>
public sealed class CalendarSeriesSpans : ICalendarSeriesSpans
{
    private static readonly TimeSpan EarliestOffset = TimeSpan.FromHours(14);

    private static readonly TimeSpan LatestOffset = TimeSpan.FromHours(-12);

    /// <summary>
    /// 浮動與全天的系列寫成 UTC 的期限換成牆上時間時，以最早的時區換算得到最晚的牆上時間，包含任何本機時區會展開的位置。
    /// </summary>
    private static readonly DateTimeZone LatestWalls = DateTimeZone.ForOffset(Offset.FromHours(14));

    /// <summary>整個系列的視窗（展開所有的發生時不以視窗篩選）。</summary>
    private static readonly CalendarWindow Everything = new(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, CalendarSeriesSpan> Compute(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Dictionary<string, CalendarSeriesSpan> spans = new(StringComparer.Ordinal);

        if (CalendarResourceExpander.Load(text, [], LatestWalls) is not { } series)
        {
            return spans;
        }

        var budget = new ExpansionBudget(ExpansionBudget.PerResource);
        foreach (RecurrenceSeries item in series)
        {
            DateTimeOffset start = item.PossibleStarts().Select(time => InstantOf(time, EarliestOffset)).Min();
            DateTimeOffset? end = null;
            if (!item.IsEndless)
            {
                SeriesExpansion expansion = CalendarResourceExpander.ExpandSeries(item, Everything, LatestWalls, budget, all: true, CancellationToken.None);
                if (expansion.Finite)
                {
                    DateTimeOffset last = expansion.Occurrences.Count == 0 ? start : expansion.Occurrences.Max(occurrence => InstantOf(occurrence.End, LatestOffset));
                    end = last < start ? start : last;
                }
            }

            spans[item.Uid] = new CalendarSeriesSpan(start, end);
        }

        return spans;
    }

    /// <summary>時間的確切時刻（UTC）：計時的照原樣，全天與浮動的以 <paramref name="offset"/> 的時區換算。</summary>
    private static DateTimeOffset InstantOf(CalendarTime time, TimeSpan offset)
    {
        if (time.Instant is { } instant)
        {
            return instant.ToUniversalTime();
        }

        DateTime wall = time.Floating ?? time.Date!.Value.ToDateTime(TimeOnly.MinValue);
        long utc = wall.Ticks - offset.Ticks;
        return utc <= DateTime.MinValue.Ticks ? DateTimeOffset.MinValue
            : utc >= DateTime.MaxValue.Ticks ? DateTimeOffset.MaxValue
            : new DateTimeOffset(utc, TimeSpan.Zero);
    }
}
