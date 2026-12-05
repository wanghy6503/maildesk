using MailDesk.Infrastructure.Protocols.Imap;
using MailKit;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace MailDesk.Infrastructure.Protocols.Smtp;

/// <summary>
/// 一條已驗證的 SMTP 連線。登入檢查只結束連線；寄送以 <see cref="SendAsync"/> 送出一封郵件，每次寄送使用一條新的連線。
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

    /// <summary>
    /// 伺服器在 EHLO 宣告的郵件大小上限（位元組）；沒有宣告 SIZE，或宣告的值是 0（表示沒有上限）時為 <see langword="null"/>。
    /// MailKit 不會依它拒絕寄送，呼叫端要在寄送前自行比較。
    /// </summary>
    public long? MaxSize => _client.Capabilities.Contains(SmtpCapability.Size) && _client.MaxSize > 0 ? _client.MaxSize : null;

    /// <summary>
    /// 以 <paramref name="request"/> 的明確信封送出它的郵件。MAIL FROM 與 RCPT TO 取自請求，郵件的標頭與內容不變；
    /// 收件者的回覆由請求的回呼取得，郵件內容的傳送進度回報給請求的 <see cref="SendRequest.TransferProgress"/>。
    /// </summary>
    /// <param name="format">序列化郵件的選項；寄送凍結的位元組時必須與凍結時相同，線路上的內容才會逐位元組相同。</param>
    /// <param name="request">寄送的請求。</param>
    /// <param name="cancellationToken">取消；命令進行中取消會中斷連線。</param>
    /// <returns>伺服器接受後的結果（含最終回應的文字）。</returns>
    /// <exception cref="SmtpCommandException">伺服器明確拒絕；連線仍可使用。</exception>
    /// <exception cref="SmtpProtocolException">連線中斷或回應無法解讀。</exception>
    /// <exception cref="IOException">傳送途中寫入失敗。</exception>
    /// <exception cref="TimeoutException">命令的期限到期。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public Task<SendResult> SendAsync(FormatOptions format, SmtpSendRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _client.SendAsync(format, request, cancellationToken);
    }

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
