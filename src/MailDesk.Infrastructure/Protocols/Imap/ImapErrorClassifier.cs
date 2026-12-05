using System.Net.Sockets;
using MailDesk.Core.Accounts;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>失敗時正在執行的操作；同樣的回應在不同操作代表不同的原因（例如沒有回應碼的 NO）。</summary>
public enum ImapOperation
{
    /// <summary>建立連線、TLS 交握與讀取歡迎訊息。</summary>
    Connect,

    /// <summary>驗證（LOGIN 或 AUTHENTICATE）。</summary>
    Authenticate,

    /// <summary>驗證之後的準備：ID 與 ENABLE。</summary>
    Prepare,

    /// <summary>列出資料夾（LIST）。</summary>
    List,

    /// <summary>開啟資料夾（EXAMINE）與它之前的 NOOP。</summary>
    Examine,

    /// <summary>以讀寫開啟資料夾（SELECT），執行郵件操作之前。</summary>
    Select,

    /// <summary>建立資料夾或標籤（CREATE）。</summary>
    Create,

    /// <summary>更名資料夾或標籤（RENAME）。</summary>
    Rename,

    /// <summary>刪除資料夾或標籤（DELETE）。</summary>
    Delete,

    /// <summary>改變旗標或標籤（UID STORE）。</summary>
    Store,

    /// <summary>搬移（UID MOVE）。</summary>
    Move,

    /// <summary>複製到另一個資料夾（UID COPY）。</summary>
    Copy,

    /// <summary>清除（UID EXPUNGE 或一般 EXPUNGE）。</summary>
    Expunge,

    /// <summary>附加一封郵件到資料夾（APPEND）。</summary>
    Append,

    /// <summary>未選取資料夾的狀態（STATUS）。</summary>
    Status,

    /// <summary>抓取摘要（UID FETCH）。</summary>
    Fetch,

    /// <summary>搜尋 UID（UID SEARCH）。</summary>
    Search,

    /// <summary>下載內容（UID FETCH BODY.PEEK）。</summary>
    Download,

    /// <summary>IDLE 與 DONE。</summary>
    Idle,
}

/// <summary>
/// 把 MailKit 的例外與 IMAP 的回應轉成 <see cref="MailError"/>。依例外的型別、回應（NO、BAD）與回應碼的原子分類，
/// 不解析任何訊息文字；只能從文字分辨的情形（例如以 <c>[ALERT]</c> 加文字要求應用程式密碼）歸入最接近的通用原因。
/// </summary>
public static class ImapErrorClassifier
{
    /// <summary>
    /// 分類伺服器以 NO 或 BAD 結束的命令。回應碼依收到的順序檢查，第一個認得的決定原因；
    /// 都不認得時依回應與操作決定（例如 LIST 的 NO 是伺服器暫時的故障，EXAMINE 的 NO 視為資料夾不存在）。
    /// </summary>
    /// <param name="operation">失敗的操作。</param>
    /// <param name="bad">回應是 BAD（命令被拒）；否則是 NO。</param>
    /// <param name="responseCodes">回應碼的原子（不分大小寫），例如 <c>UNAVAILABLE</c>。</param>
    public static MailError ClassifyResponse(ImapOperation operation, bool bad, IEnumerable<string> responseCodes)
    {
        ArgumentNullException.ThrowIfNull(responseCodes);
        string response = bad ? "BAD" : "NO";
        foreach (string code in responseCodes)
        {
            if (ReasonOf(code) is { } reason)
            {
                return new MailError(reason, $"{Name(operation)} {response} [{code.ToUpperInvariant()}]");
            }
        }

        MailErrorReason fallback = bad
            ? MailErrorReason.CommandRejected
            : operation switch
            {
                ImapOperation.Authenticate => MailErrorReason.CredentialRejected,

                // Microsoft 在暫時性故障時以沒有回應碼的 NO 回應 LIST：不能因此認定資料夾都不存在
                ImapOperation.List => MailErrorReason.ServerUnavailable,

                // 許多伺服器以沒有回應碼的 NO 表示資料夾不存在；重新列出資料夾就能確認
                ImapOperation.Examine or ImapOperation.Select or ImapOperation.Status => MailErrorReason.FolderMissing,

                // 管理資料夾的命令被拒的原因很多（名稱不合、已經存在、還有下層），沒有回應碼時不臆測是哪一種
                ImapOperation.Create or ImapOperation.Rename or ImapOperation.Delete => MailErrorReason.CommandRejected,
                _ => MailErrorReason.ServerFailure,
            };
        return new MailError(fallback, $"{Name(operation)} {response}");
    }

    /// <summary>
    /// 分類操作擲出的例外。<paramref name="observedCodes"/> 是連線上觀察到的回應碼：MailKit 在驗證失敗時不保留回應碼，
    /// 由呼叫端從連線上的資料取得後傳入；其他例外不需要。
    /// </summary>
    /// <param name="exception">擲出的例外。</param>
    /// <param name="operation">失敗的操作。</param>
    /// <param name="observedCodes">驗證失敗時伺服器回應的回應碼。</param>
    /// <param name="rejectedCertificate">TLS 交握中被拒絕的伺服器憑證；交握因憑證失敗時才有。</param>
    public static MailError Classify(
        Exception exception,
        ImapOperation operation,
        IEnumerable<string>? observedCodes = null,
        ServerCertificateInfo? rejectedCertificate = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string name = Name(operation);
        return exception switch
        {
            MailErrorException mail => mail.Error,
            SslHandshakeException when rejectedCertificate is not null =>
                new MailError(MailErrorReason.CertificateUntrusted, "TLS certificate") { Certificate = rejectedCertificate },
            SslHandshakeException => new MailError(MailErrorReason.UnexpectedResponse, "TLS handshake"),
            AuthenticationException => ClassifyResponse(ImapOperation.Authenticate, false, observedCodes ?? []),
            ImapCommandException command => ClassifyResponse(
                operation,
                command.Response == ImapCommandResponse.Bad,
                command.ResponseCodes.Select(c => c.Atom)),
            FolderNotFoundException => new MailError(MailErrorReason.FolderMissing, $"{name} folder not found"),
            MessageNotFoundException => new MailError(MailErrorReason.MessageMissing, $"{name} message not found"),
            ImapProtocolException { ErrorType: ProtocolErrorType.ServerDisconnected } => new MailError(MailErrorReason.ConnectionLost, $"{name} BYE"),
            ImapProtocolException { ErrorType: ProtocolErrorType.UnexpectedDisconnect } => new MailError(MailErrorReason.ConnectionLost, $"{name} disconnected"),
            ImapProtocolException => new MailError(MailErrorReason.UnexpectedResponse, $"{name} unreadable response"),
            ServiceNotConnectedException => new MailError(MailErrorReason.ConnectionLost, $"{name} not connected"),
            TimeoutException or OperationCanceledException => new MailError(MailErrorReason.TimedOut, $"{name} timed out"),
            SocketException socket when operation == ImapOperation.Connect => ClassifyConnectFailure(socket),
            SocketException or IOException => new MailError(MailErrorReason.ConnectionLost, $"{name} connection error"),

            // 驗證時：伺服器沒有可用的機制（例如明文連線上宣告 LOGINDISABLED）；連線時：伺服器不支援 STARTTLS，不退回明文
            NotSupportedException when operation == ImapOperation.Authenticate => new MailError(MailErrorReason.ProtocolDisabled, "AUTHENTICATE no usable mechanism"),
            NotSupportedException when operation == ImapOperation.Connect => new MailError(MailErrorReason.UnexpectedResponse, "STARTTLS not supported"),
            _ => new MailError(MailErrorReason.UnexpectedResponse, $"{name} {exception.GetType().Name}"),
        };
    }

    /// <summary>
    /// 分類出的錯誤帶有這個回應碼。幾個回應碼在同一個原因底下仍要分開處理（例如空間不足不重試、伺服器錯誤重試），
    /// 診斷碼保留了伺服器回應的原子，呼叫端以它區分。
    /// </summary>
    /// <param name="error">分類出的錯誤。</param>
    /// <param name="code">回應碼的原子，大寫，例如 <c>OVERQUOTA</c>。</param>
    public static bool HasResponseCode(MailError error, string code)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentException.ThrowIfNullOrEmpty(code);
        return error.Diagnostic?.Contains('[' + code + ']', StringComparison.Ordinal) == true;
    }

    private static MailError ClassifyConnectFailure(SocketException exception) => exception.SocketErrorCode switch
    {
        SocketError.TimedOut => new MailError(MailErrorReason.TimedOut, "CONNECT timed out"),
        SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData => new MailError(MailErrorReason.Unreachable, "CONNECT name resolution"),
        SocketError.ConnectionRefused => new MailError(MailErrorReason.Unreachable, "CONNECT refused"),
        _ => new MailError(MailErrorReason.Unreachable, $"CONNECT {exception.SocketErrorCode}"),
    };

    private static MailErrorReason? ReasonOf(string code) => code.ToUpperInvariant() switch
    {
        "UNAVAILABLE" or "TEMPFAIL" or "INUSE" => MailErrorReason.ServerUnavailable,
        "LIMIT" => MailErrorReason.TooManyConnections,
        "SERVERBUG" or "CORRUPTION" or "OVERQUOTA" or "MESSAGELIMIT" => MailErrorReason.ServerFailure,
        "NONEXISTENT" or "TRYCREATE" => MailErrorReason.FolderMissing,
        "AUTHENTICATIONFAILED" or "EXPIRED" => MailErrorReason.CredentialRejected,
        "AUTHORIZATIONFAILED" or "NOPERM" or "CONTACTADMIN" or "PRIVACYREQUIRED" => MailErrorReason.AccessBlocked,
        "ALREADYEXISTS" or "CANNOT" or "CLIENTBUG" or "BADCHARSET" or "UNKNOWN-CTE" or "BADCOMPARATOR" or "PARSE" => MailErrorReason.CommandRejected,
        _ => null,
    };

    private static string Name(ImapOperation operation) => operation switch
    {
        ImapOperation.Connect => "CONNECT",
        ImapOperation.Authenticate => "AUTHENTICATE",
        ImapOperation.Prepare => "ENABLE",
        ImapOperation.List => "LIST",
        ImapOperation.Examine => "EXAMINE",
        ImapOperation.Select => "SELECT",
        ImapOperation.Status => "STATUS",
        ImapOperation.Store => "UID STORE",
        ImapOperation.Move => "UID MOVE",
        ImapOperation.Copy => "UID COPY",
        ImapOperation.Expunge => "EXPUNGE",
        ImapOperation.Append => "APPEND",
        ImapOperation.Fetch => "FETCH",
        ImapOperation.Search => "SEARCH",
        ImapOperation.Download => "DOWNLOAD",
        ImapOperation.Idle => "IDLE",
        _ => operation.ToString().ToUpperInvariant(),
    };
}
