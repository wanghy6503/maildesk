using MailDesk.Core.Calendar;
using NodaTime;
using NodaTime.TimeZones;
using NodaTime.TimeZones.Cldr;

namespace MailDesk.Infrastructure.Calendar.TimeZones;

/// <summary>
/// 事件編輯用的時區：時區資料庫的所有正式名稱（不含別名）、在地化的名稱與位移，以及牆上時間與確切時刻的換算。
/// </summary>
/// <remarks>
/// <para>
/// 在地化的名稱：資料庫的名稱有 Windows 時區的對照時，取 Windows 以介面語言提供的顯示名稱（例如「(UTC+08:00) 台北」），
/// 否則是資料庫的名稱本身。許多資料庫的名稱對應到同一個 Windows 時區（例如歐洲的許多城市），所以選擇器要同時顯示資料庫的名稱。
/// </para>
/// <para>
/// 換算與行事曆的時區層相同：不存在的牆上時間（日光節約時間開始時跳過的一段）往後移到存在的時間，重複的牆上時間取較早的那一次；
/// 位移只能是整數分鐘。查詢接受資料庫中的任何名稱，包括別名與 <c>UTC</c>（既有的事件可能使用它們），清單只列正式名稱。
/// 名稱與對照在第一次使用時建立，之後不變；可以從任何執行緒呼叫。
/// </para>
/// </remarks>
public sealed class CalendarTimeZoneCatalog : ICalendarTimeZones
{
    private readonly Lazy<Catalog> _catalog = new(Catalog.Build, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <param name="time">本機時區的來源（<see cref="TimeProvider.LocalTimeZone"/>）。</param>
    public CalendarTimeZoneCatalog(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        LocalZoneId = LocalIdOf(time.LocalTimeZone);
    }

    /// <inheritdoc/>
    public string LocalZoneId { get; }

    /// <inheritdoc/>
    public IReadOnlyList<CalendarTimeZoneInfo> GetZones(DateTimeOffset at)
    {
        Catalog catalog = _catalog.Value;
        Instant instant = Instant.FromDateTimeOffset(at);
        return [.. catalog.Canonical
            .Select(id => Describe(catalog, id, DateTimeZoneProviders.Tzdb[id], instant))
            .OrderBy(zone => zone.Offset)
            .ThenBy(zone => zone.Id, StringComparer.Ordinal)];
    }

    /// <inheritdoc/>
    public CalendarTimeZoneInfo? Find(string id, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Zone(id) is { } zone ? Describe(_catalog.Value, id, zone, Instant.FromDateTimeOffset(at)) : null;
    }

    /// <inheritdoc/>
    public DateTimeOffset ToInstant(DateTime wall, string zoneId)
    {
        DateTimeZone zone = RequireZone(zoneId);
        return CalendarTimeZoneResolver.Moment(zone.AtLeniently(LocalDateTime.FromDateTime(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified))));
    }

    /// <inheritdoc/>
    public DateTime ToWall(DateTimeOffset instant, string zoneId)
    {
        DateTimeZone zone = RequireZone(zoneId);
        return Instant.FromDateTimeOffset(instant).InZone(zone).LocalDateTime.ToDateTimeUnspecified();
    }

    /// <summary>
    /// 本機時區對應的資料庫名稱：本機時區的識別碼已經是資料庫的名稱時取它的正式名稱，否則以 Windows 名稱的主要對照轉換；
    /// 都不成立時是 <c>UTC</c>。
    /// </summary>
    private static string LocalIdOf(TimeZoneInfo local)
    {
        ArgumentNullException.ThrowIfNull(local);
        TzdbDateTimeZoneSource source = TzdbDateTimeZoneSource.Default;
        if (source.CanonicalIdMap.TryGetValue(local.Id, out string? canonical))
        {
            return canonical;
        }

        return source.WindowsMapping.PrimaryMapping.TryGetValue(local.Id, out string? iana) && source.CanonicalIdMap.TryGetValue(iana, out string? mapped)
            ? mapped
            : "UTC";
    }

    private static DateTimeZone? Zone(string id) => id.Length == 0 ? null : DateTimeZoneProviders.Tzdb.GetZoneOrNull(id);

    private static DateTimeZone RequireZone(string zoneId)
    {
        ArgumentNullException.ThrowIfNull(zoneId);
        return Zone(zoneId) ?? throw new ArgumentException("The time zone is not in the time zone database.", nameof(zoneId));
    }

    private static CalendarTimeZoneInfo Describe(Catalog catalog, string id, DateTimeZone zone, Instant at)
    {
        Offset offset = zone.GetUtcOffset(at);
        return new CalendarTimeZoneInfo(id, catalog.DisplayName(id), TimeSpan.FromMinutes(offset.Seconds / 60));
    }

    /// <summary>正式名稱的清單與 Windows 的顯示名稱。</summary>
    private sealed class Catalog
    {
        private readonly IReadOnlyDictionary<string, string> _canonicalIds;
        private readonly Dictionary<string, string> _displayNames;

        private Catalog(IReadOnlyList<string> canonical, IReadOnlyDictionary<string, string> canonicalIds, Dictionary<string, string> displayNames)
        {
            Canonical = canonical;
            _canonicalIds = canonicalIds;
            _displayNames = displayNames;
        }

        /// <summary>資料庫的正式名稱（別名對應到自己以外的名稱，不在其中）。</summary>
        public IReadOnlyList<string> Canonical { get; }

        public static Catalog Build()
        {
            TzdbDateTimeZoneSource source = TzdbDateTimeZoneSource.Default;
            IDictionary<string, string> canonicalIds = source.CanonicalIdMap;
            List<string> canonical = [.. canonicalIds.Where(pair => string.Equals(pair.Key, pair.Value, StringComparison.Ordinal)).Select(pair => pair.Key)];

            // 對照中的名稱可能是別名（CLDR 有自己的正式名稱），一律換成資料庫的正式名稱；地區專屬的對照與主要的對照指向同一個 Windows 時區
            Dictionary<string, string> windowsIds = new(StringComparer.Ordinal);
            foreach (MapZone map in source.WindowsMapping.MapZones)
            {
                foreach (string tzdbId in map.TzdbIds)
                {
                    if (canonicalIds.TryGetValue(tzdbId, out string? id))
                    {
                        windowsIds.TryAdd(id, map.WindowsId);
                    }
                }
            }

            Dictionary<string, string> displayNames = new(StringComparer.Ordinal);
            Dictionary<string, string?> windowsNames = new(StringComparer.Ordinal);
            foreach ((string id, string windowsId) in windowsIds)
            {
                if (!windowsNames.TryGetValue(windowsId, out string? name))
                {
                    name = WindowsDisplayName(windowsId);
                    windowsNames[windowsId] = name;
                }

                if (name is not null)
                {
                    displayNames[id] = name;
                }
            }

            return new Catalog(canonical, new Dictionary<string, string>(canonicalIds, StringComparer.Ordinal), displayNames);
        }

        /// <summary>名稱（可以是別名）的在地化名稱：正式名稱有 Windows 的顯示名稱時取它，否則是名稱本身。</summary>
        public string DisplayName(string id) =>
            _canonicalIds.TryGetValue(id, out string? canonical) && _displayNames.TryGetValue(canonical, out string? name) ? name : id;

        /// <summary>Windows 的顯示名稱；這台電腦沒有那個時區（較舊的系統）時為 <see langword="null"/>。</summary>
        private static string? WindowsDisplayName(string windowsId)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(windowsId).DisplayName;
            }
            catch (TimeZoneNotFoundException)
            {
                return null;
            }
            catch (InvalidTimeZoneException)
            {
                return null;
            }
        }
    }
}
