using System.Net;
using System.Net.Sockets;

namespace MailDesk.Infrastructure.Reading;

/// <summary>
/// 代取遠端圖片時的名稱解析與連線。位址的檢查（<see cref="RemoteAddressPolicy"/>）發生在兩者之間：
/// 解析出的位址全部允許，才以其中的位址連線。測試以它把公開位址導向本機的測試伺服器，而不改變檢查本身。
/// </summary>
/// <param name="ResolveAsync">把主機名稱解析成位址；名稱不存在時丟出 <see cref="SocketException"/>。</param>
/// <param name="ConnectAsync">連線到已通過檢查的位址，傳回連線的資料流。</param>
public sealed record RemoteImageNetwork(
    Func<string, CancellationToken, ValueTask<IPAddress[]>> ResolveAsync,
    Func<IPEndPoint, CancellationToken, ValueTask<Stream>> ConnectAsync)
{
    /// <summary>作業系統的名稱解析與 TCP 連線。</summary>
    public static RemoteImageNetwork System { get; } = new(
        async (host, cancellationToken) => await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false),
        ConnectSocketAsync);

    private static async ValueTask<Stream> ConnectSocketAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
