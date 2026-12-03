using System.Net;
using System.Net.Sockets;

namespace MailDesk.Infrastructure.Reading;

/// <summary>
/// 閱讀區瀏覽器的代理伺服器位址所指向的本機監聽：接受連線後立即關閉，不讀取也不轉送任何資料。
/// 瀏覽器的所有對外連線（包含預先連線這類不經過請求攔截的連線）因此都停在這裡，到不了寄件者的伺服器。
/// </summary>
/// <remarks>
/// 只綁定 127.0.0.1，埠由作業系統指派，建立時就開始監聽，處置時停止；生命週期與應用程式相同。
/// 監聽停止後瀏覽器連不上代理伺服器，以連線失敗結束，不會改為直接連線。
/// </remarks>
public sealed class LoopbackBlackHole : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private long _accepted;

    public LoopbackBlackHole()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
    }

    /// <summary>監聽的埠。</summary>
    public int Port { get; }

    /// <summary>已經接受並關閉的連線數。</summary>
    public long AcceptedConnections => Interlocked.Read(ref _accepted);

    public void Dispose()
    {
        _stopping.Cancel();
        _listener.Stop();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            Socket socket;
            try
            {
                socket = await _listener.AcceptSocketAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                if (_stopping.IsCancellationRequested)
                {
                    return;
                }

                // 單一連線在接受途中被重設，不影響之後的連線
                continue;
            }

            Interlocked.Increment(ref _accepted);
            socket.Dispose();
        }
    }
}
