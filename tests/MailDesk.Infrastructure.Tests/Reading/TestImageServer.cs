using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MailDesk.Infrastructure.Reading;

namespace MailDesk.Infrastructure.Tests.Reading;

/// <summary>測試伺服器收到的一個請求。</summary>
internal sealed record ReceivedRequest(string Method, string Host, string Path, IReadOnlyDictionary<string, string> Headers)
{
    public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
}

/// <summary>測試伺服器對一個路徑的回應。</summary>
/// <param name="Status">狀態碼。</param>
/// <param name="Body">內容；<see cref="StreamBytes"/> 大於零時不使用。</param>
/// <param name="ContentType">宣告的型別；<see langword="null"/> 時不送出。</param>
internal sealed record TestResponse(int Status, byte[] Body, string? ContentType)
{
    /// <summary>額外的回應標頭。</summary>
    public IReadOnlyList<(string Name, string Value)> Headers { get; init; } = [];

    /// <summary>設定時，送出回應之前等它完成。</summary>
    public Task? Hold { get; init; }

    /// <summary>大於零時不送 Content-Length，以 PNG 的開頭加上這麼多位元組的內容分段送出，直到用戶端中止或送完。</summary>
    public long StreamBytes { get; init; }

    /// <summary>送出的 Content-Length；<see langword="null"/> 時依內容計算。</summary>
    public long? DeclaredLength { get; init; }

    public static TestResponse Image(byte[] body, string contentType = "image/png") => new(200, body, contentType);

    public static TestResponse Redirect(string location) => new(302, [], null) { Headers = [("Location", location)] };
}

/// <summary>
/// 只綁定 127.0.0.1 的最小 HTTP/1.1 伺服器，每條連線只處理一個請求並在回應後關閉。
/// 記錄每個請求的標頭、同時處理中的請求數的最大值，以及大量內容實際送出的位元組數（用來確認用戶端讀取時就中止）。
/// </summary>
internal sealed class TestImageServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<string, TestResponse> _routes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<ReceivedRequest> _requests = new();
    private readonly Task _acceptLoop;
    private int _active;
    private int _maxActive;
    private long _streamedBytes;
    private int _connections;

    public TestImageServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptLoopAsync();
    }

    public int Port { get; }

    public IReadOnlyList<ReceivedRequest> Requests => [.. _requests];

    public int Connections => Volatile.Read(ref _connections);

    public int MaxConcurrentRequests => Volatile.Read(ref _maxActive);

    public int ActiveRequests => Volatile.Read(ref _active);

    /// <summary>以 <see cref="TestResponse.StreamBytes"/> 送出的內容實際寫出的位元組數。</summary>
    public long StreamedBytes => Interlocked.Read(ref _streamedBytes);

    public void Route(string path, TestResponse response) => _routes[path] = response;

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

            Interlocked.Increment(ref _connections);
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
                string? head = await ReadHeadAsync(stream, _stopping.Token);
                if (head is null)
                {
                    return;
                }

                ReceivedRequest request = Parse(head);
                _requests.Enqueue(request);
                int active = Interlocked.Increment(ref _active);
                InterlockedMax(ref _maxActive, active);
                try
                {
                    TestResponse response = _routes.TryGetValue(request.Path, out TestResponse? routed)
                        ? routed
                        : new TestResponse(404, [], "text/plain");
                    if (response.Hold is { } hold)
                    {
                        await hold.WaitAsync(_stopping.Token);
                    }

                    await WriteAsync(stream, response, _stopping.Token);
                }
                finally
                {
                    Interlocked.Decrement(ref _active);
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // 用戶端中止連線，或伺服器正在停止
            }
        }
    }

    private async Task WriteAsync(NetworkStream stream, TestResponse response, CancellationToken cancellationToken)
    {
        var header = new StringBuilder($"HTTP/1.1 {response.Status} Status\r\n");
        if (response.ContentType is not null)
        {
            header.Append(CultureInfo.InvariantCulture, $"Content-Type: {response.ContentType}\r\n");
        }

        foreach ((string name, string value) in response.Headers)
        {
            header.Append(CultureInfo.InvariantCulture, $"{name}: {value}\r\n");
        }

        if (response.StreamBytes > 0)
        {
            header.Append("Connection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), cancellationToken);
            await stream.WriteAsync(ImageBytes.PngHeader, cancellationToken);
            byte[] chunk = new byte[64 * 1024];
            for (long sent = 0; sent < response.StreamBytes; sent += chunk.Length)
            {
                await stream.WriteAsync(chunk, cancellationToken);
                Interlocked.Add(ref _streamedBytes, chunk.Length);
            }

            return;
        }

        header.Append(CultureInfo.InvariantCulture, $"Content-Length: {response.DeclaredLength ?? response.Body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), cancellationToken);
        await stream.WriteAsync(response.Body, cancellationToken);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current = Volatile.Read(ref target);
        while (value > current)
        {
            int previous = Interlocked.CompareExchange(ref target, value, current);
            if (previous == current)
            {
                return;
            }

            current = previous;
        }
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[16 * 1024];
        int length = 0;
        while (length < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
            {
                return null;
            }

            length += read;
            string text = Encoding.ASCII.GetString(buffer, 0, length);
            int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0)
            {
                return text[..end];
            }
        }

        return null;
    }

    private static ReceivedRequest Parse(string head)
    {
        string[] lines = head.Split("\r\n");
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

        return new ReceivedRequest(requestLine[0], headers.GetValueOrDefault("Host") ?? string.Empty, requestLine[1], headers);
    }
}

/// <summary>測試用的圖片內容：只有格式的開頭與填充，足以讓格式判斷成立。</summary>
internal static class ImageBytes
{
    public static readonly byte[] PngHeader = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Png(int length = 64) => [.. PngHeader, .. new byte[Math.Max(0, length - PngHeader.Length)]];

    public static byte[] Jpeg => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01];

    public static byte[] Gif87 => Encoding.ASCII.GetBytes("GIF87a\u0001\u0000\u0001\u0000\u0000\u0000");

    public static byte[] Gif89 => Encoding.ASCII.GetBytes("GIF89a\u0001\u0000\u0001\u0000\u0000\u0000");

    public static byte[] WebP => [.. Encoding.ASCII.GetBytes("RIFF"), 0x1A, 0, 0, 0, .. Encoding.ASCII.GetBytes("WEBPVP8 ")];

    public static byte[] Html => Encoding.UTF8.GetBytes("<!doctype html><html><body><script>alert(1)</script></body></html>");

    public static byte[] Svg => Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"><rect width=\"10\" height=\"10\"/></svg>");
}

/// <summary>
/// 測試用的名稱解析與連線：測試用的主機名稱解析成指定的位址；只有公開的測試位址（203.0.113.0/24）會被導向本機的測試伺服器。
/// 被要求連線到其他位址就記錄下來並失敗，所以測試可以確認被拒絕的位址根本沒有嘗試連線。
/// </summary>
internal sealed class TestNetwork(TestImageServer server)
{
    private readonly ConcurrentDictionary<string, IPAddress[]> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<IPEndPoint> _connectAttempts = new();

    public IReadOnlyList<IPEndPoint> ConnectAttempts => [.. _connectAttempts];

    public void Map(string host, params string[] addresses) => _names[host] = [.. addresses.Select(IPAddress.Parse)];

    public RemoteImageNetwork Network => new(ResolveAsync, ConnectAsync);

    private ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
        _names.TryGetValue(host, out IPAddress[]? addresses)
            ? ValueTask.FromResult(addresses)
            : ValueTask.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound));

    private async ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        _connectAttempts.Enqueue(endpoint);
        byte[] bytes = endpoint.Address.GetAddressBytes();
        if (bytes is not [203, 0, 113, _])
        {
            throw new SocketException((int)SocketError.ConnectionRefused);
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, server.Port), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
