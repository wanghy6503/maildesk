using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Sending;

/// <summary>SMTP 的信封：MAIL FROM 是身分的位址，RCPT TO 是收件者、副本、密件副本的位址（不分大小寫去重）。</summary>
/// <param name="From">MAIL FROM 的位址。</param>
/// <param name="Recipients">RCPT TO 的位址，至少一個。</param>
public sealed record SubmissionEnvelope(string From, IReadOnlyList<string> Recipients);

/// <summary>
/// 建立一筆寄送所需的資料：凍結交易中寄送的部分。快照的位元組已由呼叫端寫入內容檔案區。
/// </summary>
public sealed record NewSubmission
{
    /// <summary>要凍結的草稿；必須是編輯中，建立之後改為已提交。</summary>
    public required DraftId Draft { get; init; }

    /// <summary>寄送的帳號。</summary>
    public required AccountId Account { get; init; }

    /// <summary>寄件身分；必須屬於 <see cref="Account"/>。</summary>
    public required IdentityId Identity { get; init; }

    /// <summary>規範形式的 MIME 位元組在內容檔案區的位址。</summary>
    public required ContentHash Content { get; init; }

    /// <summary>快照的位元組數，大於 0。</summary>
    public required long Size { get; init; }

    /// <summary>信封。</summary>
    public required SubmissionEnvelope Envelope { get; init; }

    /// <summary>快照的 Message-ID；可以帶角括號，保存時去掉。</summary>
    public required string MessageId { get; init; }

    /// <summary>送出動作。</summary>
    public SendAction Action { get; init; } = SendAction.Send;

    /// <summary>回覆與轉寄的來源郵件；送出後的處理在它上面標記與封存。沒有時為 <see langword="null"/>。</summary>
    public MessageId? SourceMessage { get; init; }

    /// <summary>寄出之後要在來源郵件上標記的回覆種類；不是回覆與轉寄時為 <see langword="null"/>。</summary>
    public SubmissionReplyKind? ReplyKind { get; init; }

    /// <summary>主旨，供待寄匣顯示。</summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>收件者、副本、密件副本依序合併的清單，供待寄匣顯示收件者摘要。</summary>
    public IReadOnlyList<EmailAddress> Recipients { get; init; } = [];

    /// <summary>送出前倒數；零表示沒有倒數。與 <see cref="SendAt"/> 不能同時給。</summary>
    public TimeSpan Countdown { get; init; }

    /// <summary>延後寄送的時間，必須晚於現在；沒有延後寄送時為 <see langword="null"/>。</summary>
    public DateTimeOffset? SendAt { get; init; }
}

/// <summary>開始提交時交給寄送工作者的一切：提交只使用快照的位元組與信封，不讀草稿、不讀目前的身分。</summary>
/// <param name="Id">寄送。</param>
/// <param name="Account">寄送的帳號；以它的寄件設定與憑證連線。</param>
/// <param name="Identity">凍結時的寄件身分。</param>
/// <param name="Content">快照在內容檔案區的位址。</param>
/// <param name="Size">快照的位元組數；伺服器宣告的大小上限比它小時不送出任何郵件命令。</param>
/// <param name="Envelope">信封。</param>
/// <param name="MessageId">快照的 Message-ID（不含角括號）。</param>
/// <param name="Attempt">這是第幾次計入次數的嘗試，從 1 開始；只供日誌。</param>
public sealed record SubmissionTicket(
    SubmissionId Id,
    AccountId Account,
    IdentityId Identity,
    ContentHash Content,
    long Size,
    SubmissionEnvelope Envelope,
    string MessageId,
    int Attempt);

/// <summary>開始提交的結果。</summary>
public abstract record SubmissionStart
{
    private protected SubmissionStart()
    {
    }
}

/// <summary>提交前檢查通過，寄送已改為提交中並已提交這個狀態；之後必須寫入提交的結果。</summary>
/// <param name="Ticket">提交需要的一切。</param>
public sealed record SubmissionStarted(SubmissionTicket Ticket) : SubmissionStart;

/// <summary>提交前檢查沒有通過，寄送已改為需要處理；不改用其他身分。</summary>
/// <param name="Reason">原因：寄件者已被刪除、帳號已停用或寄件設定已改變。</param>
public sealed record SubmissionBlocked(SubmissionAttentionReason Reason) : SubmissionStart;

/// <summary>
/// 現在不能開始，狀態不變：不是待送出、還不到下次嘗試的時間、帳號的寄件暫停、同一帳號已有提交中的寄送，或寄送已不存在。
/// </summary>
/// <param name="State">目前的狀態；寄送已不存在時為 <see langword="null"/>。</param>
public sealed record SubmissionNotStartable(SubmissionState? State) : SubmissionStart;

/// <summary>帳號現在可以開始提交的寄送，以及之後最早可以開始的時間。</summary>
/// <param name="Ready">現在可以開始的寄送，依建立的順序；同一帳號一次只提交一筆，所以帳號有提交中的寄送時是空的。</param>
/// <param name="NextAttemptAt">還在等重試的寄送中最早的下次嘗試時間；沒有時為 <see langword="null"/>。寄送工作者在那時再讀一次。</param>
public sealed record StartableSubmissions(IReadOnlyList<SubmissionId> Ready, DateTimeOffset? NextAttemptAt);

/// <summary>已接受而送出後的處理還沒完成的寄送。</summary>
/// <param name="Submission">寄送。</param>
/// <param name="Account">帳號。</param>
/// <param name="SourceMessage">來源郵件；凍結之後被清除時為 <see langword="null"/>（沒有要做的事，直接標記完成）。</param>
/// <param name="ReplyKind">要標記的回覆種類；沒有時為 <see langword="null"/>。</param>
/// <param name="Action">送出動作；寄送並封存時封存來源郵件的討論串。</param>
public sealed record PostSendWork(SubmissionId Submission, AccountId Account, MessageId? SourceMessage, SubmissionReplyKind? ReplyKind, SendAction Action);

/// <summary>核對在寄件備份（使用標籤的帳號為所有郵件）中找到的、Message-ID 完全相同的副本。</summary>
public sealed record FoundSentCopy
{
    /// <param name="folder">副本所在的資料夾。</param>
    /// <param name="uidValidity">資料夾的世代（UIDVALIDITY）。</param>
    /// <param name="uid">UID。</param>
    /// <exception cref="ArgumentOutOfRangeException">世代或 UID 是 0。</exception>
    public FoundSentCopy(FolderId folder, uint uidValidity, uint uid)
    {
        ArgumentOutOfRangeException.ThrowIfZero(uidValidity);
        ArgumentOutOfRangeException.ThrowIfZero(uid);
        Folder = folder;
        UidValidity = uidValidity;
        Uid = uid;
    }

    public FolderId Folder { get; }

    public uint UidValidity { get; }

    public uint Uid { get; }
}
