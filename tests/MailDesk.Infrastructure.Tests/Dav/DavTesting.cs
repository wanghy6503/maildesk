using System.Collections.Concurrent;
using System.Net;
using System.Text;
using MailDesk.Infrastructure.Dav;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Dav;

/// <summary>假伺服器收到的一個請求。</summary>
internal sealed record FakeRequest(string Method, Uri Uri, string? Authorization, IReadOnlyDictionary<string, string> Headers, string? ContentType, string? Body)
{
    public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
}

/// <summary>
/// 行程內的假 DAV 伺服器：取代 DAV 連線的 HTTP 處理常式（不經過網路與 TLS），以委派決定每個請求的回應，並記錄收到的請求。
/// </summary>
internal sealed class FakeDavServer : HttpMessageHandler
{
    private readonly Func<FakeRequest, CancellationToken, Task<HttpResponseMessage>> _respond;
    private readonly ConcurrentQueue<FakeRequest> _requests = new();

    public FakeDavServer(Func<FakeRequest, HttpResponseMessage> respond)
        : this((request, _) => Task.FromResult(respond(request)))
    {
    }

    public FakeDavServer(Func<FakeRequest, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        _respond = respond;
    }

    public IReadOnlyList<FakeRequest> Requests => [.. _requests];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
        var recorded = new FakeRequest(
            request.Method.Method,
            request.RequestUri!,
            request.Headers.Authorization?.ToString(),
            headers,
            request.Content?.Headers.ContentType?.ToString(),
            body);
        _requests.Enqueue(recorded);
        HttpResponseMessage response = await _respond(recorded, cancellationToken);
        response.RequestMessage = request;
        return response;
    }
}

/// <summary>假伺服器的回應與 <c>multistatus</c> 的片段。</summary>
internal static class Replies
{
    private const string Namespaces =
        "xmlns:d=\"DAV:\" xmlns:card=\"urn:ietf:params:xml:ns:carddav\" xmlns:cal=\"urn:ietf:params:xml:ns:caldav\" xmlns:cs=\"http://calendarserver.org/ns/\"";

    public static HttpResponseMessage MultiStatus(params string[] responses) => MultiStatusWithToken(null, responses);

    public static HttpResponseMessage MultiStatusWithToken(string? syncToken, params string[] responses)
    {
        string token = syncToken is null ? string.Empty : $"<d:sync-token>{syncToken}</d:sync-token>";
        return Xml(HttpStatusCode.MultiStatus, $"<?xml version=\"1.0\" encoding=\"utf-8\"?><d:multistatus {Namespaces}>{string.Concat(responses)}{token}</d:multistatus>");
    }

    /// <summary>一個 <c>response</c>，所有屬性都在狀態 200 的 <c>propstat</c> 中。</summary>
    public static string Response(string href, params string[] properties) =>
        $"<d:response><d:href>{href}</d:href><d:propstat><d:prop>{string.Concat(properties)}</d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>";

    /// <summary>只有整體狀態的 <c>response</c>（例如同步報告中已刪除的資源）。</summary>
    public static string StatusResponse(string href, int status) =>
        $"<d:response><d:href>{href}</d:href><d:status>HTTP/1.1 {status} Status</d:status></d:response>";

    public static string ETag(string value) => $"<d:getetag>\"{value}\"</d:getetag>";

    public static string Href(string element, string href) => $"<{element}><d:href>{href}</d:href></{element}>";

    public static string AddressBookType => "<d:resourcetype><d:collection/><card:addressbook/></d:resourcetype>";

    public static string CalendarType => "<d:resourcetype><d:collection/><cal:calendar/></d:resourcetype>";

    public static HttpResponseMessage Error(int status, string condition) =>
        Xml((HttpStatusCode)status, $"<?xml version=\"1.0\" encoding=\"utf-8\"?><d:error {Namespaces}><{condition}/></d:error>");

    public static HttpResponseMessage Status(int status) => new((HttpStatusCode)status);

    public static HttpResponseMessage Redirect(string location, int status = 301)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    public static HttpResponseMessage Text(int status, string text)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8) };
        return response;
    }

    public static HttpResponseMessage Xml(HttpStatusCode status, string xml) =>
        new(status) { Content = new StringContent(xml, Encoding.UTF8, "application/xml") };
}

/// <summary>DAV 單元測試的建立方式。</summary>
internal static class DavTesting
{
    public static readonly Uri Origin = new("https://contacts.example.com/");

    public static DavConnector Connector(
        FakeDavServer server,
        DavOptions? options = null,
        IDnsServiceLookup? dns = null,
        ILoggerFactory? loggerFactory = null,
        TimeProvider? time = null) =>
        new(dns ?? new FakeDns(), time ?? TimeProvider.System, loggerFactory ?? NullLoggerFactory.Instance, options, _ => server);

    public static DavAuthentication Basic() => DavAuthentication.Basic("user@example.com", "fictional-password");

    public static DavClient Open(FakeDavServer server, DavServiceKind kind = DavServiceKind.CardDav, DavOptions? options = null, Uri? origin = null, TimeProvider? time = null) =>
        Connector(server, options, time: time).Open(kind, origin ?? Origin, Basic());

    public static async Task<List<DavFetchedResource>> FetchAllAsync(this DavClient client, Uri collection, IReadOnlyList<Uri> hrefs, int batchSize)
    {
        var all = new List<DavFetchedResource>();
        await foreach (IReadOnlyList<DavFetchedResource> batch in client.FetchAsync(collection, hrefs, batchSize, TestContext.Current.CancellationToken))
        {
            all.AddRange(batch);
        }

        return all;
    }
}

/// <summary>固定內容的 DNS 查詢替身；記錄查詢的順序。不查詢真正的 DNS。</summary>
internal sealed class FakeDns : IDnsServiceLookup
{
    private readonly ConcurrentQueue<string> _queries = new();

    public Dictionary<string, IReadOnlyList<DnsServiceRecord>> Services { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, IReadOnlyList<string>> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Queries => [.. _queries];

    public Task<IReadOnlyList<DnsServiceRecord>> GetServiceRecordsAsync(string name, CancellationToken cancellationToken)
    {
        _queries.Enqueue("SRV " + name);
        return Task.FromResult(Services.TryGetValue(name, out IReadOnlyList<DnsServiceRecord>? records) ? records : []);
    }

    public Task<IReadOnlyList<string>> GetTextRecordsAsync(string name, CancellationToken cancellationToken)
    {
        _queries.Enqueue("TXT " + name);
        return Task.FromResult(Texts.TryGetValue(name, out IReadOnlyList<string>? texts) ? texts : []);
    }
}

/// <summary>固定的現在時間；計時器仍使用系統時間。</summary>
internal sealed class FixedNow(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>把每一筆日誌的訊息、結構化的值與例外記錄成文字，供檢查日誌中沒有不該出現的資料。</summary>
internal sealed class RecordingLoggerFactory : ILoggerFactory
{
    private readonly ConcurrentQueue<string> _entries = new();

    public IReadOnlyList<string> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    private sealed class Logger(RecordingLoggerFactory owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = new StringBuilder().Append(logLevel).Append(": ").Append(formatter(state, exception));
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                foreach ((string key, object? value) in values)
                {
                    text.Append(" | ").Append(key).Append('=').Append(value);
                }
            }

            if (exception is not null)
            {
                text.Append(" | ").Append(exception);
            }

            owner._entries.Enqueue(text.ToString());
        }
    }
}
