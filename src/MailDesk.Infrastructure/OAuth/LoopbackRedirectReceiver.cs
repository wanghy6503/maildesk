using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>授權端點經由轉址帶回、state 相符的結果：授權碼，或錯誤代碼。<see cref="ToString"/> 不輸出授權碼。</summary>
internal sealed class LoopbackRedirect(string? code, string? error)
{
    public string? Code { get; } = code;

    public string? Error { get; } = error;

    public override string ToString() => Error is null ? "authorization code received" : "authorization error received";
}

/// <summary>
/// 本機轉址接收器：以 <see cref="TcpListener"/> 在回送位址、作業系統指派的埠上監聽，等待一個 state 相符的請求。
/// 不使用 <c>HttpListener</c>：它經由 HTTP.sys，一般使用者能註冊的前置詞依位址而異。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>只處理 <c>GET</c> 與描述中的路徑；其他方法回應 405、其他路徑回應 404，繼續等待。</item>
/// <item>state 不符、缺少或重複時回應 400，不接受其中的授權碼，繼續等待。</item>
/// <item>state 相符時回應不含指令碼的靜態頁面，然後交出結果並停止監聽。</item>
/// <item>
/// 每個連線獨立處理，讀取有 10 秒與 8 KiB 的上限；卡住或送出垃圾的連線只會讓它自己被關閉，不影響其他連線。
/// 每個連線只處理一個請求，回應後關閉。
/// </item>
/// <item>主機名稱是 <c>localhost</c> 時同時在 <c>127.0.0.1</c> 與 <c>::1</c> 的同一個埠監聽，後者無法建立時只用前者。</item>
/// </list>
/// </remarks>
internal sealed partial class LoopbackRedirectReceiver : IAsyncDisposable
{
    internal const int MaxRequestBytes = 8 * 1024;

    internal static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(10);

    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();

    /// <summary>轉址中只能出現一次的參數。</summary>
    private static readonly string[] SingleValueParameters = ["state", "code", "error"];

    private readonly IReadOnlyList<TcpListener> _listeners;
    private readonly string _path;
    private readonly byte[] _expectedState;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource<LoopbackRedirect> _redirect = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task[] _acceptLoops;
    private readonly Reply _completed;
    private readonly Reply _notCompleted;
    private int _rejected;

    private LoopbackRedirectReceiver(IReadOnlyList<TcpListener> listeners, OAuthProviderDescriptor descriptor, string expectedState, TimeProvider time, ILogger logger)
    {
        _listeners = listeners;
        _path = descriptor.RedirectPath;
        _expectedState = Encoding.UTF8.GetBytes(expectedState);
        _time = time;
        _logger = logger;
        Port = ((IPEndPoint)listeners[0].LocalEndpoint).Port;
        RedirectUri = descriptor.RedirectUriFor(Port);

        // 頁面使用開始登入時的介面文化；接受連線的執行緒不一定帶著它
        CultureInfo culture = CultureInfo.CurrentUICulture;
        _completed = Reply.Page(culture, RedirectPageText.CompletedHeading(culture), RedirectPageText.CompletedMessage(culture));
        _notCompleted = Reply.Page(culture, RedirectPageText.NotCompletedHeading(culture), RedirectPageText.NotCompletedMessage(culture));
        CancellationToken stopping = _stopping.Token;

        // 接受迴圈在執行緒集區上執行，不佔用呼叫端的同步內容
        _acceptLoops = [.. listeners.Select(listener => Task.Run(() => AcceptLoopAsync(listener, stopping)))];
    }

    /// <summary>轉址位址，與授權請求、權杖交換中的 <c>redirect_uri</c> 逐字相同。</summary>
    public string RedirectUri { get; }

    public int Port { get; }

    /// <summary>是否也在 IPv6 的回送位址監聽。</summary>
    public bool ListensOnIPv6 => _listeners.Count > 1;

    /// <summary>路徑正確、但因 state 不符、缺少或重複，或沒有授權碼而被拒絕的請求數。</summary>
    public int RejectedRedirects => Volatile.Read(ref _rejected);

    /// <summary>開始監聽。</summary>
    /// <exception cref="SocketException">無法在回送位址監聽。</exception>
    public static LoopbackRedirectReceiver Start(OAuthProviderDescriptor descriptor, string expectedState, TimeProvider time, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrEmpty(expectedState);
        var listeners = new List<TcpListener>();
        try
        {
            TcpListener ipv4 = Listen(IPAddress.Loopback, 0);
            listeners.Add(ipv4);
            if (descriptor.RedirectHost == "localhost")
            {
                // 瀏覽器可能把 localhost 解析成 ::1；在同一個埠上監聽，無法建立（沒有 IPv6 或埠被佔用）時只用 IPv4
                try
                {
                    listeners.Add(Listen(IPAddress.IPv6Loopback, ((IPEndPoint)ipv4.LocalEndpoint).Port));
                }
                catch (SocketException exception)
                {
                    IPv6Unavailable(logger, exception.SocketErrorCode);
                }
            }

            return new LoopbackRedirectReceiver(listeners, descriptor, expectedState, time, logger);
        }
        catch
        {
            foreach (TcpListener listener in listeners)
            {
                listener.Dispose();
            }

            throw;
        }
    }

    /// <summary>等待 state 相符的轉址。</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public Task<LoopbackRedirect> ReceiveAsync(CancellationToken cancellationToken) => _redirect.Task.WaitAsync(cancellationToken);

    /// <summary>停止監聽並中止仍在處理的連線。</summary>
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        foreach (TcpListener listener in _listeners)
        {
            listener.Dispose();
        }

        await Task.WhenAll(_acceptLoops).ConfigureAwait(false);
        _stopping.Dispose();
    }

    private static TcpListener Listen(IPAddress address, int port)
    {
        var listener = new TcpListener(address, port);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // 不讓其他程式以位址重用綁定同一個埠搶走轉址
                listener.ExclusiveAddressUse = true;
            }

            listener.Start();
            return listener;
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stopping).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException exception)
            {
                if (stopping.IsCancellationRequested)
                {
                    return;
                }

                // 用戶端在被接受之前就中斷了連線之類的情形，不影響之後的連線
                AcceptFailed(_logger, exception.SocketErrorCode);
                continue;
            }

            // 每個連線獨立處理，接受迴圈立刻回去等待下一個連線
            _ = HandleAsync(client, stopping);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken stopping)
    {
        using (client)
        {
            using var timeout = new CancellationTokenSource(ConnectionTimeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, stopping);
            try
            {
                NetworkStream stream = client.GetStream();
                (byte[]? head, bool tooLarge) = await ReadHeadAsync(stream, linked.Token).ConfigureAwait(false);
                if (head is null && !tooLarge)
                {
                    // 連線在送出完整的請求之前就關閉了
                    return;
                }

                (Reply reply, LoopbackRedirect? redirect) = tooLarge ? (Reply.TooLarge, null) : Evaluate(head!);
                if (reply.Rejection is { } rejection)
                {
                    RequestRejected(_logger, reply.Status, rejection);
                }

                try
                {
                    await stream.WriteAsync(reply.Bytes, linked.Token).ConfigureAwait(false);
                    client.Client.Shutdown(SocketShutdown.Send);
                    DiscardReceivedInput(client.Client);
                }
                catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
                {
                    // 瀏覽器已經關閉了連線；授權碼仍然有效，結果照常交出
                }

                if (redirect is not null)
                {
                    _redirect.TrySetResult(redirect);
                }
            }
            catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
            {
                RequestRejected(_logger, 0, "read-timeout");
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // 停止監聽，或連線異常中斷：只關閉這個連線
            }
        }
    }

    /// <summary>
    /// 丟掉已經收到但沒有讀取的位元組（例如超過上限的請求的其餘部分）。關閉時接收緩衝區還有資料，
    /// 作業系統會以重設結束連線，對方可能因此讀不到已經送出的回應。只讀取已經到達的資料，不等待。
    /// </summary>
    private static void DiscardReceivedInput(Socket socket)
    {
        byte[] scratch = new byte[4096];
        int discarded = 0;
        while (socket.Available > 0 && discarded < 16 * MaxRequestBytes)
        {
            int read = socket.Receive(scratch);
            if (read == 0)
            {
                return;
            }

            discarded += read;
        }
    }

    /// <summary>讀到標頭結束的空行為止，最多 <see cref="MaxRequestBytes"/> 位元組。</summary>
    /// <returns>標頭的位元組；連線在標頭結束前關閉時為 <see langword="null"/>，超過上限時 tooLarge 為真。</returns>
    private static async Task<(byte[]? Head, bool TooLarge)> ReadHeadAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[MaxRequestBytes];
        int length = 0;
        while (length < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return (null, false);
            }

            int searchFrom = Math.Max(0, length - (HeaderTerminator.Length - 1));
            length += read;
            int end = buffer.AsSpan(searchFrom, length - searchFrom).IndexOf(HeaderTerminator);
            if (end >= 0)
            {
                return (buffer[..(searchFrom + end)], false);
            }
        }

        return (null, true);
    }

    private (Reply Reply, LoopbackRedirect? Redirect) Evaluate(byte[] head)
    {
        // 請求行只能是 ASCII；以 Latin-1 解碼，任何位元組都對應一個字元，不會在解碼時失敗
        string text = Encoding.Latin1.GetString(head);
        int lineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
        string[] parts = (lineEnd < 0 ? text : text[..lineEnd]).Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || parts[1].Length == 0 || parts[1][0] != '/')
        {
            return (Reply.BadRequest("malformed"), null);
        }

        if (parts[0] != "GET")
        {
            return (Reply.MethodNotAllowed, null);
        }

        string target = parts[1];
        int queryStart = target.IndexOf('?', StringComparison.Ordinal);
        string path = queryStart < 0 ? target : target[..queryStart];
        if (!string.Equals(path, _path, StringComparison.Ordinal))
        {
            return (Reply.NotFound, null);
        }

        Dictionary<string, List<string>> query = ParseQuery(queryStart < 0 ? string.Empty : target[(queryStart + 1)..]);
        if (SingleValueParameters.Any(name => query.TryGetValue(name, out List<string>? values) && values!.Count > 1))
        {
            // 每個參數只能出現一次；重複的參數可能是想混入另一個值
            return Reject("duplicate-parameter");
        }

        if (!query.TryGetValue("state", out List<string>? states))
        {
            return Reject("state-missing");
        }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(states[0]), _expectedState))
        {
            return Reject("state-mismatch");
        }

        if (query.TryGetValue("error", out List<string>? errors))
        {
            return (_notCompleted, new LoopbackRedirect(null, errors[0]));
        }

        if (query.TryGetValue("code", out List<string>? codes) && codes[0].Length > 0)
        {
            return (_completed, new LoopbackRedirect(codes[0], null));
        }

        return Reject("code-missing");
    }

    private (Reply Reply, LoopbackRedirect? Redirect) Reject(string reason)
    {
        Interlocked.Increment(ref _rejected);
        return (Reply.BadRequest(reason), null);
    }

    /// <summary>以 application/x-www-form-urlencoded 的規則解析查詢字串：<c>+</c> 是空白，百分比編碼以 UTF-8 解碼。</summary>
    private static Dictionary<string, List<string>> ParseQuery(string query)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            string name = Decode(equals < 0 ? pair : pair[..equals]);
            string value = equals < 0 ? string.Empty : Decode(pair[(equals + 1)..]);
            if (!result.TryGetValue(name, out List<string>? values))
            {
                values = [];
                result.Add(name, values);
            }

            values.Add(value);
        }

        return result;
    }

    private static string Decode(string component) => Uri.UnescapeDataString(component.Replace('+', ' '));

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth redirect receiver listens on IPv4 only ({SocketError})")]
    private static partial void IPv6Unavailable(ILogger logger, SocketError socketError);

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth redirect request rejected with {Status} ({Rejection})")]
    private static partial void RequestRejected(ILogger logger, int status, string rejection);

    [LoggerMessage(Level = LogLevel.Debug, Message = "OAuth redirect receiver could not accept a connection ({SocketError})")]
    private static partial void AcceptFailed(ILogger logger, SocketError socketError);

    /// <summary>一個完整的 HTTP 回應。頁面不含指令碼，也不引用任何外部資源，所以不會把網址中的授權碼帶到別處。</summary>
    private sealed class Reply
    {
        private Reply(int status, string reason, string contentType, string body, string? rejection, string? extraHeader = null)
        {
            Status = status;
            Rejection = rejection;
            byte[] content = Encoding.UTF8.GetBytes(body);
            string headers =
                $"HTTP/1.1 {status} {reason}\r\n"
                + $"Content-Type: {contentType}\r\n"
                + $"Content-Length: {content.Length}\r\n"
                + "Cache-Control: no-store\r\n"
                + "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\n"
                + "Referrer-Policy: no-referrer\r\n"
                + "X-Content-Type-Options: nosniff\r\n"
                + (extraHeader is null ? string.Empty : extraHeader + "\r\n")
                + "Connection: close\r\n\r\n";
            Bytes = [.. Encoding.ASCII.GetBytes(headers), .. content];
        }

        public static Reply NotFound { get; } = new(404, "Not Found", "text/plain; charset=utf-8", "Not found.", "wrong-path");

        public static Reply MethodNotAllowed { get; } = new(405, "Method Not Allowed", "text/plain; charset=utf-8", "Method not allowed.", "method", "Allow: GET");

        public static Reply TooLarge { get; } = new(431, "Request Header Fields Too Large", "text/plain; charset=utf-8", "Request too large.", "too-large");

        public int Status { get; }

        /// <summary>拒絕的原因，寫入日誌；接受的請求為 <see langword="null"/>。</summary>
        public string? Rejection { get; }

        public byte[] Bytes { get; }

        public static Reply BadRequest(string rejection) => new(400, "Bad Request", "text/plain; charset=utf-8", "Bad request.", rejection);

        /// <summary>請使用者回到 MailDesk 的靜態頁面。文字來自資源檔，仍以 HTML 編碼，頁面中不放任何來自請求的內容。</summary>
        public static Reply Page(CultureInfo culture, string heading, string message)
        {
            string body =
                "<!DOCTYPE html>\n"
                + $"<html lang=\"{WebUtility.HtmlEncode(culture.Name)}\">\n"
                + "<head><meta charset=\"utf-8\"><title>MailDesk</title>\n"
                + "<style>body{font-family:system-ui,sans-serif;max-width:36rem;margin:4rem auto;padding:0 1rem;line-height:1.6}</style></head>\n"
                + $"<body><h1>{WebUtility.HtmlEncode(heading)}</h1><p>{WebUtility.HtmlEncode(message)}</p></body>\n"
                + "</html>\n";
            return new Reply(200, "OK", "text/html; charset=utf-8", body, null);
        }
    }
}
