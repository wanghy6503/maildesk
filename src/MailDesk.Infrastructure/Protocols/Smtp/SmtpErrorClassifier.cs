using System.Globalization;
using System.Net.Sockets;
using MailDesk.Core.Accounts;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace MailDesk.Infrastructure.Protocols.Smtp;

/// <summary>SMTP 失敗時正在執行的步驟。</summary>
public enum SmtpOperation
{
    /// <summary>連線、TLS 交握、歡迎訊息與 EHLO。</summary>
    Connect,

    /// <summary>驗證（AUTH）。</summary>
    Authenticate,
}

/// <summary>
/// 把 MailKit 的 SMTP 例外轉成 <see cref="MailError"/>：依例外的型別與狀態碼分類，不解析訊息文字。
/// 狀態碼以第一位數判斷暫時（4xx）或永久（5xx），不依賴 MailKit 的可重試判斷（它把 452 判為不可重試）。
/// </summary>
public static class SmtpErrorClassifier
{
    /// <summary>以狀態碼分類。</summary>
    /// <param name="operation">失敗的步驟。</param>
    /// <param name="statusCode">伺服器的狀態碼，例如 535。</param>
    public static MailError ClassifyStatus(SmtpOperation operation, int statusCode)
    {
        string diagnostic = string.Create(CultureInfo.InvariantCulture, $"{(operation == SmtpOperation.Connect ? "CONNECT" : "AUTH")} {statusCode}");
        MailErrorReason reason = (operation, statusCode / 100) switch
        {
            (_, 4) => MailErrorReason.ServerUnavailable,

            // 530：伺服器要求先驗證或先加密，代表設定與伺服器的政策不符
            (SmtpOperation.Authenticate, 5) when statusCode == 530 => MailErrorReason.AccessBlocked,
            (SmtpOperation.Authenticate, _) => MailErrorReason.CredentialRejected,

            // 歡迎訊息或 EHLO 被永久拒絕：伺服器不接受這個用戶端
            _ => MailErrorReason.AccessBlocked,
        };
        return new MailError(reason, diagnostic);
    }

    /// <summary>分類步驟擲出的例外。</summary>
    /// <param name="exception">擲出的例外。</param>
    /// <param name="operation">失敗的步驟。</param>
    /// <param name="rejectedCertificate">TLS 交握中被拒絕的伺服器憑證；交握因憑證失敗時才有。</param>
    public static MailError Classify(Exception exception, SmtpOperation operation, ServerCertificateInfo? rejectedCertificate = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string name = operation == SmtpOperation.Connect ? "CONNECT" : "AUTH";
        return exception switch
        {
            MailErrorException mail => mail.Error,
            SslHandshakeException when rejectedCertificate is not null =>
                new MailError(MailErrorReason.CertificateUntrusted, "TLS certificate") { Certificate = rejectedCertificate },
            SslHandshakeException => new MailError(MailErrorReason.UnexpectedResponse, "TLS handshake"),
            AuthenticationException { InnerException: SmtpCommandException command } => ClassifyStatus(SmtpOperation.Authenticate, (int)command.StatusCode),
            AuthenticationException => new MailError(MailErrorReason.CredentialRejected, "AUTH rejected"),
            SmtpCommandException command => ClassifyStatus(operation, (int)command.StatusCode),
            SmtpProtocolException { ErrorType: ProtocolErrorType.UnexpectedDisconnect or ProtocolErrorType.ServerDisconnected } =>
                new MailError(MailErrorReason.ConnectionLost, $"{name} disconnected"),
            SmtpProtocolException => new MailError(MailErrorReason.UnexpectedResponse, $"{name} unreadable response"),
            ServiceNotConnectedException => new MailError(MailErrorReason.ConnectionLost, $"{name} not connected"),
            TimeoutException or OperationCanceledException => new MailError(MailErrorReason.TimedOut, $"{name} timed out"),
            SocketException { SocketErrorCode: SocketError.TimedOut } when operation == SmtpOperation.Connect => new MailError(MailErrorReason.TimedOut, "CONNECT timed out"),
            SocketException socket when operation == SmtpOperation.Connect => new MailError(MailErrorReason.Unreachable, $"CONNECT {socket.SocketErrorCode}"),
            SocketException or IOException => new MailError(MailErrorReason.ConnectionLost, $"{name} connection error"),

            // 驗證時：伺服器沒有可用的機制（例如不開放 SMTP 驗證，或只接受 OAuth 而設定是密碼）；連線時：伺服器不支援 STARTTLS，不退回明文
            NotSupportedException when operation == SmtpOperation.Authenticate => new MailError(MailErrorReason.ProtocolDisabled, "AUTH no usable mechanism"),
            NotSupportedException => new MailError(MailErrorReason.UnexpectedResponse, "STARTTLS not supported"),
            _ => new MailError(MailErrorReason.UnexpectedResponse, $"{name} {exception.GetType().Name}"),
        };
    }
}
