using System.Xml.Linq;

namespace MailDesk.Infrastructure.Dav;

/// <summary>WebDAV 上的服務種類。探索、同步與寫入依種類決定使用的屬性、報告與內容格式。</summary>
public enum DavServiceKind
{
    /// <summary>通訊錄：資源是 vCard。</summary>
    CardDav,

    /// <summary>行事曆：資源是 iCalendar。</summary>
    CalDav,
}

/// <summary>一種服務在探索、同步與寫入中使用的名稱與格式。</summary>
/// <param name="Kind">服務種類。</param>
/// <param name="ServiceLabel">DNS 服務紀錄的前綴（只查加密的服務）。</param>
/// <param name="WellKnownPath">網域上的固定探索路徑。</param>
/// <param name="HomeSet">主體上指向首頁集合的屬性。</param>
/// <param name="PrincipalProperties">探索時向主體取得的屬性（含 <paramref name="HomeSet"/>）。</param>
/// <param name="CollectionType">集合的 <c>resourcetype</c> 中表示這種服務的元素。</param>
/// <param name="Multiget">以網址清單讀取資源的報告。</param>
/// <param name="Data">報告回應中資源內容的屬性。</param>
/// <param name="MultigetDepthZero">
/// 讀取報告是否送出 <c>Depth: 0</c>：通訊錄的報告規定要送，行事曆的報告規定不要送（伺服器忽略）。
/// </param>
/// <param name="ContentType">寫入資源的內容類型。</param>
/// <param name="Extension">新資源名稱的副檔名。</param>
internal sealed record DavServiceProfile(
    DavServiceKind Kind,
    string ServiceLabel,
    string WellKnownPath,
    XName HomeSet,
    IReadOnlyList<XName> PrincipalProperties,
    XName CollectionType,
    XName Multiget,
    XName Data,
    bool MultigetDepthZero,
    string ContentType,
    string Extension)
{
    private static readonly DavServiceProfile CardDavProfile = new(
        DavServiceKind.CardDav,
        "_carddavs._tcp",
        "/.well-known/carddav",
        DavNames.AddressBookHomeSet,
        [DavNames.AddressBookHomeSet],
        DavNames.AddressBook,
        DavNames.AddressBookMultiget,
        DavNames.AddressData,
        MultigetDepthZero: true,
        "text/vcard; charset=utf-8",
        ".vcf");

    private static readonly DavServiceProfile CalDavProfile = new(
        DavServiceKind.CalDav,
        "_caldavs._tcp",
        "/.well-known/caldav",
        DavNames.CalendarHomeSet,
        [DavNames.CalendarHomeSet, DavNames.CalendarUserAddressSet, DavNames.ScheduleOutboxUrl],
        DavNames.Calendar,
        DavNames.CalendarMultiget,
        DavNames.CalendarData,
        MultigetDepthZero: false,
        "text/calendar; charset=utf-8",
        ".ics");

    public static DavServiceProfile For(DavServiceKind kind) => kind switch
    {
        DavServiceKind.CardDav => CardDavProfile,
        DavServiceKind.CalDav => CalDavProfile,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The service kind is not a defined value."),
    };
}
