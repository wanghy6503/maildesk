using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using MailDesk.Infrastructure.Reading;

namespace MailDesk.Infrastructure.Tests.Reading;

public sealed class LoopbackBlackHoleTests
{
    [Fact]
    public async Task A_connection_is_accepted_and_closed_without_reading_or_answering()
    {
        using var blackHole = new LoopbackBlackHole();
        using var client = new TcpClient();

        await client.ConnectAsync(IPAddress.Loopback, blackHole.Port, TestContext.Current.CancellationToken);
        NetworkStream stream = client.GetStream();
        int read;
        try
        {
            await stream.WriteAsync("CONNECT remote.example.com:443 HTTP/1.1\r\nHost: remote.example.com:443\r\n\r\n"u8.ToArray(), TestContext.Current.CancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            read = await stream.ReadAsync(new byte[16], timeout.Token);
        }
        catch (IOException)
        {
            // 對方在我們寫入前就關閉了連線，寫入或讀取因此被重設：同樣代表沒有任何回應
            read = 0;
        }

        Assert.Equal(0, read);
        Assert.Equal(1, blackHole.AcceptedConnections);
    }

    [Fact]
    public void It_listens_only_on_the_loopback_address_with_a_port_from_the_system()
    {
        using var blackHole = new LoopbackBlackHole();
        using var other = new LoopbackBlackHole();

        Assert.NotEqual(blackHole.Port, other.Port);
        IPEndPoint listening = Assert.Single(
            IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(),
            endpoint => endpoint.Port == blackHole.Port);
        Assert.Equal(IPAddress.Loopback, listening.Address);
    }

    [Fact]
    public async Task After_disposal_connections_are_refused()
    {
        var blackHole = new LoopbackBlackHole();
        int port = blackHole.Port;
        blackHole.Dispose();
        using var client = new TcpClient();

        await Assert.ThrowsAsync<SocketException>(async () => await client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken));
    }
}
