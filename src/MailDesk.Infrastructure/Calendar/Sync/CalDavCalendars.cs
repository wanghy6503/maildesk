using System.Globalization;
using System.Xml.Linq;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Calendar.Sync;

/// <summary>
/// 已知供應者的差異：能力描述中伺服器回報不了的部分依供應者決定。不在表中的伺服器取保守的值。
/// </summary>
public enum CalendarProvider
{
    /// <summary>不認得的 CalDAV 伺服器。</summary>
    Generic,

    Google,

    ICloud,

    Yahoo,
}

/// <summary>
/// 把列出集合的回應轉成行事曆：只取支援事件的集合（只支援待辦等其他元件的略過），決定名稱、顏色、擁有者與能力描述。
/// </summary>
public static class CalDavCalendars
{
    /// <summary>Apple 的擴充屬性所在的命名空間（行事曆的顏色）。</summary>
    public static readonly XNamespace Apple = "http://apple.com/ns/ical/";

    public static readonly XName CalendarColor = Apple + "calendar-color";

    public static readonly XName CalendarTimeZone = DavNames.CalDav + "calendar-timezone";

    public static readonly XName Comp = DavNames.CalDav + "comp";

    /// <summary>共用進來的行事曆在伺服器的擴充中帶有的標記（資源類型或屬性）。</summary>
    public static readonly XName Shared = DavNames.CalendarServer + "shared";

    public static readonly XName SharedOwner = DavNames.CalendarServer + "shared-owner";

    public static readonly XName SharedUrl = DavNames.CalendarServer + "shared-url";

    /// <summary>列出行事曆時要取得的屬性。</summary>
    public static IReadOnlyList<XName> Properties { get; } =
    [
        DavNames.ResourceType,
        DavNames.DisplayName,
        DavNames.CalendarDescription,
        CalendarColor,
        CalendarTimeZone,
        DavNames.SupportedCalendarComponentSet,
        DavNames.CurrentUserPrivilegeSet,
        DavNames.Owner,
        DavNames.GetCTag,
        DavNames.SyncToken,
        DavNames.SupportedReportSet,
        SharedUrl,
    ];

    /// <summary>
    /// 能力描述中由供應者決定的部分：伺服器是否代寄邀請、是否套用外部主辦人寄來的更新、副本是否有序號、提醒的上限、
    /// 寫入回覆狀態時是否通知主辦人。其他伺服器以排程寄件匣判斷是否代寄邀請，其餘取保守的值。
    /// </summary>
    public static CalendarCapabilities Capabilities(CalendarProvider provider, bool canWrite, bool hasScheduleOutbox) => provider switch
    {
        CalendarProvider.Google => new(canWrite, ServerSendsInvitations: true, AppliesExternalUpdates: true, CopiesHaveSequence: true, MaxAlarms: 5, NotifiesOrganizerOnAnswer: true),
        CalendarProvider.ICloud => new(canWrite, ServerSendsInvitations: true, AppliesExternalUpdates: false, CopiesHaveSequence: true, MaxAlarms: null, NotifiesOrganizerOnAnswer: false),
        CalendarProvider.Yahoo => new(canWrite, ServerSendsInvitations: hasScheduleOutbox, AppliesExternalUpdates: false, CopiesHaveSequence: true, MaxAlarms: null, NotifiesOrganizerOnAnswer: false),
        _ => CalendarCapabilities.Unknown(canWrite) with { ServerSendsInvitations = hasScheduleOutbox },
    };

    /// <summary>
    /// 把探索的集合轉成行事曆。不支援事件的集合不在結果中。
    /// </summary>
    /// <param name="discovery">探索的結果（主體、首頁與集合）。</param>
    /// <param name="provider">供應者。</param>
    /// <param name="accountAddress">帳號的位址；Google 的主要行事曆以它判斷擁有者。</param>
    public static IReadOnlyList<ListedCalendar> From(DavDiscovery discovery, CalendarProvider provider, string accountAddress)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(accountAddress);
        return
        [
            .. discovery.Collections
                .Where(SupportsEvents)
                .Select(collection => From(collection, discovery, provider, accountAddress)),
        ];
    }

    /// <summary>集合支援事件：沒有回報支援的元件（表示全部支援），或回報的元件中有 <c>VEVENT</c>。</summary>
    public static bool SupportsEvents(DavResponse collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return !collection.Properties.TryGetValue(DavNames.SupportedCalendarComponentSet, out XElement? set)
            || !set.Elements(Comp).Any()
            || set.Elements(Comp).Any(comp => string.Equals((string?)comp.Attribute("name"), "VEVENT", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 擁有者：集合的 <c>owner</c> 等於目前的主體時是自己，屬於其他主體時是他人；伺服器沒有回報時，集合位於自己的首頁之中、
    /// 而且沒有共用的標記時是自己，否則不明。Google 的主要行事曆（識別碼等於帳號位址）是自己。
    /// </summary>
    public static CalendarOwnership OwnershipOf(DavResponse collection, DavDiscovery discovery, CalendarProvider provider, string accountAddress)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(discovery);
        if (provider == CalendarProvider.Google && GoogleCalendarId(collection.Href) is { } id && string.Equals(id, accountAddress, StringComparison.OrdinalIgnoreCase))
        {
            return CalendarOwnership.Mine;
        }

        if (collection.Hrefs(DavNames.Owner) is [{ } owner, ..])
        {
            return DavHref.Same(owner, discovery.Principal) ? CalendarOwnership.Mine : CalendarOwnership.Others;
        }

        bool shared = collection.HasResourceType(Shared) || collection.HasResourceType(SharedOwner) || collection.Properties.ContainsKey(SharedUrl);
        bool inHome = discovery.Homes.Any(home => IsInside(collection.Href, home));
        return inHome && !shared ? CalendarOwnership.Mine : CalendarOwnership.Unknown;
    }

    private static ListedCalendar From(DavResponse collection, DavDiscovery discovery, CalendarProvider provider, string accountAddress)
    {
        bool writable = collection.HasPrivilege(DavNames.Write) is not false || collection.HasPrivilege(DavNames.All) is true;
        return new ListedCalendar(
            collection.Href,
            collection.Text(DavNames.DisplayName) ?? LastSegment(collection.Href),
            collection.Text(DavNames.CalendarDescription) ?? string.Empty,
            Color(collection.Text(CalendarColor)),
            IsReadOnly: !writable,
            OwnershipOf(collection, discovery, provider, accountAddress),
            discovery.CalendarUserAddresses,
            TimeZoneOf(collection.Text(CalendarTimeZone)),
            Capabilities(provider, writable, discovery.ScheduleOutbox is not null),
            SupportsSyncReport: collection.SupportsReport(DavNames.SyncCollection) is not false);
    }

    /// <summary>Google 的行事曆集合網址 <c>/caldav/v2/&lt;行事曆識別碼&gt;/events/</c> 中的識別碼（已解除跳脫）。</summary>
    private static string? GoogleCalendarId(Uri href)
    {
        string[] segments = href.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int index = Array.IndexOf(segments, "v2");
        return index >= 0 && index + 1 < segments.Length ? Uri.UnescapeDataString(segments[index + 1]) : null;
    }

    private static bool IsInside(Uri href, Uri home)
    {
        string prefix = DavHref.AsCollection(home).AbsoluteUri;
        string target = DavHref.Canonical(href).AbsoluteUri;
        return target.StartsWith(prefix, StringComparison.Ordinal) && target.Length > prefix.Length;
    }

    private static string LastSegment(Uri href)
    {
        string[] segments = href.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length == 0 ? href.Host : Uri.UnescapeDataString(segments[^1]);
    }

    /// <summary><c>#RRGGBB</c> 或 <c>#RRGGBBAA</c>（Apple 的寫法）轉成大寫的 <c>#RRGGBB</c>；其他寫法不使用。</summary>
    private static string? Color(string? value)
    {
        if (value is null || value.Length is not (7 or 9) || value[0] != '#')
        {
            return null;
        }

        string hex = value[1..7];
        return int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) ? "#" + hex.ToUpperInvariant() : null;
    }

    /// <summary>伺服器的時區（一份含 <c>VTIMEZONE</c> 的行事曆檔）中的 <c>TZID</c>；沒有時為 <see langword="null"/>。</summary>
    private static string? TimeZoneOf(string? calendar)
    {
        if (calendar is null)
        {
            return null;
        }

        foreach (string raw in calendar.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("TZID", StringComparison.OrdinalIgnoreCase) && line.IndexOf(':', StringComparison.Ordinal) is var colon and > 0)
            {
                string value = line[(colon + 1)..].Trim();
                return value.Length == 0 ? null : value;
            }
        }

        return null;
    }
}
