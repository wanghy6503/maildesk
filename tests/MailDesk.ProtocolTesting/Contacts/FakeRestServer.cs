using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace MailDesk.ProtocolTesting.Contacts;

/// <summary>假的 REST 服務收到的一個請求。</summary>
/// <param name="Method">HTTP 方法。</param>
/// <param name="Path">路徑（已解碼，不含查詢字串）。</param>
/// <param name="Query">查詢字串的參數（已解碼）。</param>
/// <param name="Headers">標頭，名稱不分大小寫，同名的只保留最後一個。</param>
/// <param name="Body">本文（UTF-8）。</param>
public sealed record FakeRestRequest(string Method, string Path, IReadOnlyDictionary<string, string> Query, IReadOnlyDictionary<string, string> Headers, string Body)
{
    /// <summary>本文解析成的 JSON 物件；沒有本文或不是 JSON 物件時為 <see langword="null"/>。</summary>
    public JsonObject? Json => Body.Length == 0 ? null : JsonNode.Parse(Body) as JsonObject;

    /// <summary>指定名稱的標頭；沒有時為 <see langword="null"/>。</summary>
    public string? Header(string name) => Headers.GetValueOrDefault(name);

    /// <summary>以 Bearer 帶來的權杖；沒有時為 <see langword="null"/>。</summary>
    public string? BearerToken => Header("Authorization") is { } value && value.StartsWith("Bearer ", StringComparison.Ordinal) ? value["Bearer ".Length..] : null;
}

/// <summary>假的 REST 服務的回應。</summary>
/// <param name="Status">狀態碼。</param>
/// <param name="Body">本文；沒有時為 <see langword="null"/>。</param>
public sealed record FakeRestResponse(int Status, JsonNode? Body = null)
{
    /// <summary>額外的標頭（例如 <c>Retry-After</c>）。</summary>
    public IReadOnlyList<(string Name, string Value)> Headers { get; init; } = [];

    public static FakeRestResponse Ok(JsonNode body) => new(200, body);

    public static FakeRestResponse NoContent { get; } = new(204);
}

/// <summary>
/// 只綁定 <c>127.0.0.1</c> 隨機連接埠的最小 HTTP/1.1 伺服器，讓 REST 供應者（Google People API、Microsoft Graph）的測試不連到任何真實的服務。
/// 每條連線只處理一個請求，回應帶 <c>Connection: close</c>。請求交給處理常式；<see cref="Inject"/> 可以讓符合條件的下一個請求改以指定的回應答覆（錯誤、限流）。
/// 每個請求在回應之前記錄到 <see cref="Requests"/>。
/// </summary>
public sealed class FakeRestServer : IAsyncDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private readonly List<FakeRestRequest> _requests = [];
    private readonly List<(Func<FakeRestRequest, bool> Match, FakeRestResponse Response)> _injected = [];
    private readonly List<Task> _handlers = [];
    private readonly Func<FakeRestRequest, FakeRestResponse> _handle;
    private readonly Task _acceptLoop;

    /// <param name="handle">處理請求；在持有伺服器的鎖時呼叫，所以處理常式不必自行同步。</param>
    public FakeRestServer(Func<FakeRestRequest, FakeRestResponse> handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _handle = handle;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseAddress = new Uri($"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}/");
        _acceptLoop = AcceptLoopAsync();
    }

    public int Port { get; }

    /// <summary>伺服器的根 <c>http://127.0.0.1:{連接埠}/</c>。</summary>
    public Uri BaseAddress { get; }

    /// <summary>收到的請求，依到達的順序。</summary>
    public IReadOnlyList<FakeRestRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>下一個符合 <paramref name="match"/> 的請求以 <paramref name="response"/> 答覆（只用一次，依加入的順序）。</summary>
    public void Inject(Func<FakeRestRequest, bool> match, FakeRestResponse response)
    {
        lock (_gate)
        {
            _injected.Add((match, response));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        await _acceptLoop;
        Task[] handlers;
        lock (_gate)
        {
            handlers = [.. _handlers];
        }

        await Task.WhenAll(handlers);
        _stopping.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stopping.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                return;
            }

            Task handler = HandleAsync(client);
            lock (_gate)
            {
                _handlers.Add(handler);
            }
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                FakeRestRequest? request = await ReadRequestAsync(stream, _stopping.Token);
                if (request is null)
                {
                    return;
                }

                FakeRestResponse response;
                lock (_gate)
                {
                    _requests.Add(request);
                    int index = _injected.FindIndex(item => item.Match(request));
                    if (index >= 0)
                    {
                        response = _injected[index].Response;
                        _injected.RemoveAt(index);
                    }
                    else
                    {
                        response = _handle(request);
                    }
                }

                await WriteResponseAsync(stream, response, _stopping.Token);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // 用戶端中斷或伺服器停止
            }
        }
    }

    private static async Task<FakeRestRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var header = new MemoryStream();
        byte[] one = new byte[1];
        while (!EndsWithBlankLine(header))
        {
            if (await stream.ReadAsync(one, cancellationToken) == 0 || header.Length > MaxHeaderBytes)
            {
                return null;
            }

            header.WriteByte(one[0]);
        }

        string[] lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        string[] requestLine = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        byte[] body = [];
        if (headers.TryGetValue("Content-Length", out string? length) && int.TryParse(length, CultureInfo.InvariantCulture, out int count) && count > 0)
        {
            body = new byte[count];
            await stream.ReadExactlyAsync(body, cancellationToken);
        }

        string target = requestLine[1];
        int question = target.IndexOf('?', StringComparison.Ordinal);
        string path = Uri.UnescapeDataString(question < 0 ? target : target[..question]);
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        if (question >= 0)
        {
            foreach (string pair in target[(question + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                string name = Uri.UnescapeDataString(equals < 0 ? pair : pair[..equals]);
                query[name] = equals < 0 ? string.Empty : Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' '));
            }
        }

        return new FakeRestRequest(requestLine[0], path, query, headers, Encoding.UTF8.GetString(body));
    }

    private static bool EndsWithBlankLine(MemoryStream header)
    {
        if (header.Length < 4)
        {
            return false;
        }

        byte[] buffer = header.GetBuffer();
        long end = header.Length;
        return buffer[end - 4] == '\r' && buffer[end - 3] == '\n' && buffer[end - 2] == '\r' && buffer[end - 1] == '\n';
    }

    private static async Task WriteResponseAsync(NetworkStream stream, FakeRestResponse response, CancellationToken cancellationToken)
    {
        byte[] body = response.Body is null ? [] : Encoding.UTF8.GetBytes(response.Body.ToJsonString());
        var head = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {response.Status} {Reason(response.Status)}\r\n")
            .Append(CultureInfo.InvariantCulture, $"Content-Length: {body.Length}\r\n")
            .Append("Connection: close\r\n");
        if (body.Length > 0)
        {
            head.Append("Content-Type: application/json; charset=utf-8\r\n");
        }

        foreach ((string name, string value) in response.Headers)
        {
            head.Append(CultureInfo.InvariantCulture, $"{name}: {value}\r\n");
        }

        head.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        201 => "Created",
        204 => "No Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        404 => "Not Found",
        409 => "Conflict",
        410 => "Gone",
        412 => "Precondition Failed",
        429 => "Too Many Requests",
        _ => "Status",
    };
}
