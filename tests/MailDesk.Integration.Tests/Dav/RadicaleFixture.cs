using MailDesk.Infrastructure.Dav;
using MailDesk.ProtocolTesting.Dav;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Dav;

/// <summary>
/// 使用同一個 Radicale 容器的測試類別放在這個集合中：容器只在集合中的測試執行時啟動一次，測試之間以各自的新帳號隔離。
/// Docker 無法使用時，啟動失敗的訊息出現在每一個測試的結果中，不會默默略過。
/// </summary>
[CollectionDefinition(Name)]
public sealed class RadicaleCollectionDefinition : ICollectionFixture<RadicaleFixture>
{
    public const string Name = "Radicale";
}

public sealed class RadicaleFixture : IAsyncLifetime
{
    private RadicaleServer? _server;

    public RadicaleServer Server => _server ?? throw new InvalidOperationException("The DAV test server has not been started.");

    public async ValueTask InitializeAsync() =>
        _server = await RadicaleServer.StartAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }
}

/// <summary>DAV 整合測試共用的建立方式與測試資料。</summary>
internal static class DavTestSupport
{
    public static DavConnector Connector(IDnsServiceLookup? dns = null, ILoggerFactory? loggerFactory = null) =>
        new(dns ?? new StaticDnsLookup(), TimeProvider.System, loggerFactory ?? NullLoggerFactory.Instance);

    public static DavAuthentication Basic(this DavTestAccount account) => DavAuthentication.Basic(account.UserName, account.Password);

    public static IReadOnlyCollection<string> Trusted(this RadicaleServer server) => [server.CertificateSha256];

    public static DavClient OpenCardDav(this RadicaleServer server, DavTestAccount account) =>
        Connector().Open(DavServiceKind.CardDav, server.BaseUri, account.Basic(), server.Trusted());

    /// <summary>一張虛構的 vCard 3.0（CRLF 換行），含伺服器與 MailDesk 都不認得的屬性。</summary>
    public static string Card(string uid, string name) =>
        $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:{uid}\r\nFN:{name}\r\nN:{name};;;;\r\nEMAIL;TYPE=WORK:{uid}@example.com\r\nX-MAILDESK-TEST;FOO=bar:keep me\r\nEND:VCARD\r\n";

    /// <summary>一份虛構的單一事件 iCalendar（CRLF 換行）。</summary>
    public static string Event(string uid, string summary) =>
        $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\nBEGIN:VEVENT\r\nUID:{uid}\r\nDTSTAMP:20261201T000000Z\r\nDTSTART:20261210T090000Z\r\nDTEND:20261210T100000Z\r\nSUMMARY:{summary}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
}

/// <summary>固定內容的 DNS 查詢替身；記錄查詢過的名稱。不查詢真正的 DNS。</summary>
internal sealed class StaticDnsLookup : IDnsServiceLookup
{
    private readonly Lock _lock = new();
    private readonly List<string> _queries = [];

    public Dictionary<string, IReadOnlyList<DnsServiceRecord>> Services { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, IReadOnlyList<string>> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Queries
    {
        get
        {
            lock (_lock)
            {
                return [.. _queries];
            }
        }
    }

    public Task<IReadOnlyList<DnsServiceRecord>> GetServiceRecordsAsync(string name, CancellationToken cancellationToken)
    {
        Record("SRV " + name);
        return Task.FromResult(Services.TryGetValue(name, out IReadOnlyList<DnsServiceRecord>? records) ? records : []);
    }

    public Task<IReadOnlyList<string>> GetTextRecordsAsync(string name, CancellationToken cancellationToken)
    {
        Record("TXT " + name);
        return Task.FromResult(Texts.TryGetValue(name, out IReadOnlyList<string>? texts) ? texts : []);
    }

    private void Record(string query)
    {
        lock (_lock)
        {
            _queries.Add(query);
        }
    }
}
