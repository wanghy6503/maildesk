using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MailDesk.ProtocolTesting.Ai;

/// <summary>
/// 可以編寫行為的 OpenAI 相容假伺服器：只綁定 <c>127.0.0.1</c> 的隨機連接埠，實作最小的 HTTP/1.1，
/// 讓 AI 的測試不連到任何真實的服務。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>端點在 <see cref="BaseAddress"/>（<c>http://127.0.0.1:{連接埠}/v1</c>）之下：<see cref="ChatCompletionsPath"/> 與 <see cref="ModelsPath"/>，也可以是任何其他路徑。</description></item>
/// <item><description>回應以路徑編寫：<see cref="Enqueue"/> 的回應依序各用一次，用完之後使用 <see cref="SetDefault"/> 的回應；兩者都沒有時回應 404 與 OpenAI 形式的錯誤。</description></item>
/// <item><description><see cref="FakeAiResponse"/> 可以指定每個片段的位元組、等待與延遲，本文的分界方式（chunked、Content-Length、以關閉連線結束），在任意位元組切斷（正常關閉或重設），以及狀態碼與標頭（錯誤、<c>Retry-After</c>、轉址）。</description></item>
/// <item><description>每個請求（方法、路徑、標頭與完整的本文）在回應之前記錄到 <see cref="Requests"/>；<see cref="ConnectionCount"/> 是接受過的連線數，用來證明某個伺服器從未被連線（例如轉址的目標）。</description></item>
/// <item><description>每條連線只處理一個請求，回應時帶 <c>Connection: close</c>，回應結束後關閉。</description></item>
/// </list>
/// 處置時停止接受連線、放棄所有等待中的回應並等候進行中的連線結束。
/// </remarks>
public sealed class FakeOpenAiServer : IAsyncDisposable
{
    /// <summary>API 的根路徑。</summary>
    public const string ApiRoot = "/v1";

    /// <summary>對話完成的路徑。</summary>
    public const string ChatCompletionsPath = ApiRoot + "/chat/completions";

    /// <summary>模型清單的路徑。</summary>
    public const string ModelsPath = ApiRoot + "/models";

    private const int MaxLineBytes = 64 * 1024;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Queue<FakeAiResponse>> _scripted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeAiResponse> _defaults = new(StringComparer.Ordinal);
    private readonly List<FakeAiRequest> _requests = [];
    private readonly List<Task> _handlers = [];
    private readonly Task _acceptLoop;
    private int _connectionCount;

    public FakeOpenAiServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseAddress = Url(ApiRoot);
        _acceptLoop = AcceptLoopAsync();
    }

    /// <summary>綁定的連接埠。</summary>
    public int Port { get; }

    /// <summary>API 的基底網址 <c>http://127.0.0.1:{連接埠}/v1</c>（沒有結尾的斜線），作為 OpenAI 相容連線的基底。</summary>
    public Uri BaseAddress { get; }

    /// <summary>接受過的連線數（含沒有送出完整請求的連線）。</summary>
    public int ConnectionCount => Volatile.Read(ref _connectionCount);

    /// <summary>收到的請求，依到達的順序。</summary>
    public IReadOnlyList<FakeAiRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>這個伺服器上的路徑的完整網址。</summary>
    public Uri Url(string path) => new($"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}{path}");

    /// <summary>對 <paramref name="path"/> 的下一個請求以 <paramref name="response"/> 回應（只用一次，依加入的順序）。</summary>
    public void Enqueue(string path, FakeAiResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        lock (_gate)
        {
            if (!_scripted.TryGetValue(path, out Queue<FakeAiResponse>? queue))
            {
                queue = new Queue<FakeAiResponse>();
                _scripted.Add(path, queue);
            }

            queue.Enqueue(response);
        }
    }

    /// <summary><paramref name="path"/> 沒有排定的回應時使用 <paramref name="response"/>（每次都用）。</summary>
    public void SetDefault(string path, FakeAiResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        lock (_gate)
        {
            _defaults[path] = response;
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
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            catch (InvalidOperationException) when (_stopping.IsCancellationRequested)
            {
                // 停止發生在兩次接受之間：接聽已經關閉，下一次接受會回報「沒有在接聽」
                return;
            }

            Interlocked.Increment(ref _connectionCount);
            Task handler = HandleAsync(client);
            lock (_gate)
            {
                _handlers.RemoveAll(task => task.IsCompleted);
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
                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                FakeAiRequest? request = await ReadRequestAsync(new InputBuffer(stream), _stopping.Token);
                if (request is null)
                {
                    return;
                }

                FakeAiResponse response;
                lock (_gate)
                {
                    _requests.Add(request);
                    response = Next(request.Path.Split('?')[0]);
                }

                await WriteResponseAsync(client.Client, stream, response, _stopping.Token);
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
            {
                // 用戶端中止連線、請求的格式不對，或伺服器正在停止
            }
        }
    }

    /// <summary>必須在持有 <see cref="_gate"/> 時呼叫。</summary>
    private FakeAiResponse Next(string path)
    {
        if (_scripted.TryGetValue(path, out Queue<FakeAiResponse>? queue) && queue.Count > 0)
        {
            return queue.Dequeue();
        }

        return _defaults.TryGetValue(path, out FakeAiResponse? fallback)
            ? fallback
            : FakeAiResponse.Error(404, "not_found_error", null, "No response is scripted for this path.");
    }

    private static async Task<FakeAiRequest?> ReadRequestAsync(InputBuffer input, CancellationToken cancellationToken)
    {
        string? requestLine = await input.ReadLineAsync(cancellationToken);
        if (requestLine is null)
        {
            return null;
        }

        string[] parts = requestLine.Split(' ');
        if (parts.Length != 3)
        {
            throw new InvalidDataException("The request line is malformed.");
        }

        List<(string Name, string Value)> headers = [];
        while (await input.ReadLineAsync(cancellationToken) is { Length: > 0 } line)
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers.Add((line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }
        }

        string? Header(string name) =>
            headers.Where(header => string.Equals(header.Name, name, StringComparison.OrdinalIgnoreCase)).Select(header => header.Value).FirstOrDefault();

        byte[]? body;
        if (string.Equals(Header("Transfer-Encoding"), "chunked", StringComparison.OrdinalIgnoreCase))
        {
            body = await ReadChunkedBodyAsync(input, cancellationToken);
        }
        else
        {
            int length = Header("Content-Length") is { } declared ? int.Parse(declared, CultureInfo.InvariantCulture) : 0;
            body = await input.ReadBytesAsync(length, cancellationToken);
        }

        return body is null ? null : new FakeAiRequest(parts[0], parts[1], headers, body);
    }

    private static async Task<byte[]?> ReadChunkedBodyAsync(InputBuffer input, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        while (true)
        {
            string? sizeLine = await input.ReadLineAsync(cancellationToken);
            if (sizeLine is null)
            {
                return null;
            }

            int size = int.Parse(sizeLine.Split(';')[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (size == 0)
            {
                // 結尾的標頭（通常沒有）直到空行
                while (await input.ReadLineAsync(cancellationToken) is { Length: > 0 })
                {
                }

                return body.ToArray();
            }

            byte[]? data = await input.ReadBytesAsync(size, cancellationToken);
            if (data is null || await input.ReadLineAsync(cancellationToken) is null)
            {
                return null;
            }

            body.Write(data);
        }
    }

    private static async Task WriteResponseAsync(Socket socket, NetworkStream stream, FakeAiResponse response, CancellationToken cancellationToken)
    {
        if (response.Hold is { } hold)
        {
            await hold.WaitAsync(cancellationToken);
        }

        var head = new StringBuilder().Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {response.Status} Fake\r\n");
        if (response.ContentType is not null)
        {
            head.Append(CultureInfo.InvariantCulture, $"Content-Type: {response.ContentType}\r\n");
        }

        foreach ((string name, string value) in response.Headers)
        {
            head.Append(CultureInfo.InvariantCulture, $"{name}: {value}\r\n");
        }

        switch (response.Framing)
        {
            case FakeAiBodyFraming.Chunked:
                head.Append("Transfer-Encoding: chunked\r\n");
                break;
            case FakeAiBodyFraming.ContentLength:
                head.Append(CultureInfo.InvariantCulture, $"Content-Length: {response.Body.Length}\r\n");
                break;
        }

        head.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head.ToString()), cancellationToken);

        int sent = 0;
        int? limit = response.DisconnectAfterBytes;
        foreach (FakeAiSegment segment in response.Segments)
        {
            if (segment.Gate is { } gate)
            {
                await gate.WaitAsync(cancellationToken);
            }

            if (segment.Delay > TimeSpan.Zero)
            {
                await Task.Delay(segment.Delay, cancellationToken);
            }

            ReadOnlyMemory<byte> bytes = segment.Bytes;
            if (limit is { } cut && sent + bytes.Length > cut)
            {
                // 切斷發生在要送出超過上限的位元組時，所以這個片段的等待已經先發生
                await WriteBodyAsync(stream, bytes[..(cut - sent)], response.Framing, cancellationToken);
                Disconnect(socket, response.ResetOnDisconnect);
                return;
            }

            await WriteBodyAsync(stream, bytes, response.Framing, cancellationToken);
            sent += bytes.Length;
        }

        if (limit is { } end && sent >= end)
        {
            // 上限等於本文長度：內容完整，但分界沒有結束（沒有 chunked 的結尾區塊）
            Disconnect(socket, response.ResetOnDisconnect);
            return;
        }

        if (response.Framing == FakeAiBodyFraming.Chunked)
        {
            await stream.WriteAsync("0\r\n\r\n"u8.ToArray(), cancellationToken);
        }

        socket.Shutdown(SocketShutdown.Send);
    }

    private static async Task WriteBodyAsync(NetworkStream stream, ReadOnlyMemory<byte> bytes, FakeAiBodyFraming framing, CancellationToken cancellationToken)
    {
        if (bytes.IsEmpty)
        {
            // 空的 HTTP 區塊代表本文結束，所以空的片段不寫出任何東西
            return;
        }

        if (framing != FakeAiBodyFraming.Chunked)
        {
            await stream.WriteAsync(bytes, cancellationToken);
            return;
        }

        await stream.WriteAsync(Encoding.ASCII.GetBytes(bytes.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n"), cancellationToken);
        await stream.WriteAsync(bytes, cancellationToken);
        await stream.WriteAsync("\r\n"u8.ToArray(), cancellationToken);
    }

    private static void Disconnect(Socket socket, bool reset)
    {
        if (reset)
        {
            // 逗留時間為零的關閉送出 RST，用戶端讀到的是連線被重設
            socket.LingerState = new LingerOption(true, 0);
            socket.Close();
            return;
        }

        socket.Shutdown(SocketShutdown.Send);
    }

    /// <summary>從連線讀取請求：可以讀一行（CRLF 結尾）或指定數量的位元組，多讀的部分保留給下一次。</summary>
    private sealed class InputBuffer(NetworkStream stream)
    {
        private byte[] _data = new byte[8192];
        private int _offset;
        private int _count;

        /// <summary>讀一行（不含 CRLF）；連線在一行完整之前結束時是 <see langword="null"/>。</summary>
        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                int end = _data.AsSpan(_offset, _count).IndexOf("\r\n"u8);
                if (end >= 0)
                {
                    string line = Encoding.UTF8.GetString(_data, _offset, end);
                    Consume(end + 2);
                    return line;
                }

                if (_count > MaxLineBytes)
                {
                    throw new InvalidDataException("A request line is too long.");
                }

                if (!await FillAsync(cancellationToken))
                {
                    return null;
                }
            }
        }

        /// <summary>讀 <paramref name="length"/> 個位元組；連線在讀完之前結束時是 <see langword="null"/>。</summary>
        public async Task<byte[]?> ReadBytesAsync(int length, CancellationToken cancellationToken)
        {
            while (_count < length)
            {
                if (!await FillAsync(cancellationToken))
                {
                    return null;
                }
            }

            byte[] bytes = _data.AsSpan(_offset, length).ToArray();
            Consume(length);
            return bytes;
        }

        private void Consume(int length)
        {
            _offset += length;
            _count -= length;
        }

        private async Task<bool> FillAsync(CancellationToken cancellationToken)
        {
            if (_offset > 0)
            {
                Buffer.BlockCopy(_data, _offset, _data, 0, _count);
                _offset = 0;
            }

            if (_count == _data.Length)
            {
                Array.Resize(ref _data, _data.Length * 2);
            }

            int read = await stream.ReadAsync(_data.AsMemory(_count), cancellationToken);
            _count += read;
            return read > 0;
        }
    }
}
