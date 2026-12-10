using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Storage;
using MailDesk.Integration.Tests.Dav;
using MailDesk.ProtocolTesting.Dav;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Calendar;

/// <summary>
/// 行事曆的儲存、同步與寫入對 Radicale：暫存資料夾中的郵件資料庫（真正的寫入者與讀取端），一個帳號，
/// 帳號的位址就是 Radicale 的使用者名稱，以 Basic 驗證並放行測試伺服器的憑證。
/// </summary>
internal sealed class CalendarRadicaleEnvironment : IAsyncDisposable
{
    private readonly string _directory;
    private readonly StorageWriter _writer;
    private readonly StorageReader _reader;

    private CalendarRadicaleEnvironment(RadicaleServer server, DavTestAccount dav, string directory, StorageWriter writer, StorageReader reader, AccountId account)
    {
        Server = server;
        Dav = dav;
        _directory = directory;
        _writer = writer;
        _reader = reader;
        Account = account;
        Connector = DavTestSupport.Connector();
        Store = new CalendarStore(writer, reader, new SimpleSeriesSpans(), TimeProvider.System, NullLogger<CalendarStore>.Instance);
        Directory = new CalendarDirectory(Store, new MemorySettings());
        Sender = new CalendarChangeSender(Store, NullLogger<CalendarChangeSender>.Instance);
        Sync = new CalendarSyncService(Store, Connector, new Access(this), Sender, TimeProvider.System, NullLogger<CalendarSyncService>.Instance, writer, random: () => 0.5);
        Writes = new CalendarWriteService(Store, Directory, Sync);
        Editing = new CalendarEditingService(Store, Directory, new MemorySettings(), TimeProvider.System, NullLogger<CalendarEditingService>.Instance, Sync);
    }

    /// <summary>事件的編輯與復原。</summary>
    public CalendarEditingService Editing { get; }

    public RadicaleServer Server { get; }

    public DavTestAccount Dav { get; }

    public AccountId Account { get; }

    /// <summary>帳號的位址（也是與會者中「我」的位址）。</summary>
    public string Me => Dav.UserName;

    public DavConnector Connector { get; }

    public CalendarStore Store { get; }

    public CalendarDirectory Directory { get; }

    public CalendarChangeSender Sender { get; }

    public CalendarSyncService Sync { get; }

    public CalendarWriteService Writes { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<CalendarRadicaleEnvironment> CreateAsync(RadicaleServer server)
    {
        DavTestAccount dav = server.CreateAccount();
        string directory = Path.Combine(Path.GetTempPath(), "maildesk-calendar-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        var connections = new StorageConnectionFactory(Path.Combine(directory, "mail.db"));
        new MigrationRunner(connections, Path.Combine(directory, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        var writer = new StorageWriter(connections, [], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        var reader = new StorageReader(connections);
        long account = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => transaction.Connection.ExecuteScalar<long>(
                "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES (@Address, 'Test', 1, 'imap', 0, 0) RETURNING id",
                new { Address = dav.UserName },
                transaction.Transaction),
            Token);
        return new CalendarRadicaleEnvironment(server, dav, directory, writer, reader, new AccountId(account));
    }

    /// <summary>開啟同步（從 <c>/.well-known/caldav</c> 探索）並完成第一輪。</summary>
    public async Task<CalendarEnableResult> EnableAndSyncAsync()
    {
        CalendarEnableResult result = await Sync.EnableAsync(Account, null, null, Token);
        Assert.Equal(CalendarEnableOutcome.Enabled, result.Outcome);
        CalendarSyncStatus status = await Sync.RunOnceAsync(Account, Token);
        Assert.Equal(CalendarSyncState.Idle, status.State);
        return result;
    }

    /// <summary>伺服器上一個資源的內容與版本（以另一個連線讀取）。</summary>
    public async Task<DavResourceResult> GetAsync(Uri resource)
    {
        using DavClient client = Connector.Open(DavServiceKind.CalDav, Server.BaseUri, DavTestSupport.Basic(Dav), Server.Trusted());
        return await client.GetAsync(resource, Token);
    }

    /// <summary>以另一個連線同步行事曆的變更清單，列出伺服器上的資源名稱。</summary>
    public async Task<IReadOnlyList<Uri>> ListAsync(Uri calendar)
    {
        using DavClient client = Connector.Open(DavServiceKind.CalDav, Server.BaseUri, DavTestSupport.Basic(Dav), Server.Trusted());
        DavChanges changes = await client.GetChangesAsync(new DavCollectionState(calendar, null, null, SyncCollectionSupported: false), new Dictionary<Uri, string>(), Token);
        return [.. changes.Changed.Select(member => member.Href)];
    }

    /// <summary>直接以帳號的連線送出待送出的意圖（不先同步），用來重現「其他用戶端在同步之後、寫入之前修改」。</summary>
    public async Task<CalendarSendResult> SendWithoutSyncAsync()
    {
        using DavClient client = Connector.Open(DavServiceKind.CalDav, Server.BaseUri, DavTestSupport.Basic(Dav), Server.Trusted());
        return await Sender.SendAsync(Account, client, Token);
    }

    public Task<List<T>> QueryAsync<T>(string sql, object? parameters = null) =>
        _reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);

    public Task ExecuteAsync(string sql, object? parameters = null) =>
        _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction => transaction.Connection.Execute(sql, parameters, transaction.Transaction), Token);

    public async ValueTask DisposeAsync()
    {
        Editing.Dispose();
        Writes.Dispose();
        Directory.Dispose();
        await Sync.DisposeAsync();
        _writer.Dispose();
        _reader.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            System.IO.Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 暫存資料夾刪不掉時留給系統清理
        }
    }

    /// <summary>帳號連到 Radicale 的方式：Basic 驗證，放行測試伺服器的憑證。</summary>
    private sealed class Access(CalendarRadicaleEnvironment environment) : ICalendarAccountAccess
    {
        public Task<CalendarAccountConnection> GetAsync(AccountId account, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CalendarAccountConnection(
                CalendarProvider.Generic,
                environment.Dav.UserName,
                new Uri(environment.Server.BaseUri, ".well-known/caldav"),
                DavTestSupport.Basic(environment.Dav),
                environment.Server.Trusted()));

        public void RejectToken(AccountId account)
        {
        }
    }

    private sealed class MemorySettings : Core.Settings.ISettingsStore
    {
        private readonly Dictionary<string, object?> _sections = [];

        public Core.Settings.SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) => _sections.TryGetValue(section, out object? value) && value is T typed ? typed : defaultValue;

        public void Write<T>(string section, T value) => _sections[section] = value;
    }
}

/// <summary>系列跨度的簡單替身：每個 <c>UID</c> 從最早的開始到最晚的結束，有重複規則的系列沒有結束。</summary>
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
            DateTimeOffset start = group.Components.Min(component => Bound(component.Start, TimeSpan.FromHours(14)));
            DateTimeOffset? end = group.Components.Any(component => component.IsRecurring) ? null : group.Components.Max(component => Bound(component.End, TimeSpan.FromHours(-12)));
            spans[group.Uid] = new CalendarSeriesSpan(start, end);
        }

        return spans;
    }

    private static DateTimeOffset Bound(CalendarTime time, TimeSpan offset) => time.Kind switch
    {
        CalendarTimeKind.Instant => time.Instant!.Value,
        CalendarTimeKind.Date => new DateTimeOffset(time.Date!.Value.ToDateTime(TimeOnly.MinValue), offset),
        _ => new DateTimeOffset(time.Floating!.Value, offset),
    };
}

/// <summary>整合測試的行事曆檔（虛構，位址只用 example.com、example.org）。</summary>
internal static class CalendarFiles
{
    public const string Organizer = "boss@example.org";

    /// <summary>單一事件：主辦人與我是與會者，我的答覆尚未決定；可以加上 <c>METHOD</c> 與其他屬性。</summary>
    public static string Event(string me, string uid, string summary, string? method = null, string extra = "") =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\n"
        + (method is null ? string.Empty : "METHOD:" + method + "\r\n")
        + "BEGIN:VEVENT\r\nUID:" + uid + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nDTSTART:20261210T090000Z\r\nDTEND:20261210T100000Z\r\nSUMMARY:" + summary
        + "\r\nORGANIZER;CN=Boss:mailto:" + Organizer
        + "\r\nATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:" + me
        + "\r\nX-MAILDESK-TEST;FOO=bar:keep me\r\n"
        + extra
        + "END:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>每週一 09:00 UTC 的系列（從 2026-12-07 起，共 4 次）。</summary>
    public static string Weekly(string me, string uid, string? method = null) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\n"
        + (method is null ? string.Empty : "METHOD:" + method + "\r\n")
        + "BEGIN:VEVENT\r\nUID:" + uid + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nDTSTART:20261207T090000Z\r\nDTEND:20261207T100000Z\r\nRRULE:FREQ=WEEKLY;COUNT=4\r\nSUMMARY:Weekly"
        + "\r\nORGANIZER:mailto:" + Organizer + "\r\nATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:" + me + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>只針對系列中 2026-12-14 那一次的邀請。</summary>
    public static string Occurrence(string me, string uid) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\nUID:" + uid
        + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nRECURRENCE-ID:20261214T090000Z\r\nDTSTART:20261214T090000Z\r\nDTEND:20261214T100000Z\r\nSUMMARY:Weekly"
        + "\r\nORGANIZER:mailto:" + Organizer + "\r\nATTENDEE;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:" + me + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>展開摺行之後，原文中屬性名稱以 <paramref name="name"/> 開頭的行。</summary>
    public static IReadOnlyList<string> Lines(string text, string name) =>
        [.. text.Replace("\r\n ", string.Empty, StringComparison.Ordinal).Split("\r\n").Where(line => line.StartsWith(name, StringComparison.OrdinalIgnoreCase))];
}
