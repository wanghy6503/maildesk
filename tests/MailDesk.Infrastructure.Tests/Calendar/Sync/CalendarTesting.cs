using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Xml.Linq;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Dav;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Calendar.Sync;

/// <summary>
/// 系列跨度的簡單替身：每個 <c>UID</c> 從最早的開始到最晚的結束，有重複規則的系列沒有結束；
/// 全天與浮動的時間以最早與最晚的時區放寬。只供儲存與同步的測試使用，展開引擎另有自己的實作與測試。
/// </summary>
internal sealed class SimpleSeriesSpans : ICalendarSeriesSpans
{
    public IReadOnlyDictionary<string, CalendarSeriesSpan> Compute(string text)
    {
        var spans = new Dictionary<string, CalendarSeriesSpan>(StringComparer.Ordinal);
        if (CalendarResourceParser.Parse(text, []) is not { Status: CalendarResourceStatus.Readable } parsed)
        {
            return spans;
        }

        foreach (CalendarEventGroup group in parsed.Groups)
        {
            DateTimeOffset start = group.Components.Min(component => Earliest(component.Start));
            DateTimeOffset? end = group.Components.Any(component => component.IsRecurring) ? null : group.Components.Max(component => Latest(component.End));
            spans[group.Uid] = new CalendarSeriesSpan(start, end);
        }

        return spans;
    }

    private static DateTimeOffset Earliest(CalendarTime time) => time.Kind switch
    {
        CalendarTimeKind.Instant => time.Instant!.Value,
        CalendarTimeKind.Date => new DateTimeOffset(time.Date!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(14)),
        _ => new DateTimeOffset(time.Floating!.Value, TimeSpan.FromHours(14)),
    };

    private static DateTimeOffset Latest(CalendarTime time) => time.Kind switch
    {
        CalendarTimeKind.Instant => time.Instant!.Value,
        CalendarTimeKind.Date => new DateTimeOffset(time.Date!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-12)),
        _ => new DateTimeOffset(time.Floating!.Value, TimeSpan.FromHours(-12)),
    };
}

/// <summary>記憶體中的設定檔替身。</summary>
internal sealed class MemorySettingsStore : ISettingsStore
{
    private readonly ConcurrentDictionary<string, object?> _sections = new(StringComparer.Ordinal);

    public SettingsRecovery? Recovery => null;

    public T Read<T>(string section, T defaultValue) => _sections.TryGetValue(section, out object? value) && value is T typed ? typed : defaultValue;

    public void Write<T>(string section, T value) => _sections[section] = value;
}

/// <summary>固定的帳號連線：Basic 驗證，探索起點是假伺服器的起點。</summary>
internal sealed class FakeAccountAccess(Uri endpoint, string address = CalendarTesting.Me) : ICalendarAccountAccess
{
    public int Rejections { get; private set; }

    public CalendarAccountConnection? Override { get; set; }

    public Task<CalendarAccountConnection> GetAsync(AccountId account, CancellationToken cancellationToken = default) =>
        Task.FromResult(Override ?? new CalendarAccountConnection(CalendarProvider.Generic, address, endpoint, DavTesting.Basic(), []));

    public void RejectToken(AccountId account) => Rejections++;
}

/// <summary>假伺服器上的一個行事曆。</summary>
internal sealed class FakeCalendar(string path, string name)
{
    public string Path { get; } = path;

    public string Name { get; set; } = name;

    /// <summary>集合的 <c>owner</c>（絕對路徑）；沒有時不回報。</summary>
    public string? Owner { get; set; }

    public bool ReadOnly { get; set; }

    /// <summary>只支援待辦（不是事件的行事曆）。</summary>
    public bool TodoOnly { get; set; }

    /// <summary>帶有共用進來的標記。</summary>
    public bool SharedIn { get; set; }

    public string? Color { get; set; }

    public ConcurrentDictionary<string, (string ETag, string Content)> Resources { get; } = new(StringComparer.Ordinal);

    public int Version { get; set; } = 1;
}

/// <summary>
/// 行程內的假 CalDAV 伺服器：一個主體（同時是行事曆的首頁）、幾個行事曆與其中的資源。不支援同步報告（回 501），
/// 所以同步以 <c>getctag</c> 與 <c>getetag</c> 的比對進行；支援 <c>calendar-multiget</c>、<c>GET</c> 與條件式的 <c>PUT</c>。
/// <see cref="Intercept"/> 可以在處理之前改以指定的回應答覆（錯誤、衝突與 <c>Retry-After</c>）。
/// </summary>
internal sealed class FakeCalDav
{
    private int _etags = 100;

    public FakeCalDav(string origin = "https://dav.example.com", string principal = "/u/me/")
    {
        Origin = origin;
        Principal = principal;
        Server = new FakeDavServer(Respond);
    }

    public string Origin { get; }

    public string Principal { get; }

    public Uri Start => new(Origin + "/.well-known/caldav");

    public FakeDavServer Server { get; }

    public ConcurrentDictionary<string, FakeCalendar> Calendars { get; } = new(StringComparer.Ordinal);

    public Func<FakeRequest, HttpResponseMessage?>? Intercept { get; set; }

    public FakeCalendar AddCalendar(string name, string? path = null)
    {
        var calendar = new FakeCalendar(path ?? Principal + name + "/", name);
        Calendars[calendar.Path] = calendar;
        return calendar;
    }

    public string Put(FakeCalendar calendar, string name, string content)
    {
        string etag = NextETag();
        calendar.Resources[name] = (etag, content);
        calendar.Version++;
        return etag;
    }

    public static void Delete(FakeCalendar calendar, string name)
    {
        calendar.Resources.TryRemove(name, out _);
        calendar.Version++;
    }

    public Uri Url(string path) => new(Origin + path);

    private string NextETag() => "\"" + Interlocked.Increment(ref _etags).ToString(CultureInfo.InvariantCulture) + "\"";

    private HttpResponseMessage Respond(FakeRequest request)
    {
        if (Intercept?.Invoke(request) is { } intercepted)
        {
            return intercepted;
        }

        string path = request.Uri.AbsolutePath;
        string body = request.Body ?? string.Empty;
        return request.Method switch
        {
            "PROPFIND" when body.Contains("current-user-principal", StringComparison.Ordinal) =>
                Replies.MultiStatus(Replies.Response(path, Replies.Href("d:current-user-principal", Principal))),
            "PROPFIND" when body.Contains("calendar-home-set", StringComparison.Ordinal) =>
                Replies.MultiStatus(Replies.Response(
                    path,
                    Replies.Href("cal:calendar-home-set", Principal),
                    "<cal:calendar-user-address-set><d:href>mailto:" + CalendarTesting.Me + "</d:href></cal:calendar-user-address-set>")),
            "PROPFIND" when path == Principal && request.Header("Depth") == "1" => ListCalendars(),
            "PROPFIND" when Calendars.TryGetValue(path, out FakeCalendar? calendar) && request.Header("Depth") == "0" =>
                Replies.MultiStatus(Replies.Response(path, "<cs:getctag>v" + calendar.Version.ToString(CultureInfo.InvariantCulture) + "</cs:getctag>")),
            "PROPFIND" when Calendars.TryGetValue(path, out FakeCalendar? calendar) => Replies.MultiStatus(
                [
                    Replies.Response(path, Replies.CalendarType),
                    .. calendar.Resources.Select(pair => Replies.Response(path + pair.Key, "<d:getetag>" + pair.Value.ETag + "</d:getetag>", "<d:resourcetype/>")),
                ]),
            "PROPFIND" => Replies.Status(404),
            "REPORT" when body.Contains("sync-collection", StringComparison.Ordinal) => Replies.Status(501),
            "REPORT" when Calendars.TryGetValue(path, out FakeCalendar? calendar) => Multiget(calendar, body),
            "GET" => Get(path),
            "PUT" => Put(request, path),
            "DELETE" => Remove(request, path),
            _ => Replies.Status(405),
        };
    }

    /// <summary>條件式的 <c>DELETE</c>：不存在時 404，版本不符時 412。</summary>
    private HttpResponseMessage Remove(FakeRequest request, string path)
    {
        if (!TryResource(path, out FakeCalendar? calendar, out string name) || !calendar.Resources.TryGetValue(name, out (string ETag, string Content) current))
        {
            return Replies.Status(404);
        }

        if (request.Header("If-Match") is { } expected && expected != current.ETag)
        {
            return Replies.Status(412);
        }

        Delete(calendar, name);
        return Replies.Status(204);
    }

    private HttpResponseMessage ListCalendars()
    {
        var responses = new List<string> { Replies.Response(Principal, "<d:resourcetype><d:collection/></d:resourcetype>") };
        foreach (FakeCalendar calendar in Calendars.Values)
        {
            string type = calendar.SharedIn
                ? "<d:resourcetype><d:collection/><cal:calendar/><cs:shared/></d:resourcetype>"
                : Replies.CalendarType;
            var properties = new List<string>
            {
                type,
                "<d:displayname>" + SecurityElement.Escape(calendar.Name) + "</d:displayname>",
                calendar.ReadOnly
                    ? "<d:current-user-privilege-set><d:privilege><d:read/></d:privilege></d:current-user-privilege-set>"
                    : "<d:current-user-privilege-set><d:privilege><d:read/></d:privilege><d:privilege><d:write/></d:privilege></d:current-user-privilege-set>",
                "<cal:supported-calendar-component-set><cal:comp name=\"" + (calendar.TodoOnly ? "VTODO" : "VEVENT") + "\"/></cal:supported-calendar-component-set>",
            };
            if (calendar.Owner is { } owner)
            {
                properties.Add(Replies.Href("d:owner", owner));
            }

            if (calendar.Color is { } color)
            {
                properties.Add("<x:calendar-color xmlns:x=\"http://apple.com/ns/ical/\">" + color + "</x:calendar-color>");
            }

            responses.Add(Replies.Response(calendar.Path, [.. properties]));
        }

        return Replies.MultiStatus([.. responses]);
    }

    private static HttpResponseMessage Multiget(FakeCalendar calendar, string body)
    {
        XDocument report = XDocument.Parse(body);
        var responses = new List<string>();
        foreach (string href in report.Descendants(DavNames.Href).Select(element => element.Value))
        {
            string name = href[(href.LastIndexOf('/') + 1)..];
            responses.Add(calendar.Resources.TryGetValue(Uri.UnescapeDataString(name), out (string ETag, string Content) resource)
                ? Replies.Response(href, "<d:getetag>" + resource.ETag + "</d:getetag>", "<cal:calendar-data>" + SecurityElement.Escape(resource.Content) + "</cal:calendar-data>")
                : Replies.StatusResponse(href, 404));
        }

        return Replies.MultiStatus([.. responses]);
    }

    private HttpResponseMessage Get(string path)
    {
        if (!TryResource(path, out FakeCalendar? calendar, out string name) || !calendar.Resources.TryGetValue(name, out (string ETag, string Content) resource))
        {
            return Replies.Status(404);
        }

        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(resource.Content, Encoding.UTF8, "text/calendar") };
        response.Headers.TryAddWithoutValidation("ETag", resource.ETag);
        return response;
    }

    private HttpResponseMessage Put(FakeRequest request, string path)
    {
        if (!TryResource(path, out FakeCalendar? calendar, out string name))
        {
            return Replies.Status(404);
        }

        bool exists = calendar.Resources.TryGetValue(name, out (string ETag, string Content) current);
        if (request.Header("If-None-Match") == "*" && exists)
        {
            return Replies.Status(412);
        }

        if (request.Header("If-Match") is { } expected)
        {
            if (!exists)
            {
                return Replies.Status(404);
            }

            if (expected != current.ETag)
            {
                return Replies.Status(412);
            }
        }

        string etag = Put(calendar, name, request.Body ?? string.Empty);
        var response = new HttpResponseMessage(exists ? HttpStatusCode.NoContent : HttpStatusCode.Created);
        response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    private bool TryResource(string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out FakeCalendar? calendar, out string name)
    {
        int slash = path.LastIndexOf('/');
        name = Uri.UnescapeDataString(path[(slash + 1)..]);
        return Calendars.TryGetValue(path[..(slash + 1)], out calendar) && name.Length > 0;
    }
}

/// <summary>行事曆的儲存、同步與寫入的測試環境：記憶體中的資料庫、一個帳號、假伺服器。</summary>
internal sealed class CalendarFixture : IAsyncDisposable
{
    public CalendarFixture(
        FakeCalDav? server = null,
        IRestoreHold? hold = null,
        TimeProvider? time = null,
        ICalendarAccountAccess? access = null,
        string provider = "imap",
        Func<TestStorage, ICalendarAccountAccess>? createAccess = null,
        MailStore? mail = null,
        ILoggerFactory? loggers = null,
        IDnsServiceLookup? dns = null,
        ICalendarInvitationPlanner? planner = null)
    {
        loggers ??= NullLoggerFactory.Instance;
        Server = server ?? new FakeCalDav();
        Time = time ?? new FixedNow(CalendarTesting.Now);
        Hold = hold;
        Storage = mail is null ? new TestStorage() : new TestStorage(mail);
        Account = CalendarTesting.AddAccount(Storage, CalendarTesting.Me, provider);
        Store = new CalendarStore(Storage, Storage, new SimpleSeriesSpans(), Time, new Logger<CalendarStore>(loggers));
        Settings = new MemorySettingsStore();
        Directory = new CalendarDirectory(Store, Settings);
        Access = access ?? createAccess?.Invoke(Storage) ?? new FakeAccountAccess(Server.Start);
        Sender = new CalendarChangeSender(Store, new Logger<CalendarChangeSender>(loggers), hold, planner);
        Sync = new CalendarSyncService(
            Store,
            DavTesting.Connector(Server.Server, dns: dns, loggerFactory: loggers, time: Time),
            Access,
            Sender,
            Time,
            new Logger<CalendarSyncService>(loggers),
            Storage,
            hold,
            () => 0.5);
        Writes = new CalendarWriteService(Store, Directory, Sync);
        Editing = new CalendarEditingService(Store, Directory, Settings, Time, new Logger<CalendarEditingService>(loggers), Sync);
    }

    public FakeCalDav Server { get; }

    /// <summary>事件的編輯與復原。</summary>
    public CalendarEditingService Editing { get; }

    public TimeProvider Time { get; }

    public IRestoreHold? Hold { get; }

    public TestStorage Storage { get; }

    public AccountId Account { get; }

    public CalendarStore Store { get; }

    public MemorySettingsStore Settings { get; }

    public CalendarDirectory Directory { get; }

    public ICalendarAccountAccess Access { get; }

    public CalendarChangeSender Sender { get; }

    public CalendarSyncService Sync { get; }

    public CalendarWriteService Writes { get; }

    public long Count(string table) => Storage.Connection.ExecuteScalar<long>("SELECT count(*) FROM " + table);

    public T Scalar<T>(string sql, object? parameters = null) => Storage.Connection.QuerySingle<T>(sql, parameters);

    /// <summary>
    /// 模擬重新啟動：在同一個資料庫上建立新的儲存、送出與同步（記憶體中的狀態都是新的，只有資料庫留下來），由呼叫端處置。
    /// </summary>
    public CalendarSyncService Restart(ICalendarInvitationPlanner? planner = null)
    {
        var store = new CalendarStore(Storage, Storage, new SimpleSeriesSpans(), Time, NullLogger<CalendarStore>.Instance);
        return new CalendarSyncService(
            store,
            DavTesting.Connector(Server.Server, time: Time),
            Access,
            new CalendarChangeSender(store, NullLogger<CalendarChangeSender>.Instance, Hold, planner),
            Time,
            NullLogger<CalendarSyncService>.Instance,
            Storage,
            Hold,
            () => 0.5);
    }

    /// <summary>開啟同步並完成第一輪。</summary>
    public async Task<CalendarSyncStatus> EnableAndSyncAsync()
    {
        CalendarEnableResult enabled = await Sync.EnableAsync(Account, null, null, TestContext.Current.CancellationToken);
        Assert.Equal(CalendarEnableOutcome.Enabled, enabled.Outcome);
        return await Sync.RunOnceAsync(Account, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Editing.Dispose();
        Writes.Dispose();
        Directory.Dispose();
        await Sync.DisposeAsync();
        Storage.Dispose();
    }
}

/// <summary>行事曆測試的資料（虛構，位址只用 example.com、example.org）。</summary>
internal static class CalendarTesting
{
    public const string Me = "me@example.com";

    public const string Organizer = "boss@example.org";

    public static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    public static AccountId AddAccount(TestStorage storage, string address, string provider = "imap")
    {
        long id = storage.Connection.ExecuteScalar<long>(
            "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES (@Address, 'Me', 1, @Provider, 0, 0) RETURNING id",
            new { Address = address, Provider = provider });
        return new AccountId(id);
    }

    /// <summary>一個單一事件（CRLF 換行）：主辦人與我是與會者，我的答覆尚未決定；可以加上 <c>METHOD</c>。</summary>
    public static string Event(string uid, string summary, string? method = null, int sequence = 0, string start = "20261210T090000Z", string end = "20261210T100000Z", string extra = "") =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\n"
        + (method is null ? string.Empty : "METHOD:" + method + "\r\n")
        + "BEGIN:VEVENT\r\nUID:" + uid + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:" + sequence.ToString(CultureInfo.InvariantCulture)
        + "\r\nDTSTART:" + start + "\r\nDTEND:" + end + "\r\nSUMMARY:" + summary
        + "\r\nORGANIZER;CN=Boss:mailto:" + Organizer
        + "\r\nATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:" + Me
        + "\r\nATTENDEE;CN=Other;PARTSTAT=ACCEPTED:mailto:other@example.org\r\n"
        + extra
        + "END:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>每週重複的系列（沒有結束）。</summary>
    public static string Weekly(string uid, string summary) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\nBEGIN:VEVENT\r\nUID:" + uid
        + "\r\nDTSTAMP:20261201T000000Z\r\nDTSTART:20260105T090000Z\r\nDTEND:20260105T100000Z\r\nRRULE:FREQ=WEEKLY\r\nSUMMARY:" + summary
        + "\r\nORGANIZER:mailto:" + Organizer + "\r\nATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:" + Me + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
}
