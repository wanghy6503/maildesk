using System.Xml.Linq;

namespace MailDesk.Infrastructure.Dav;

/// <summary>WebDAV、CardDAV 與 CalDAV 的 XML 命名空間與元素名稱。</summary>
public static class DavNames
{
    public static readonly XNamespace Dav = "DAV:";

    public static readonly XNamespace CardDav = "urn:ietf:params:xml:ns:carddav";

    public static readonly XNamespace CalDav = "urn:ietf:params:xml:ns:caldav";

    /// <summary><c>getctag</c> 所在的命名空間（集合內容改變時就改變的值，伺服器的擴充）。</summary>
    public static readonly XNamespace CalendarServer = "http://calendarserver.org/ns/";

    public static readonly XName MultiStatus = Dav + "multistatus";
    public static readonly XName Response = Dav + "response";
    public static readonly XName Href = Dav + "href";
    public static readonly XName PropStat = Dav + "propstat";
    public static readonly XName Prop = Dav + "prop";
    public static readonly XName Status = Dav + "status";
    public static readonly XName Error = Dav + "error";
    public static readonly XName PropFind = Dav + "propfind";
    public static readonly XName ResourceType = Dav + "resourcetype";
    public static readonly XName Collection = Dav + "collection";
    public static readonly XName DisplayName = Dav + "displayname";
    public static readonly XName GetETag = Dav + "getetag";
    public static readonly XName CurrentUserPrincipal = Dav + "current-user-principal";
    public static readonly XName CurrentUserPrivilegeSet = Dav + "current-user-privilege-set";
    public static readonly XName Privilege = Dav + "privilege";
    public static readonly XName All = Dav + "all";
    public static readonly XName Write = Dav + "write";
    public static readonly XName SupportedReportSet = Dav + "supported-report-set";
    public static readonly XName SupportedReport = Dav + "supported-report";
    public static readonly XName Report = Dav + "report";
    public static readonly XName Owner = Dav + "owner";
    public static readonly XName SyncCollection = Dav + "sync-collection";
    public static readonly XName SyncToken = Dav + "sync-token";
    public static readonly XName SyncLevel = Dav + "sync-level";
    public static readonly XName ValidSyncToken = Dav + "valid-sync-token";

    public static readonly XName GetCTag = CalendarServer + "getctag";

    public static readonly XName AddressBook = CardDav + "addressbook";
    public static readonly XName AddressBookHomeSet = CardDav + "addressbook-home-set";
    public static readonly XName AddressBookDescription = CardDav + "addressbook-description";
    public static readonly XName SupportedAddressData = CardDav + "supported-address-data";
    public static readonly XName AddressDataType = CardDav + "address-data-type";
    public static readonly XName AddressData = CardDav + "address-data";
    public static readonly XName AddressBookMultiget = CardDav + "addressbook-multiget";

    public static readonly XName Calendar = CalDav + "calendar";
    public static readonly XName CalendarHomeSet = CalDav + "calendar-home-set";
    public static readonly XName CalendarUserAddressSet = CalDav + "calendar-user-address-set";
    public static readonly XName ScheduleOutboxUrl = CalDav + "schedule-outbox-URL";
    public static readonly XName CalendarDescription = CalDav + "calendar-description";
    public static readonly XName SupportedCalendarComponentSet = CalDav + "supported-calendar-component-set";
    public static readonly XName CalendarData = CalDav + "calendar-data";
    public static readonly XName CalendarMultiget = CalDav + "calendar-multiget";
}
