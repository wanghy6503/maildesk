using System.Net;
using System.Net.Sockets;
using MailDesk.Core.Accounts;
using MailKit;
using MailKit.Security;

namespace MailDesk.Infrastructure.Protocols;

/// <summary>IMAP 與 SMTP 共用的連線建立：加密方式的對應、連線的期限與測試用的導向。</summary>
internal static class MailServiceConnection
{
    /// <summary>
    /// 建立連線（TCP、TLS 交握與歡迎訊息），合計不超過 <see cref="MailConnectionOptions.ConnectTimeout"/>；
    /// 之後把命令的期限設為 <see cref="MailConnectionOptions.CommandTimeout"/>。
    /// 期限到期時擲出 <see cref="OperationCanceledException"/>，而 <paramref name="cancellationToken"/> 沒有被取消。
    /// </summary>
    public static async Task ConnectAsync(IMailService client, ServerSettings server, MailConnectionOptions options, CancellationToken cancellationToken)
    {
        SecureSocketOptions security = server.Security switch
        {
            ConnectionSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,

            // 伺服器不支援 STARTTLS 時 MailKit 擲出例外，不退回明文
            ConnectionSecurity.StartTls => SecureSocketOptions.StartTls,
            ConnectionSecurity.None => SecureSocketOptions.None,
            _ => throw new ArgumentOutOfRangeException(nameof(server), "The connection security is not a defined value."),
        };

        client.Timeout = (int)options.ConnectTimeout.TotalMilliseconds;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(options.ConnectTimeout);
        if (options.RedirectConnection is { } redirect)
        {
            DnsEndPoint endpoint = redirect(server.Host, server.Port);
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(endpoint, deadline.Token);
                await client.ConnectAsync(socket, server.Host, server.Port, security, deadline.Token);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        else
        {
            await client.ConnectAsync(server.Host, server.Port, security, deadline.Token);
        }

        client.Timeout = (int)options.CommandTimeout.TotalMilliseconds;
    }
}
