namespace MailDesk.ProtocolTesting.Smtp;

/// <summary>伺服器對一封完整收到的郵件最後做了什麼。</summary>
public enum SmtpMessageOutcome
{
    /// <summary>回覆 250，郵件已接受。</summary>
    Accepted,

    /// <summary>內容收齊後回覆了錯誤碼。</summary>
    Rejected,

    /// <summary>內容收齊後在最終回覆之前斷線：用戶端無從得知是否寄出。</summary>
    Dropped,
}

/// <summary>
/// 伺服器完整收到的一封郵件。<see cref="Data"/> 是 DATA 與結尾的 <c>.</c> 之間的內容，已還原行首的點，
/// 不含結尾的 <c>.</c> 那一行。
/// </summary>
public sealed record ReceivedSmtpMessage(
    string EnvelopeFrom,
    IReadOnlyList<string> EnvelopeRecipients,
    ReadOnlyMemory<byte> Data,
    string? AuthenticationMechanism,
    string? AuthenticatedUser,
    SmtpMessageOutcome Outcome)
{
    /// <summary>
    /// 這條連線驗證成功時用戶端送出的 SASL 回應，base64 解碼後的文字，用來核對驗證資料的實際格式
    /// （例如 XOAUTH2 的 <c>user=…^Aauth=Bearer …^A^A</c>）。LOGIN 的帳號與密碼兩個回應以 NUL 連接；未驗證時為 <see langword="null"/>。
    /// 內容包含密碼或權杖，只能用於虛構的測試資料。
    /// </summary>
    public string? AuthenticationResponse { get; init; }
}
