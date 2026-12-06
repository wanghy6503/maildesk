using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Access;

/// <summary>信箱工具的名稱。名稱、等級與參數是固定的，代理迴圈與 MCP 伺服器都使用同一組。</summary>
public static class MailboxToolNames
{
    public const string ListAccounts = "list_accounts";
    public const string ListFolders = "list_folders";
    public const string SearchMail = "search_mail";
    public const string CountMail = "count_mail";
    public const string GetThread = "get_thread";
    public const string GetMessage = "get_message";
    public const string ListAttachments = "list_attachments";
    public const string GetAttachmentText = "get_attachment_text";
    public const string GetIdentities = "get_identities";
    public const string SearchContacts = "search_contacts";
    public const string GetProposalStatus = "get_proposal_status";
    public const string ArchiveThreads = "archive_threads";
    public const string MoveThreads = "move_threads";
    public const string LabelThreads = "label_threads";
    public const string MarkThreads = "mark_threads";
    public const string SnoozeThreads = "snooze_threads";
    public const string CreateDraft = "create_draft";
    public const string CreateReplyDraft = "create_reply_draft";
    public const string RequestSend = "request_send";
}

/// <summary>一次工具呼叫的結果分類；稽核紀錄使用同一個分類。</summary>
public enum MailboxToolOutcome
{
    /// <summary>已執行並回傳結果（可能是空的結果，例如沒有符合的討論串，或附件尚未下載）。</summary>
    Allowed,

    /// <summary>
    /// 找不到或未授權：作用對象不存在、識別碼格式不正確、不在授權的帳號、位於排除的資料夾或標籤、授權等級不足，
    /// 或工具名稱不在這個等級可用的工具中。對外一律是同一個訊息，不說明是哪一項、也不說明批次中是哪一個。
    /// </summary>
    Denied,

    /// <summary>參數無效：不是 JSON 物件、有未知的屬性、型別錯誤、缺少必要的參數、超過上限，或查詢無法解析；沒有執行任何查詢。</summary>
    InvalidArguments,

    /// <summary>執行時發生錯誤，或請求的內容無法提供（例如附件不是文字）；沒有回傳任何郵件資料。</summary>
    Error,

    /// <summary>建立了一個待使用者確認的提案；沒有任何變更。</summary>
    ProposalCreated,
}

/// <summary>一次工具呼叫的結果。</summary>
/// <param name="Outcome">分類。</param>
/// <param name="Text">
/// 交給模型或外部代理的純文字。成功時以固定的不可信說明開頭，郵件的主旨、名稱、位址、內文與附件檔名都在圍欄中；
/// 其他分類是固定的說明，不含任何郵件資料。
/// </param>
/// <param name="ItemCount">結果的項目數（討論串、郵件、帳號、資料夾、附件、身分、聯絡人，或提案的作用對象數）；計數工具是計數本身。</param>
/// <param name="Threads">這次結果中出現的討論串識別碼，依出現的順序、不重複；回答中的引用只有出現在這裡（或之前的結果中）的才有效。</param>
/// <param name="Messages">這次結果中出現的郵件識別碼，規則同 <paramref name="Threads"/>。</param>
/// <param name="Proposal">建立的提案；沒有建立提案時為 <see langword="null"/>。</param>
public sealed record MailboxToolResult(
    MailboxToolOutcome Outcome,
    string Text,
    int ItemCount,
    IReadOnlyList<ThreadId> Threads,
    IReadOnlyList<MessageId> Messages,
    AiProposalId? Proposal)
{
    /// <summary>回傳給模型時應標示為錯誤：找不到或未授權、參數無效與錯誤。</summary>
    public bool IsError => Outcome is MailboxToolOutcome.Denied or MailboxToolOutcome.InvalidArguments or MailboxToolOutcome.Error;
}

/// <summary>
/// 信箱工具：內建的「詢問信箱」代理迴圈與 MCP 伺服器共用的唯一入口。每次呼叫都以呼叫當時的授權（<see cref="IMailboxAccessPolicy"/>）
/// 與資料檢查，結果經過輸出閘門，並寫入一筆稽核紀錄。可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// <para>
/// 唯讀的工具只讀取本機資料：不下載任何內容、不在伺服器上搜尋、不改變任何狀態。整理、草稿與寄送等級的工具只以
/// <see cref="IAiProposalSink"/> 建立待使用者確認的提案，自己不執行任何動作；寄送等級的提案在確認後也只開啟草稿，由使用者按下傳送。
/// </para>
/// <para>
/// 參數是 JSON 物件的文字，以型別化的反序列化與明確的檢查驗證：未知的屬性、重複的屬性、型別錯誤、缺少必要的參數與超過上限都是
/// <see cref="MailboxToolOutcome.InvalidArguments"/>，這時不執行任何查詢。識別碼依 <see cref="MailboxToolIds"/> 的寫法，
/// 格式不正確的識別碼與不存在、未授權的對象回傳相同的 <see cref="MailboxToolOutcome.Denied"/>。
/// </para>
/// <para>
/// 結果中的文字是交給模型的資料，呼叫端原樣送出，不得再拼接郵件內容。稽核紀錄無法寫入時，結果改為
/// <see cref="MailboxToolOutcome.Error"/>，不交出任何郵件資料。
/// </para>
/// </remarks>
public interface IMailboxTools
{
    /// <summary>
    /// 這種用戶端目前的授權等級可以使用的工具與它們的參數 schema。等級改變後再次呼叫即得到新的清單；
    /// 沒有開放任何帳號時仍列出唯讀的工具（它們回傳空的結果）。
    /// </summary>
    IReadOnlyList<AiToolDefinition> GetTools(AiClientKind client);

    /// <summary>
    /// 以 <paramref name="origin"/> 的用戶端授權呼叫一個工具。除了取消以外不擲出例外：任何失敗都以結果的分類回傳。
    /// </summary>
    /// <param name="origin">用戶端種類（決定授權）、工作階段（提案與提案狀態的範圍）與顯示名稱（不可信）。</param>
    /// <param name="toolName">工具名稱（<see cref="MailboxToolNames"/>）；不在目前等級可用的工具中時是 <see cref="MailboxToolOutcome.Denied"/>。</param>
    /// <param name="argumentsJson">參數的 JSON 物件文字；空白等於 <c>{}</c>。</param>
    /// <param name="cancellationToken">
    /// 取消時擲出 <see cref="OperationCanceledException"/>；仍寫入一筆分類為 <see cref="MailboxToolOutcome.Error"/> 的稽核紀錄。
    /// 提案的入口已經記錄了提案之後才取消時，提案仍然存在（待使用者確認，不會自行執行）。
    /// </param>
    ValueTask<MailboxToolResult> InvokeAsync(AiProposalOrigin origin, string toolName, string argumentsJson, CancellationToken cancellationToken);
}

/// <summary>編輯授權時的預設值。</summary>
public interface IMailboxGrantDefaults
{
    /// <summary>
    /// 把帳號加入授權時的預設範圍：排除帳號中角色為垃圾郵件與垃圾桶的資料夾（依目前的資料夾角色）。
    /// 介面以它作為新加入帳號的初始值，使用者可以再取消排除；帳號不存在時排除清單是空的。
    /// </summary>
    ValueTask<AccountGrant> CreateAccountGrantAsync(AccountId account, CancellationToken cancellationToken);
}
