using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MailDesk.Infrastructure.Tests.Reading;

/// <summary>退訂測試伺服器收到的一個請求：請求列、依收到順序的標頭與本體。</summary>
internal sealed record UnsubscribeRequest(string Method, string Path, IReadOnlyList<(string Name, string Value)> Headers, string Body)
{
    public string? Header(string name) =>
        Headers.Where(header => string.Equals(header.Name, name, StringComparison.OrdinalIgnoreCase)).Select(header => header.Value).FirstOrDefault();

    public IReadOnlyList<string> HeaderNames => [.. Headers.Select(header => header.Name.ToLowerInvariant()).Order(StringComparer.Ordinal)];
}

/// <summary>退訂測試伺服器對一個路徑的回應。</summary>
/// <param name="Status">狀態碼。</param>
internal sealed record UnsubscribeResponse(int Status)
{
    /// <summary>額外的回應標頭。</summary>
    public IReadOnlyList<(string Name, string Value)> Headers { get; init; } = [];

    /// <summary>設定時，送出回應之前等它完成。</summary>
    public Task? Hold { get; init; }
}

/// <summary>
/// 只綁定 127.0.0.1 的最小 HTTP/1.1 伺服器，每條連線只處理一個請求並在回應後關閉。
/// 依 <c>Content-Length</c> 讀取請求的本體，記錄每個請求完整的標頭（含名稱的大小寫與順序）與本體。
/// </summary>
internal sealed class UnsubscribeTestServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<string, UnsubscribeResponse> _routes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<UnsubscribeRequest> _requests = new();
    private readonly SemaphoreSlim _received = new(0);
    private readonly Task _acceptLoop;

    public UnsubscribeTestServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptLoopAsync();
    }

    public int Port { get; }

    public IReadOnlyList<UnsubscribeRequest> Requests => [.. _requests];

    public Uri Url(string path) => new($"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}{path}");

    public void Route(string path, UnsubscribeResponse response) => _routes[path] = response;

    /// <summary>等到伺服器收到下一個請求（讀完本體之後）。</summary>
    public Task WaitForRequestAsync(CancellationToken cancellationToken) => _received.WaitAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        try
        {
            await _acceptLoop;
        }
        catch (OperationCanceledException)
        {
        }

        _stopping.Dispose();
        _received.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stopping.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = HandleAsync(client);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                UnsubscribeRequest? request = await ReadRequestAsync(stream, _stopping.Token);
                if (request is null)
                {
                    return;
                }

                _requests.Enqueue(request);
                _received.Release();
                UnsubscribeResponse response = _routes.TryGetValue(request.Path, out UnsubscribeResponse? routed) ? routed : new UnsubscribeResponse(404);
                if (response.Hold is { } hold)
                {
                    await hold.WaitAsync(_stopping.Token);
                }

                var head = new StringBuilder($"HTTP/1.1 {response.Status} Status\r\n");
                foreach ((string name, string value) in response.Headers)
                {
                    head.Append(CultureInfo.InvariantCulture, $"{name}: {value}\r\n");
                }

                head.Append("Content-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), _stopping.Token);
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // 用戶端中止連線，或伺服器正在停止
            }
        }
    }

    private static async Task<UnsubscribeRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new List<byte>(4096);
        byte[] chunk = new byte[4096];
        int headEnd = -1;
        while (headEnd < 0)
        {
            int read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                return null;
            }

            buffer.AddRange(chunk.AsSpan(0, read));
            headEnd = Encoding.ASCII.GetString([.. buffer]).IndexOf("\r\n\r\n", StringComparison.Ordinal);
        }

        string head = Encoding.ASCII.GetString([.. buffer], 0, headEnd);
        string[] lines = head.Split("\r\n");
        string[] requestLine = lines[0].Split(' ');
        var headers = new List<(string, string)>();
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers.Add((line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }
        }

        int length = headers
            .Where(header => string.Equals(header.Item1, "Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(header => int.Parse(header.Item2, CultureInfo.InvariantCulture))
            .FirstOrDefault();
        int bodyStart = headEnd + 4;
        while (buffer.Count - bodyStart < length)
        {
            int read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                break;
            }

            buffer.AddRange(chunk.AsSpan(0, read));
        }

        string body = Encoding.ASCII.GetString([.. buffer], bodyStart, Math.Min(length, buffer.Count - bodyStart));
        return new UnsubscribeRequest(requestLine[0], requestLine[1], headers, body);
    }
}
