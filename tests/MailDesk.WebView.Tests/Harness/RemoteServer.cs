using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MailDesk.WebView.Tests.Harness;

public sealed record RemoteRequest(string Method, string Target, bool Secure, IReadOnlyDictionary<string, string> Headers)
{
    public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
}

/// <summary>
/// 扮演「遠端伺服器」的本機監聽器，只綁定 127.0.0.1 的臨時連接埠，同一個埠同時接受 HTTP 與 HTTPS。
/// 測試把保留網域對應到這裡，因此任何漏出防護的請求都會在這裡留下紀錄，而不會離開本機。
/// 連線數與請求數分開計算：預先連線只開 TCP 連線而不送出請求，也必須看得見。
/// HTTPS 使用執行時產生的自簽憑證：瀏覽器不信任它（漏出的請求只會留下連線紀錄），
/// 只有主機代為取得遠端資源的用戶端被設定為信任它。
/// </summary>
public sealed class RemoteServer : IAsyncDisposable
{
    /// <summary>1x1 透明 GIF。</summary>
    private static readonly byte[] Pixel = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

    /// <summary>有固定尺寸的 SVG 圖片，用來從框架高度的變化證明圖片確實被排版。</summary>
    private static readonly byte[] Picture = Encoding.UTF8.GetBytes(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"240\" height=\"320\"><rect width=\"240\" height=\"320\" fill=\"#36c\"/></svg>");

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentQueue<RemoteRequest> _requests = new();
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly Task _acceptLoop;
    private int _connections;

    public RemoteServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptLoopAsync();
    }

    public int Port { get; }

    /// <summary>扮演寄件者網站的來源。</summary>
    public string RemoteOrigin => $"https://remote.example.com:{Port}";

    /// <summary>扮演追蹤服務的第二個來源，用來區分不同來源。</summary>
    public string TrackerOrigin => $"https://tracker.example.net:{Port}";

    /// <summary>同一個寄件者網站的純 HTTP 來源，用來觀察混合內容的處理。</summary>
    public string RemoteHttpOrigin => $"http://remote.example.com:{Port}";

    public string CertificateThumbprint => _certificate.Thumbprint;

    public int Connections => Volatile.Read(ref _connections);

    public IReadOnlyList<RemoteRequest> Requests => [.. _requests];

    public void Reset()
    {
        _requests.Clear();
        Interlocked.Exchange(ref _connections, 0);
    }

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
        _certificate.Dispose();
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=remote.example.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("remote.example.com");
        names.AddDnsName("tracker.example.net");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        using X509Certificate2 created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Windows 的 TLS 堆疊無法使用暫存金鑰，匯出再匯入成可用的憑證
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12), password: null);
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
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));

                // TLS 連線的第一個位元組是握手記錄類型 0x16；先窺看而不取走，再決定要不要包一層 TLS
                var first = new byte[1];
                int peeked = await client.Client.ReceiveAsync(first, SocketFlags.Peek, timeout.Token);
                if (peeked == 0)
                {
                    return;
                }

                bool secure = first[0] == 0x16;
                Stream stream = client.GetStream();
                if (secure)
                {
                    var tls = new SslStream(stream, leaveInnerStreamOpen: false);
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, timeout.Token);
                    stream = tls;
                }

                await using (stream)
                {
                    string? head = await ReadHeadAsync(stream, timeout.Token);
                    if (head is null)
                    {
                        return;
                    }

                    RemoteRequest request = Parse(head, secure);
                    _requests.Enqueue(request);
                    bool picture = request.Target.EndsWith(".svg", StringComparison.Ordinal);
                    byte[] body = picture ? Picture : Pixel;
                    string header = $"HTTP/1.1 200 OK\r\nContent-Type: {(picture ? "image/svg+xml" : "image/gif")}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header), timeout.Token);
                    await stream.WriteAsync(body, timeout.Token);
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or SocketException or AuthenticationException)
            {
                // 瀏覽器拒絕自簽憑證、中斷連線或只做預先連線：連線數已經記下，不需要其他處理
            }
        }
    }

    private static async Task<string?> ReadHeadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        int length = 0;
        while (length < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
            {
                break;
            }

            length += read;
            string text = Encoding.ASCII.GetString(buffer, 0, length);
            int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0)
            {
                return text[..end];
            }
        }

        return length == 0 ? null : Encoding.ASCII.GetString(buffer, 0, length);
    }

    private static RemoteRequest Parse(string head, bool secure)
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

        return new RemoteRequest(
            requestLine.ElementAtOrDefault(0) ?? string.Empty,
            requestLine.ElementAtOrDefault(1) ?? string.Empty,
            secure,
            headers);
    }
}
