using MailDesk.Infrastructure.Protocols.Imap;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Protocols.Smtp;

/// <summary>
/// 一條已驗證的 SMTP 連線。目前只能結束連線：登入檢查只確認可以登入，不寄送任何郵件；寄送沿用這個連線並在之後加入。
/// </summary>
public sealed partial class SmtpSession : IAsyncDisposable
{
    /// <summary>結束時等待 QUIT 的上限；超過就直接中斷連線。</summary>
    private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(2);

    private readonly SmtpClient _client;
    private readonly ILogger _logger;
    private bool _disposed;

    internal SmtpSession(SmtpClient client, ILogger logger)
    {
        _client = client;
        _logger = logger;
    }

    /// <summary>連線還在。</summary>
    public bool IsConnected => !_disposed && _client.IsConnected;

    /// <summary>送出 QUIT 並關閉連線。連線已中斷或 QUIT 失敗時直接關閉，不擲出例外。</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync(true, cancellationToken);
            }
        }
        catch (Exception ex) when (ImapSession.IsProtocolFailure(ex) || ex is OperationCanceledException)
        {
            string errorKind = ex.GetType().Name;
            QuitFailed(_logger, errorKind);
        }
    }

    /// <summary>在 2 秒內送出 QUIT（連線還在時），然後釋放連線。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (_client.IsConnected)
        {
            using var timeout = new CancellationTokenSource(QuitTimeout);
            await DisconnectAsync(timeout.Token);
        }

        _disposed = true;
        _client.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "SMTP QUIT did not complete ({ErrorKind}); the connection was closed")]
    private static partial void QuitFailed(ILogger logger, string errorKind);
}
