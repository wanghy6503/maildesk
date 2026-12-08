using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using Microsoft.Extensions.Logging;
using NodaTime;
using NodaTime.TimeZones;

namespace MailDesk.Infrastructure.Calendar.Expansion;

/// <summary>
/// 依時間視窗取得行事曆的發生：從資源來源取得系列跨度與視窗重疊的資源，經展開的快取展開，傳回依開始時刻排序的發生。
/// </summary>
/// <remarks>
/// <para>
/// 行事曆的篩選依行事曆清單：只列出清單中的行事曆，使用者隱藏的除非要求也列出。浮動與全天的時間以 <see cref="TimeProvider.LocalTimeZone"/>
/// 解讀。查詢在背景執行緒上進行，可以取消；一個資源展開失敗只略過那個資源（記錄它的識別碼與例外的種類）。
/// </para>
/// <para>
/// 衝突的檢查只看擁有者是自己、沒有隱藏的行事曆，排除全天、空閒、已取消、我已拒絕的發生與指定的 <c>UID</c>；重疊以半開區間判斷，
/// 背對背的不算。
/// </para>
/// <para>
/// 資源改變或被刪除時移除它的展開並引發 <see cref="Changed"/>；行事曆清單改變（隱藏、顏色、擁有者）時也引發。
/// </para>
/// </remarks>
public sealed partial class CalendarOccurrenceQuery : ICalendarOccurrenceQuery, IDisposable
{
    private readonly ICalendarResourceSource _source;
    private readonly ICalendarDirectory _directory;
    private readonly CalendarExpansionCache _cache;
    private readonly TimeProvider _time;
    private readonly ILogger<CalendarOccurrenceQuery> _logger;

    /// <summary>上一次換算的本機時區（執行緒之間只替換整個參照）。</summary>
    private LocalZone? _zone;

    public CalendarOccurrenceQuery(
        ICalendarResourceSource source,
        ICalendarDirectory directory,
        CalendarExpansionCache cache,
        TimeProvider time,
        ILogger<CalendarOccurrenceQuery> logger)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _source = source;
        _directory = directory;
        _cache = cache;
        _time = time;
        _logger = logger;
        _source.Changed += OnResourcesChanged;
        _directory.Changed += OnDirectoryChanged;
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public Task<IReadOnlyList<CalendarOccurrence>> GetOccurrencesAsync(CalendarWindow window, CalendarOccurrenceFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        HashSet<CalendarId>? wanted = filter.Calendars is null ? null : [.. filter.Calendars];
        return Task.Run(
            () => QueryAsync(window, calendar => (wanted is null || wanted.Contains(calendar.Id)) && (filter.IncludeHidden || !calendar.IsHidden), cancellationToken),
            cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<CalendarOccurrence>> FindConflictsAsync(CalendarWindow slot, CalendarConflictCriteria criteria, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        return Task.Run(
            async () =>
            {
                IReadOnlyList<CalendarOccurrence> occurrences = await QueryAsync(
                    slot,
                    calendar => calendar.Ownership == CalendarOwnership.Mine && !calendar.IsHidden,
                    cancellationToken).ConfigureAwait(false);
                return (IReadOnlyList<CalendarOccurrence>)[.. occurrences.Where(occurrence => IsConflict(occurrence, slot, criteria))];
            },
            cancellationToken);
    }

    public void Dispose()
    {
        _source.Changed -= OnResourcesChanged;
        _directory.Changed -= OnDirectoryChanged;
    }

    private static bool IsConflict(CalendarOccurrence occurrence, CalendarWindow slot, CalendarConflictCriteria criteria) =>
        occurrence.StartsAt < slot.End
        && occurrence.EndsAt > slot.Start
        && !occurrence.IsAllDay
        && occurrence.Transparency != CalendarTransparency.Free
        && occurrence.Status != CalendarEventStatus.Cancelled
        && occurrence.MyParticipation != InviteParticipation.Declined
        && !string.Equals(occurrence.Uid, criteria.ExcludedUid, StringComparison.Ordinal);

    private async Task<IReadOnlyList<CalendarOccurrence>> QueryAsync(CalendarWindow window, Func<CalendarInfo, bool> include, CancellationToken cancellationToken)
    {
        if (window.End <= window.Start)
        {
            return [];
        }

        IReadOnlyList<CalendarInfo> calendars = await _directory.GetCalendarsAsync(cancellationToken).ConfigureAwait(false);
        HashSet<CalendarId> selected = [.. calendars.Where(include).Select(calendar => calendar.Id)];
        if (selected.Count == 0)
        {
            return [];
        }

        IReadOnlyList<CalendarResourceSnapshot> resources = await _source.GetOverlappingAsync(window, selected, cancellationToken).ConfigureAwait(false);
        DateTimeZone zone = CurrentZone();
        List<CalendarOccurrence> occurrences = [];
        foreach (CalendarResourceSnapshot resource in resources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!selected.Contains(resource.Calendar))
            {
                continue;
            }

            try
            {
                occurrences.AddRange(_cache.GetOccurrences(resource, window, zone, cancellationToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // 一個資源的失敗不影響其他資源；不記錄原文與例外的訊息（可能含有內容）
                ExpansionFailed(_logger, resource.Id.Value, exception.GetType().Name);
            }
        }

        occurrences.Sort(CalendarResourceExpander.Compare);
        return occurrences;
    }

    /// <summary>本機時區換成 NodaTime 的時區；同一個時區只換算一次。</summary>
    private DateTimeZone CurrentZone()
    {
        TimeZoneInfo info = _time.LocalTimeZone;
        LocalZone? cached = _zone;
        if (cached is not null && ReferenceEquals(cached.Info, info))
        {
            return cached.Zone;
        }

        var zone = new LocalZone(info, BclDateTimeZone.FromTimeZoneInfo(info));
        _zone = zone;
        return zone.Zone;
    }

    private void OnResourcesChanged(object? sender, CalendarResourcesChangedEventArgs e)
    {
        _cache.Invalidate(e.Resources);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnDirectoryChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar resource {Resource} could not be expanded ({Failure}); it is left out")]
    private static partial void ExpansionFailed(ILogger logger, long resource, string failure);

    private sealed record LocalZone(TimeZoneInfo Info, DateTimeZone Zone);
}
