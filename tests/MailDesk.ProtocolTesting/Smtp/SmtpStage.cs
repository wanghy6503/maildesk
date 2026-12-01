namespace MailDesk.ProtocolTesting.Smtp;

/// <summary>SMTP 對話中伺服器可以被要求拒絕、斷線或延遲的節點；每個節點對應伺服器的一個回覆。</summary>
public enum SmtpStage
{
    /// <summary>連線後的歡迎訊息。</summary>
    Greeting,

    /// <summary>EHLO 或 HELO 的回覆。</summary>
    Ehlo,

    /// <summary>AUTH 收齊帳號密碼之後的最終回覆。</summary>
    Auth,

    /// <summary>MAIL FROM 的回覆。</summary>
    MailFrom,

    /// <summary>RCPT TO 的回覆。</summary>
    RcptTo,

    /// <summary>DATA 命令的回覆（正常是 354）。</summary>
    Data,

    /// <summary>郵件內容傳送途中；只用於斷線。</summary>
    Body,

    /// <summary>郵件內容完整收到之後的最終回覆。</summary>
    EndOfData,
}
