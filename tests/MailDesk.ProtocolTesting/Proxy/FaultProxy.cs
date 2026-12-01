using System.Net;
using System.Net.Sockets;

namespace MailDesk.ProtocolTesting.Proxy;

/// <summary>
/// 架在受測用戶端與真實伺服器之間的行程內 TCP 代理。雙向逐位元組轉送，並解讀 IMAP 或 SMTP 的行結構，
/// 以便在指定的協定節點斷線、延遲或停滯，也能隱藏伺服器宣告的能力，並記錄對話逐字稿。
/// 代理只監聽 127.0.0.1 的臨時連接埠，可同時服務多條連線。
/// </summary>
public sealed class FaultProxy : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly string _upstreamHost;
    private readonly int _upstreamPort;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<ProxyRule> _rules = [];
    private readonly HashSet<string> _hiddenCapabilities = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ProxyConnection> _connections = [];
    private readonly Lock _lock = new();
    private readonly Task _acceptLoop;
    private Exception? _failure;
    private int _connectionCount;

    private FaultProxy(string upstreamHost, int upstreamPort, ProxyProtocol protocol)
    {
        _upstreamHost = upstreamHost;
        _upstreamPort = upstreamPort;
        Protocol = protocol;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptLoopAsync(_shutdown.Token);
    }

    /// <summary>用戶端要連線的主機位址。</summary>
    public string Host { get; } = IPAddress.Loopback.ToString();

    /// <summary>代理監聽的臨時連接埠。</summary>
    public int Port { get; }

    public ProxyProtocol Protocol { get; }

    public ProxyTranscript Transcript { get; } = new();

    /// <summary>目前為止接受的連線數；連線編號依接受順序從 1 起算。</summary>
    public int ConnectionCount => Volatile.Read(ref _connectionCount);

    /// <summary>開始監聽，把每條連進來的連線轉送到 <paramref name="upstreamHost"/>:<paramref name="upstreamPort"/>。</summary>
    public static FaultProxy Start(string upstreamHost, int upstreamPort, ProxyProtocol protocol)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(upstreamHost);
        return new FaultProxy(upstreamHost, upstreamPort, protocol);
    }

    /// <summary>加入一條規則；之後送出的命令才會計入它的比對次數。</summary>
    public ProxyRule AddRule(ProxyRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        lock (_lock)
        {
            _rules.Add(rule);
        }

        return rule;
    }

    /// <summary>
    /// 從 IMAP 歡迎訊息、<c>CAPABILITY</c> 回應與 <c>[CAPABILITY ...]</c> 回應碼中移除這些能力，
    /// 讓用戶端以為伺服器不支援，藉此對同一台真實伺服器演練退回路徑。比對不分大小寫，必須完整等於能力名稱。
    /// </summary>
    public void HideCapabilities(params string[] capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        if (Protocol != ProxyProtocol.Imap)
        {
            throw new InvalidOperationException("Capability hiding is only implemented for IMAP.");
        }

        lock (_lock)
        {
            _hiddenCapabilities.UnionWith(capabilities);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_shutdown.IsCancellationRequested)
        {
            await _shutdown.CancelAsync();
        }

        _listener.Dispose();
        await _acceptLoop;

        ProxyConnection[] connections;
        lock (_lock)
        {
            connections = [.. _connections];
        }

        foreach (ProxyConnection connection in connections)
        {
            connection.Close();
        }

        await Task.WhenAll(connections.Select(c => c.Completion));
        foreach (ProxyConnection connection in connections)
        {
            connection.Dispose();
        }

        _shutdown.Dispose();

        if (_failure is not null)
        {
            throw new InvalidOperationException("The fault proxy failed while relaying a connection.", _failure);
        }
    }

    /// <summary>找出這個命令要觸發的規則；所有符合條件的規則都會累計比對次數，但只有第一條到期的規則會觸發。</summary>
    internal ProxyRule? SelectRule(int connectionId, string command)
    {
        lock (_lock)
        {
            ProxyRule? selected = null;
            foreach (ProxyRule rule in _rules)
            {
                if (!rule.Matches(connectionId, command))
                {
                    continue;
                }

                rule.MatchCount++;
                bool due = rule.Repeat ? rule.MatchCount >= rule.Occurrence : rule.MatchCount == rule.Occurrence;
                if (due && selected is null)
                {
                    selected = rule;
                }
            }

            return selected;
        }
    }

    internal string RewriteCapabilities(string line)
    {
        lock (_lock)
        {
            if (_hiddenCapabilities.Count == 0)
            {
                return line;
            }

            const string untagged = "* CAPABILITY ";
            if (line.StartsWith(untagged, StringComparison.OrdinalIgnoreCase))
            {
                return line[..untagged.Length] + FilterCapabilities(line[untagged.Length..]);
            }

            const string code = "[CAPABILITY ";
            int start = line.IndexOf(code, StringComparison.OrdinalIgnoreCase);
            int end = start < 0 ? -1 : line.IndexOf(']', start);
            if (end < 0)
            {
                return line;
            }

            int listStart = start + code.Length;
            return line[..listStart] + FilterCapabilities(line[listStart..end]) + line[end..];
        }
    }

    internal void ReportFailure(Exception exception)
    {
        lock (_lock)
        {
            _failure ??= exception;
        }
    }

    private string FilterCapabilities(string list) =>
        string.Join(' ', list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(c => !_hiddenCapabilities.Contains(c)));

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

            var server = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await server.ConnectAsync(_upstreamHost, _upstreamPort, cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException)
            {
                server.Dispose();
                client.Dispose();
                if (ex is SocketException)
                {
                    ReportFailure(ex);
                }

                continue;
            }

            client.NoDelay = true;
            int id = Interlocked.Increment(ref _connectionCount);
            var connection = new ProxyConnection(this, id, client, server);
            lock (_lock)
            {
                _connections.Add(connection);
            }

            connection.Start();
        }
    }
}
