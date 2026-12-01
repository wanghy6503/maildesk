using MailKit.Net.Imap;
using MailKit.Security;

namespace MailDesk.ProtocolTesting.Imap;

/// <summary>測試 IMAP 伺服器上的一個帳號；<see cref="Host"/> 與 <see cref="Port"/> 是伺服器本身（不經過代理）的位址。</summary>
public sealed record ImapTestAccount(string UserName, string Password, string Host, int Port)
{
    /// <summary>直接連到伺服器並登入。</summary>
    public Task<ImapClient> ConnectAsync(CancellationToken cancellationToken) => ConnectAsync(Host, Port, cancellationToken);

    /// <summary>以純文字連到指定位址（例如故障注入代理）並以這個帳號登入。</summary>
    public async Task<ImapClient> ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        var client = new ImapClient();
        try
        {
            await client.ConnectAsync(host, port, SecureSocketOptions.None, cancellationToken);
            await client.AuthenticateAsync(UserName, Password, cancellationToken);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
