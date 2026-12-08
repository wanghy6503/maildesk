using Ical.Net.CalendarComponents;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Infrastructure.Invites;
using NodaTime;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Calendar.Expansion;

/// <summary>一個資源在一個視窗中的展開。</summary>
/// <param name="Occurrences">與視窗重疊的發生，依開始時刻排序（同時開始的依結束時刻、再依標題）。</param>
/// <param name="Series">每個 <c>UID</c> 的系列展開的完整程度；沒有發生落在視窗中的系列也在其中。</param>
public sealed record CalendarResourceExpansion(IReadOnlyList<CalendarOccurrence> Occurrences, IReadOnlyDictionary<string, CalendarExpansion> Series)
{
    /// <summary>沒有任何發生（資源無法解讀、太大，或視窗是空的）。</summary>
    public static CalendarResourceExpansion Empty { get; } = new([], new Dictionary<string, CalendarExpansion>(StringComparer.Ordinal));
}

/// <summary>
/// 重複事件的展開：一個資源（原文）在一個時間視窗中的每一次發生。
/// </summary>
/// <remarks>
/// <para>
/// 原文先經過整理（見 <see cref="RecurrenceText"/>），事件的欄位由行事曆資源的解析取得，重複規則、<c>RDATE</c> 與 <c>EXDATE</c> 由只含這些內容的
/// 第二份取得，時區由時區層解析（檔內自訂的時區也可以）。規則以 Ical.Net 的規則評估在牆上時間產生日期，例外與
/// <c>RANGE=THISANDFUTURE</c> 由這裡套用（見 <see cref="RecurrenceSeries"/>）。浮動與全天的時間以呼叫端傳入的本機時區解讀，
/// 不讀取系統的設定。
/// </para>
/// <para>
/// 任何輸入都在有限的步數內結束：以秒或分鐘重複的系列只有第一次發生（標示 <see cref="CalendarExpansion.FirstOnly"/>）；
/// 增量的估計超過 200,000 次、工作量用完、連續不符合的增量超過 1,000 次、一個系列在視窗中超過 2,000 次，或規則與日期清單超過上限時，
/// 只有一部分的發生（標示 <see cref="CalendarExpansion.Partial"/>）。整個資源共用一份工作量的上限。
/// </para>
/// </remarks>
public static class CalendarResourceExpander
{
    /// <summary>找下一次發生時往後找的範圍。</summary>
    private static readonly TimeSpan UpcomingHorizon = TimeSpan.FromDays(366);

    /// <summary>
    /// 資源在視窗中的發生。資源無法解讀、超過大小的上限或視窗是空的時沒有任何發生。
    /// </summary>
    /// <param name="resource">資源；以 <see cref="CalendarResourceSnapshot.MyAddresses"/> 找出我的回覆狀態。</param>
    /// <param name="window">時間視窗（半開區間）；長度為零的發生在視窗中時也列出。</param>
    /// <param name="localZone">本機時區：解讀浮動與全天的時間，也是 <see cref="CalendarOccurrence.StartsAt"/> 的位移。</param>
    /// <param name="cancellationToken">取消展開。</param>
    public static CalendarResourceExpansion Expand(CalendarResourceSnapshot resource, CalendarWindow window, DateTimeZone localZone, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(localZone);
        if (window.End <= window.Start || Load(resource.Text, resource.MyAddresses, localZone) is not { } series)
        {
            return CalendarResourceExpansion.Empty;
        }

        var budget = new ExpansionBudget(ExpansionBudget.PerResource);
        List<CalendarOccurrence> occurrences = [];
        Dictionary<string, CalendarExpansion> flags = new(StringComparer.Ordinal);
        foreach (RecurrenceSeries item in series)
        {
            SeriesExpansion expansion = ExpandSeries(item, window, localZone, budget, all: false, cancellationToken);
            flags[item.Uid] = expansion.Expansion;
            occurrences.AddRange(expansion.Occurrences.Select(occurrence => ToOccurrence(resource, item.Uid, occurrence, expansion.Expansion)));
        }

        occurrences.Sort(Compare);
        return new CalendarResourceExpansion(occurrences, flags);
    }

    /// <summary>
    /// 從 <paramref name="now"/> 起的下一次發生（正在進行的也算）：資源中沒有重複的系列時是事件本身（不論已經過去與否）；
    /// 有時是一年內最早的一次。系列已經結束或一年內沒有發生時為 <see langword="null"/>。邀請卡片以它決定邀請的時段。
    /// </summary>
    public static CalendarOccurrence? Upcoming(CalendarResourceSnapshot resource, DateTimeOffset now, DateTimeZone localZone, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(localZone);
        if (Load(resource.Text, resource.MyAddresses, localZone) is not { } series)
        {
            return null;
        }

        var budget = new ExpansionBudget(ExpansionBudget.PerResource);
        bool recurring = series.Any(item => item.IsRecurringSeries);
        var window = new CalendarWindow(now, now + UpcomingHorizon);
        List<CalendarOccurrence> occurrences = [];
        foreach (RecurrenceSeries item in series)
        {
            SeriesExpansion expansion = ExpandSeries(item, window, localZone, budget, all: !recurring, cancellationToken);
            occurrences.AddRange(expansion.Occurrences.Select(occurrence => ToOccurrence(resource, item.Uid, occurrence, expansion.Expansion)));
        }

        occurrences.Sort(Compare);
        return occurrences.Count > 0 ? occurrences[0] : null;
    }

    /// <summary>
    /// 解析原文並建立每個 <c>UID</c> 的系列；無法解讀或太大時為 <see langword="null"/>。
    /// <paramref name="local"/> 用來解讀浮動與全天的系列寫成 UTC 的期限。
    /// </summary>
    internal static List<RecurrenceSeries>? Load(string text, IReadOnlyList<string> myAddresses, DateTimeZone local)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(myAddresses);
        if (text.Length > CalendarResourceParser.MaxLength)
        {
            return null;
        }

        (string parsing, string recurrence) = RecurrenceText.Split(text);
        CalendarParseResult parsed = CalendarResourceParser.Parse(parsing, myAddresses);
        if (parsed.Status != CalendarResourceStatus.Readable)
        {
            return null;
        }

        IcalCalendar? calendar;
        try
        {
            calendar = IcalText.Load(recurrence);
        }
        catch (Exception exception) when (CalendarInviteParser.IsParseFailure(exception))
        {
            return null;
        }

        if (calendar is null)
        {
            return null;
        }

        // 第二份的系列元件與解析的結果依 UID 與檔案中的順序對應（兩者略過同樣的事件：沒有 UID 或沒有開始的）
        var zones = new CalendarTimeZoneResolver(calendar);
        Dictionary<string, Queue<CalendarEvent>> masters = new(StringComparer.Ordinal);
        foreach (CalendarEvent item in calendar.Events)
        {
            if (!string.IsNullOrEmpty(item.Uid) && item.DtStart is not null)
            {
                if (!masters.TryGetValue(item.Uid, out Queue<CalendarEvent>? queue))
                {
                    queue = new Queue<CalendarEvent>();
                    masters[item.Uid] = queue;
                }

                queue.Enqueue(item);
            }
        }

        List<RecurrenceSeries> series = [];
        foreach (CalendarEventGroup group in parsed.Groups)
        {
            masters.TryGetValue(group.Uid, out Queue<CalendarEvent>? queue);
            CalendarEventComponent? master = null;
            CalendarEvent? recurrenceOfMaster = null;
            foreach (CalendarEventComponent component in group.Components)
            {
                if (component.RecurrenceId is not null)
                {
                    continue;
                }

                CalendarEvent? paired = queue is { Count: > 0 } ? queue.Dequeue() : null;

                // 同一個 UID 有多個系列元件（不符合規範）時取序號最大的，序號相同取較後面的
                if (master is null || component.Sequence >= master.Sequence)
                {
                    master = component;
                    recurrenceOfMaster = paired;
                }

            }

            try
            {
                series.Add(RecurrenceSeries.Create(group.Uid, master, recurrenceOfMaster, group.Components.Where(component => component.RecurrenceId is not null), zones, local));
            }
            catch (Exception exception) when (CalendarInviteParser.IsParseFailure(exception))
            {
                // 無法建立的一組（不合理的時間等）與無法解讀的事件一樣略過，不影響同一個資源的其他組
            }
        }

        return series;
    }

    /// <summary>
    /// 展開一個系列；牆上時間或位移超出可以表示的範圍（年份接近 9999 的不合理輸入）時，這個系列沒有發生並標示為只有一部分。
    /// </summary>
    internal static SeriesExpansion ExpandSeries(RecurrenceSeries series, CalendarWindow window, DateTimeZone local, ExpansionBudget budget, bool all, CancellationToken cancellationToken)
    {
        try
        {
            return series.Expand(window, local, budget, all, cancellationToken);
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            return new SeriesExpansion([], CalendarExpansion.Partial, Finite: false);
        }
    }

    private static CalendarOccurrence ToOccurrence(CalendarResourceSnapshot resource, string uid, SeriesOccurrence occurrence, CalendarExpansion expansion) => new()
    {
        Resource = resource.Id,
        Calendar = resource.Calendar,
        Uid = uid,
        RecurrenceId = occurrence.RecurrenceId,
        Start = occurrence.Start,
        End = occurrence.End,
        StartsAt = occurrence.StartsAt,
        EndsAt = occurrence.EndsAt,
        Summary = occurrence.Component.Summary,
        Location = occurrence.Component.Location,
        Status = occurrence.Component.Status,
        Transparency = occurrence.Component.Transparency,
        MyParticipation = occurrence.Component.MyParticipation,
        IsRecurring = occurrence.IsRecurring,
        IsException = occurrence.IsException,
        Expansion = expansion,
        HasUnsyncedChange = resource.HasUnsyncedChange,
    };

    /// <summary>依開始時刻排序，同時開始的依結束時刻、再依標題；其餘依 <c>UID</c> 與資源，讓順序固定。</summary>
    internal static int Compare(CalendarOccurrence a, CalendarOccurrence b)
    {
        int order = a.StartsAt.CompareTo(b.StartsAt);
        order = order != 0 ? order : a.EndsAt.CompareTo(b.EndsAt);
        order = order != 0 ? order : string.CompareOrdinal(a.Summary, b.Summary);
        order = order != 0 ? order : string.CompareOrdinal(a.Uid, b.Uid);
        return order != 0 ? order : a.Resource.Value.CompareTo(b.Resource.Value);
    }
}
