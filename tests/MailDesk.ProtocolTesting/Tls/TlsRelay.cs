using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MailDesk.ProtocolTesting.Tls;

/// <summary>TLS 測試伺服器在什麼時候開始加密。</summary>
public enum TlsRelayMode
{
    /// <summary>連線一建立就進行 TLS 交握（IMAP 的 993、SMTP 的 465）。</summary>
    Implicit,

    /// <summary>
    /// 先以明文扮演 IMAP 伺服器：歡迎訊息宣告 STARTTLS，回應 CAPABILITY，收到 STARTTLS 後交握；
    /// 之後才連到上游，並丟掉上游的歡迎訊息（用戶端在 STARTTLS 之後不會再等歡迎訊息）。
    /// </summary>
    ImapStartTls,
}

/// <summary>
/// 以自簽憑證終止 TLS、再把明文轉送到上游伺服器（Dovecot、故障注入代理、SMTP 或重播伺服器）的行程內測試伺服器。
/// 協定測試的其他伺服器都只有明文；這個伺服器讓用戶端的 TLS 交握與憑證驗證可以在本機演練。只監聽 127.0.0.1 的臨時連接埠。
/// </summary>
public sealed class TlsRelay : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly string _upstreamHost;
    private readonly int _upstreamPort;
    private readonly X509Certificate2 _certificate;
    private readonly TlsRelayMode _mode;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _lock = new();
    private readonly List<Task> _connections = [];
    private readonly Task _acceptLoop;
    private int _handshakes;

    private TlsRelay(string upstreamHost, int upstreamPort, X509Certificate2 certificate, TlsRelayMode mode)
    {
        _upstreamHost = upstreamHost;
        _upstreamPort = upstreamPort;
        _certificate = certificate;
        _mode = mode;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptLoopAsync(_shutdown.Token);
    }

    public string Host { get; } = IPAddress.Loopback.ToString();

    public int Port { get; }

    /// <summary>
    /// 伺服器端完成的 TLS 交握數。用戶端在交握之後才檢查憑證，所以被用戶端拒絕的連線也可能已計入。
    /// </summary>
    public int Handshakes => Volatile.Read(ref _handshakes);

    /// <summary>開始監聽；每條連線完成 TLS 交握後轉送到 <paramref name="upstreamHost"/>:<paramref name="upstreamPort"/>。</summary>
    /// <param name="upstreamHost">上游的主機。</param>
    /// <param name="upstreamPort">上游的連接埠。</param>
    /// <param name="certificate">伺服器憑證（含私鑰）；由呼叫端擁有並在釋放這個伺服器之後釋放。</param>
    /// <param name="mode">何時開始加密。</param>
    public static TlsRelay Start(string upstreamHost, int upstreamPort, X509Certificate2 certificate, TlsRelayMode mode = TlsRelayMode.Implicit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(upstreamHost);
        ArgumentNullException.ThrowIfNull(certificate);
        return new TlsRelay(upstreamHost, upstreamPort, certificate, mode);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_shutdown.IsCancellationRequested)
        {
            await _shutdown.CancelAsync();
        }

        _listener.Dispose();
        await _acceptLoop;
        Task[] connections;
        lock (_lock)
        {
            connections = [.. _connections];
        }

        await Task.WhenAll(connections);
        _shutdown.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptSocketAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            client.NoDelay = true;
            lock (_lock)
            {
                _connections.Add(RelayAsync(client, cancellationToken));
            }
        }
    }

    private async Task RelayAsync(Socket client, CancellationToken cancellationToken)
    {
        try
        {
            await using var clientStream = new NetworkStream(client, ownsSocket: true);
            if (_mode == TlsRelayMode.ImapStartTls && !await NegotiateStartTlsAsync(clientStream, cancellationToken))
            {
                return;
            }

            await using var secure = new SslStream(clientStream, leaveInnerStreamOpen: true);
            try
            {
                await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, cancellationToken);
            }
            catch (Exception ex) when (ex is System.Security.Authentication.AuthenticationException or IOException)
            {
                // 用戶端不接受憑證而中止交握
                return;
            }

            Interlocked.Increment(ref _handshakes);
            using var upstreamSocket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await upstreamSocket.ConnectAsync(_upstreamHost, _upstreamPort, cancellationToken);
            await using var upstream = new NetworkStream(upstreamSocket, ownsSocket: false);
            if (_mode == TlsRelayMode.ImapStartTls)
            {
                await ReadLineAsync(upstream, cancellationToken);
            }

            using var done = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task toUpstream = CopyAsync(secure, upstream, done.Token);
            Task toClient = CopyAsync(upstream, secure, done.Token);
            await Task.WhenAny(toUpstream, toClient);
            await done.CancelAsync();
            upstreamSocket.Shutdown(SocketShutdown.Both);
            await Task.WhenAll(toUpstream, toClient);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // 任一端關閉或測試結束；轉送到此為止
        }
    }

    /// <summary>以明文扮演 IMAP 伺服器直到用戶端送出 STARTTLS；用戶端先斷線時回傳 <see langword="false"/>。</summary>
    private static async Task<bool> NegotiateStartTlsAsync(Stream stream, CancellationToken cancellationToken)
    {
        const string capabilities = "IMAP4rev1 STARTTLS LOGINDISABLED";
        await WriteLineAsync(stream, $"* OK [CAPABILITY {capabilities}] TLS test server ready", cancellationToken);
        while (await ReadLineAsync(stream, cancellationToken) is { } line)
        {
            string[] parts = line.Split(' ', 3);
            string tag = parts[0];
            string command = parts.Length > 1 ? parts[1].ToUpperInvariant() : string.Empty;
            switch (command)
            {
                case "CAPABILITY":
                    await WriteLineAsync(stream, $"* CAPABILITY {capabilities}", cancellationToken);
                    await WriteLineAsync(stream, $"{tag} OK CAPABILITY completed", cancellationToken);
                    break;
                case "STARTTLS":
                    await WriteLineAsync(stream, $"{tag} OK Begin TLS negotiation now", cancellationToken);
                    return true;
                default:
                    await WriteLineAsync(stream, $"{tag} BAD Only CAPABILITY and STARTTLS are allowed before TLS", cancellationToken);
                    break;
            }
        }

        return false;
    }

    private static async Task CopyAsync(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[16 * 1024];
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                await destination.FlushAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // 另一個方向已結束
        }
    }

    /// <summary>逐位元組讀到換行為止，不多讀：明文階段之後的資料是 TLS 交握，不能被讀掉。連線結束時回傳 <see langword="null"/>。</summary>
    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var line = new List<byte>();
        byte[] one = new byte[1];
        while (await stream.ReadAsync(one, cancellationToken) == 1)
        {
            if (one[0] == (byte)'\n')
            {
                return Encoding.ASCII.GetString([.. line]).TrimEnd('\r');
            }

            line.Add(one[0]);
        }

        return null;
    }

    private static async Task WriteLineAsync(Stream stream, string line, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"), cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }
}
