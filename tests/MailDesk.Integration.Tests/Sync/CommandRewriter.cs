using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MailDesk.Integration.Tests.Sync;

/// <summary>
/// 架在用戶端與上游（通常是故障注入代理）之間的中繼：伺服器的回應原樣轉送，用戶端的每一行命令可以改寫。
/// 用來讓真實伺服器對某個資料夾的命令持續失敗（例如把開啟某個資料夾改寫成開啟不存在的資料夾），而其他資料夾照常運作。
/// 只處理以行為單位的命令：同步執行者不送出 literal。
/// </summary>
internal sealed class CommandRewriter : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly string _upstreamHost;
    private readonly int _upstreamPort;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly List<TcpClient> _sockets = [];
    private readonly Task _accepting;
    private Func<string, string>? _rewrite;

    private CommandRewriter(string upstreamHost, int upstreamPort)
    {
        _upstreamHost = upstreamHost;
        _upstreamPort = upstreamPort;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _accepting = Task.Run(AcceptAsync);
    }

    public string Host => ((IPEndPoint)_listener.LocalEndpoint).Address.ToString();

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public static CommandRewriter Start(string upstreamHost, int upstreamPort) => new(upstreamHost, upstreamPort);

    /// <summary>設定改寫：輸入是不含換行的一行命令，輸出是要送往上游的一行；<see langword="null"/> 時不改寫。</summary>
    public void Rewrite(Func<string, string>? rewrite) => Volatile.Write(ref _rewrite, rewrite);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        lock (_gate)
        {
            foreach (TcpClient socket in _sockets)
            {
                socket.Dispose();
            }
        }

        try
        {
            await _accepting;
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // 停止時接受連線的迴圈以這些例外結束
        }

        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
            _ = Task.Run(() => RelayAsync(client));
        }
    }

    private async Task RelayAsync(TcpClient client)
    {
        using var upstream = new TcpClient();
        lock (_gate)
        {
            _sockets.Add(client);
            _sockets.Add(upstream);
        }

        try
        {
            await upstream.ConnectAsync(_upstreamHost, _upstreamPort, _stop.Token);
            NetworkStream fromClient = client.GetStream();
            NetworkStream toServer = upstream.GetStream();
            Task down = toServer.CopyToAsync(fromClient, _stop.Token);
            Task up = PumpCommandsAsync(fromClient, toServer);
            await Task.WhenAny(down, up);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // 任一端關閉連線就結束這條中繼
        }
        finally
        {
            client.Dispose();
        }
    }

    private async Task PumpCommandsAsync(NetworkStream fromClient, NetworkStream toServer)
    {
        var line = new List<byte>();
        byte[] buffer = new byte[8192];
        while (true)
        {
            int read = await fromClient.ReadAsync(buffer, _stop.Token);
            if (read == 0)
            {
                return;
            }

            for (int index = 0; index < read; index++)
            {
                line.Add(buffer[index]);
                if (buffer[index] != (byte)'\n')
                {
                    continue;
                }

                string text = Encoding.UTF8.GetString([.. line]).TrimEnd('\r', '\n');
                line.Clear();
                string rewritten = Volatile.Read(ref _rewrite) is { } rewrite ? rewrite(text) : text;
                await toServer.WriteAsync(Encoding.UTF8.GetBytes(rewritten + "\r\n"), _stop.Token);
            }
        }
    }
}
