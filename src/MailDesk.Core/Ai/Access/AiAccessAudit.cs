namespace MailDesk.Core.Ai.Access;

/// <summary>
/// 一次工具呼叫的稽核紀錄。不含郵件內容：參數只有識別碼、數量與查詢文字的前段。
/// </summary>
/// <param name="Id">紀錄的識別碼；越晚的紀錄越大。</param>
/// <param name="Time">呼叫的時間。</param>
/// <param name="Client">用戶端的種類。</param>
/// <param name="SessionId">對話或 MCP 工作階段的識別（由呼叫端提供，不可信，只當文字顯示）。</param>
/// <param name="Tool">工具名稱；呼叫了不存在的工具時是呼叫端給的名稱（最多 64 個字元）。</param>
/// <param name="Level">工具需要的授權等級；不存在的工具是 <see cref="MailboxAccessLevel.ReadOnly"/>。</param>
/// <param name="Outcome">結果的分類。</param>
/// <param name="ItemCount">結果的項目數（同 <see cref="MailboxToolResult.ItemCount"/>）。</param>
/// <param name="Arguments">參數的摘要：識別碼與數量，查詢文字最多 200 個字元；參數無效時只記錄原因。</param>
public sealed record AiAccessAuditEntry(
    long Id,
    DateTimeOffset Time,
    AiClientKind Client,
    string SessionId,
    string Tool,
    MailboxAccessLevel Level,
    MailboxToolOutcome Outcome,
    int ItemCount,
    string Arguments);

/// <summary>讀取稽核紀錄的條件；紀錄依時間由新到舊（識別碼由大到小）排列。</summary>
/// <param name="Client">只讀取這種用戶端的紀錄；<see langword="null"/> 時不限。</param>
/// <param name="From">只讀取這個時間（含）之後的紀錄；<see langword="null"/> 時不限。</param>
/// <param name="To">只讀取這個時間（不含）之前的紀錄；<see langword="null"/> 時不限。</param>
/// <param name="Before">分頁的游標：只讀取識別碼小於它的紀錄，也就是上一頁的 <see cref="AiAccessAuditPage.NextBefore"/>；第一頁為 <see langword="null"/>。</param>
/// <param name="Limit">一頁最多幾筆，1 到 <see cref="AiAccessAuditQuery.MaxLimit"/>。</param>
public sealed record AiAccessAuditQuery(AiClientKind? Client = null, DateTimeOffset? From = null, DateTimeOffset? To = null, long? Before = null, int Limit = 100)
{
    /// <summary>一頁的上限。</summary>
    public const int MaxLimit = 500;
}

/// <summary>一頁稽核紀錄。</summary>
/// <param name="Entries">紀錄，依時間由新到舊。</param>
/// <param name="NextBefore">還有更舊的紀錄時，下一頁的游標；沒有時為 <see langword="null"/>。</param>
public sealed record AiAccessAuditPage(IReadOnlyList<AiAccessAuditEntry> Entries, long? NextBefore);

/// <summary>
/// 工具呼叫的稽核：每次呼叫寫入一筆本機紀錄，保留 30 天或最近 10,000 筆（取較少者），設定中可以檢視與清除。
/// 寫入由信箱工具在每次呼叫時進行，這個介面只提供讀取與清除。可以從任何執行緒呼叫。
/// </summary>
public interface IAiAccessAudit
{
    /// <summary>保留的天數。</summary>
    const int RetentionDays = 30;

    /// <summary>保留的筆數上限。</summary>
    const int RetentionCount = 10_000;

    /// <summary>寫入或清除了紀錄之後（已提交）引發；處理常式在寫入的執行緒上執行，必須立即返回。</summary>
    event EventHandler? Changed;

    /// <summary>依條件讀取一頁紀錄。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="AiAccessAuditQuery.Limit"/> 不在 1 到 <see cref="AiAccessAuditQuery.MaxLimit"/> 之間。</exception>
    Task<AiAccessAuditPage> ReadAsync(AiAccessAuditQuery query, CancellationToken cancellationToken);

    /// <summary>刪除紀錄；<paramref name="client"/> 不是 <see langword="null"/> 時只刪除那種用戶端的紀錄。</summary>
    /// <returns>刪除的筆數。</returns>
    Task<int> ClearAsync(AiClientKind? client, CancellationToken cancellationToken);
}
