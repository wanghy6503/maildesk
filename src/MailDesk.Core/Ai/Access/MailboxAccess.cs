using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Access;

/// <summary>使用信箱工具的用戶端；各自有獨立的授權。</summary>
public enum AiClientKind
{
    /// <summary>應用程式內的「詢問信箱」助手（也包含閱讀助手建立的提案）。</summary>
    Assistant,

    /// <summary>經由 MCP 伺服器連線的外部代理。</summary>
    Mcp,
}

/// <summary>授權的等級；較高的等級包含較低的等級。</summary>
public enum MailboxAccessLevel
{
    /// <summary>只能查詢與讀取。</summary>
    ReadOnly = 0,

    /// <summary>另可提出整理類的提案（封存、搬移、標籤、已讀、星號、稍後處理）。</summary>
    Organize = 1,

    /// <summary>另可提出建立草稿的提案。</summary>
    Draft = 2,

    /// <summary>另可提出寄送要求；確認後開啟草稿，由使用者按下傳送。</summary>
    Send = 3,
}

/// <summary>一個帳號的授權範圍。</summary>
/// <param name="Account">帳號。</param>
/// <param name="ExcludedFolders">排除的資料夾與標籤；討論串中任何一封郵件位於其中，整個討論串都不可存取。</param>
public sealed record AccountGrant(AccountId Account, IReadOnlyList<FolderId> ExcludedFolders);

/// <summary>一種用戶端的授權。沒有任何帳號時等於不開放任何資料。</summary>
public sealed record MailboxGrant(MailboxAccessLevel Level, IReadOnlyList<AccountGrant> Accounts)
{
    /// <summary>預設：不開放任何帳號。</summary>
    public static MailboxGrant None { get; } = new(MailboxAccessLevel.ReadOnly, []);
}

/// <summary>
/// 存取檢查的結果。<see cref="Denied"/> 不區分「不存在」與「未授權」，也不說明批次中是哪一項，
/// 呼叫端對外一律回傳同一個訊息。
/// </summary>
public enum MailboxAccessResult
{
    Allowed,
    Denied,
}

/// <summary>
/// 信箱存取政策：內建助手、閱讀助手的提案與 MCP 共用的唯一權限核心。可以從任何執行緒呼叫。
/// 每次檢查都讀取目前的授權與郵件位置，所以授權或郵件的位置改變後立即生效。
/// </summary>
public interface IMailboxAccessPolicy
{
    /// <summary>目前的授權。</summary>
    MailboxGrant GetGrant(AiClientKind client);

    /// <summary>以新的授權取代；立即保存。</summary>
    void SetGrant(AiClientKind client, MailboxGrant grant);

    /// <summary>
    /// 全部的討論串都存在、屬於授權的帳號、沒有任何郵件位於排除的資料夾或標籤，而且授權的等級不低於
    /// <paramref name="required"/> 時是 <see cref="MailboxAccessResult.Allowed"/>；任一項不成立就是
    /// <see cref="MailboxAccessResult.Denied"/>（整批拒絕）。空的清單是 <see cref="MailboxAccessResult.Denied"/>。
    /// </summary>
    ValueTask<MailboxAccessResult> CheckThreadsAsync(
        AiClientKind client,
        MailboxAccessLevel required,
        IReadOnlyList<ThreadId> threads,
        CancellationToken cancellationToken);

    /// <summary>帳號存在、屬於授權的帳號，而且授權的等級不低於 <paramref name="required"/>。</summary>
    ValueTask<MailboxAccessResult> CheckAccountAsync(
        AiClientKind client,
        MailboxAccessLevel required,
        AccountId account,
        CancellationToken cancellationToken);
}
