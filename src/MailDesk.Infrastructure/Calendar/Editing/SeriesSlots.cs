using System.Text;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.ICalendar;
using NodaTime;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 以行事曆的展開回答系列的「位置」（每一次發生的識別）：某一次是否在系列中、某段期間中有哪幾次。
/// </summary>
/// <remarks>
/// 展開的輸入是只含時區與系列元件（以及需要時的 <c>THISANDFUTURE</c> 例外）的一份縮小的原文：其他例外不影響位置，
/// 也不必讓每次判斷都讀取整份原文。浮動與全天的時間以 UTC 解讀（引擎沒有本機時區；同一個解讀用在視窗與結果上，所以位置的判斷不受影響）。
/// 展開沿用它的上限：受到上限限制而不完整的結果不用來刪除或計算任何內容（傳回 <see langword="null"/>，由呼叫端保留原文或拒絕）。
/// </remarks>
internal sealed class SeriesSlots
{
    private static readonly DateTimeZone Local = DateTimeZone.Utc;

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private static readonly TimeSpan Chunk = TimeSpan.FromDays(366);

    private static readonly TimeSpan SmallestChunk = TimeSpan.FromHours(1);

    private readonly RecurrenceSeries _series;

    private SeriesSlots(RecurrenceSeries series) => _series = series;

    /// <summary>
    /// 以縮小的原文建立；無法解讀時為 <see langword="null"/>。<paramref name="untilZone"/> 是解讀浮動與全天的系列以 UTC 寫的截止的本機時區
    /// （與檢視的展開相同，系列的最後一次一致）；沒有時是 UTC。位置的判斷本身仍以 UTC 解讀浮動與全天的時間。
    /// </summary>
    public static SeriesSlots? Create(IEnumerable<IcalBlock> zones, IcalBlock series, IEnumerable<IcalBlock>? others = null, DateTimeZone? untilZone = null)
    {
        var text = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:");
        text.Append(CalendarEventEditor.ProductId).Append("\r\n");
        foreach (IcalBlock block in zones.Append(series).Concat(others ?? []))
        {
            block.WriteTo(text);
        }

        text.Append("END:VCALENDAR\r\n");
        // 載入時的時區只用來解讀浮動與全天的系列以 UTC 寫的截止；展開的視窗與結果仍以 UTC 解讀
        return CalendarResourceExpander.Load(text.ToString(), [], untilZone ?? Local) is [var loaded, ..] ? new SeriesSlots(loaded) : null;
    }

    /// <summary>位置在視窗中比較用的時刻：時刻照原樣，全天是那一天的 UTC 午夜，浮動是牆上時間當作 UTC。</summary>
    public static DateTimeOffset Key(CalendarTime time) => time.Kind switch
    {
        CalendarTimeKind.Instant => time.Instant!.Value,
        CalendarTimeKind.Date => new DateTimeOffset(time.Date!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
        _ => new DateTimeOffset(time.Floating!.Value, TimeSpan.Zero),
    };

    /// <summary>
    /// 那一次發生（以識別比對）：不在系列中或被排除時為 <see langword="null"/>。<paramref name="reach"/> 是 <c>THISANDFUTURE</c> 造成的最大位移。
    /// </summary>
    public SeriesOccurrence? Find(CalendarTime slot, TimeSpan reach = default)
    {
        DateTimeOffset key = Key(slot);
        SeriesExpansion expansion = Expand(Shift(key, -(reach + Day)), Shift(key, reach + Day));
        return expansion.Occurrences.FirstOrDefault(occurrence => occurrence.RecurrenceId is { } id && FieldComparison.SameOccurrence(id, slot));
    }

    /// <summary>
    /// 位置在 [<paramref name="from"/>, <paramref name="to"/>) 中的每一次的識別，遞增；<paramref name="stop"/> 為真時提早結束。
    /// 展開受到上限限制而不完整時為 <see langword="null"/>。
    /// </summary>
    public List<CalendarTime>? Members(DateTimeOffset from, DateTimeOffset to, Func<CalendarTime, bool>? stop = null)
    {
        List<CalendarTime> members = [];
        HashSet<DateTimeOffset> seen = [];
        TimeSpan chunk = Chunk;
        DateTimeOffset cursor = from;
        while (cursor < to)
        {
            DateTimeOffset end = to - cursor > chunk ? cursor + chunk : to;
            SeriesExpansion expansion = Expand(cursor, end);
            if (expansion.Occurrences.Count >= RecurrenceSeries.MaxOccurrencesPerWindow)
            {
                if (chunk <= SmallestChunk)
                {
                    return null;
                }

                chunk /= 8;
                continue;
            }

            if (expansion.Expansion != CalendarExpansion.Complete)
            {
                return null;
            }

            foreach (CalendarTime id in expansion.Occurrences.Select(occurrence => occurrence.RecurrenceId).OfType<CalendarTime>().OrderBy(Key))
            {
                DateTimeOffset key = Key(id);
                if (key >= cursor && key < end && seen.Add(key))
                {
                    members.Add(id);
                    if (stop?.Invoke(id) == true)
                    {
                        return members;
                    }
                }
            }

            cursor = end;
        }

        return members;
    }

    private static DateTimeOffset Shift(DateTimeOffset value, TimeSpan span)
    {
        long ticks = value.UtcTicks + span.Ticks;
        return ticks <= DateTimeOffset.MinValue.UtcTicks + TimeSpan.TicksPerDay ? DateTimeOffset.MinValue.AddDays(1)
            : ticks >= DateTimeOffset.MaxValue.UtcTicks - TimeSpan.TicksPerDay ? DateTimeOffset.MaxValue.AddDays(-1)
            : new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    private SeriesExpansion Expand(DateTimeOffset from, DateTimeOffset to) =>
        CalendarResourceExpander.ExpandSeries(_series, new CalendarWindow(from, to), Local, new ExpansionBudget(ExpansionBudget.PerResource), all: false, CancellationToken.None);
}
