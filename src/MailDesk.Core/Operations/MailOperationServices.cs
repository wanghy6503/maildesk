using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Operations;

/// <summary>依策略表把動作轉成一個批次的操作。</summary>
public interface IMailActionPlanner
{
    /// <summary>
    /// 純邏輯：只依輸入計算，不讀寫任何狀態。每個輸入的討論串在結果中屬於改變、沒有需要變更、略過三者之一。
    /// </summary>
    /// <param name="action">動作。</param>
    /// <param name="view">目前的檢視；決定來源範圍、目前的標籤與從檢視移除的意義。</param>
    /// <param name="threads">作用對象的討論串與其中每封郵件的有效副本與有效標籤，依清單順序。</param>
    /// <param name="accounts">作用對象所屬的每個帳號的事實。</param>
    OperationPlan Plan(MailAction action, MailboxView view, IReadOnlyList<ThreadFacts> threads, IReadOnlyDictionary<AccountId, AccountFacts> accounts);
}

/// <summary>批次的來源。</summary>
public enum OperationSource
{
    /// <summary>使用者的命令；可以復原的會加入復原堆疊。</summary>
    User,

    /// <summary>自動標已讀；不加入復原堆疊。</summary>
    Automatic,

    /// <summary>復原產生的反向操作；不加入復原堆疊。</summary>
    Undo,
}

/// <summary>執行一個動作的結果。</summary>
/// <param name="Batch">寫入日誌的批次；沒有產生任何操作時為 <see langword="null"/>。</param>
/// <param name="Changed">產生了操作的討論串。</param>
/// <param name="Unchanged">沒有需要變更的討論串。</param>
/// <param name="Skipped">被略過的討論串與原因。</param>
/// <param name="CanUndo">批次可以復原（使用者的命令，而且不是永久刪除）。</param>
public sealed record OperationOutcome(
    long? Batch,
    IReadOnlyList<ThreadId> Changed,
    IReadOnlyList<ThreadId> Unchanged,
    IReadOnlyList<SkippedThread> Skipped,
    bool CanUndo)
{
    /// <summary>
    /// 動作實際執行的動作（從這個檢視移除與拖放轉成的動作、垃圾桶檢視中的刪除轉成的永久刪除），供介面說明結果；
    /// 產生了操作的帳號解析的結果不一致，或沒有產生任何操作時為 <see langword="null"/>，介面改用請求的動作。
    /// </summary>
    public MailActionKind? Action { get; init; }
}

/// <summary>介面執行郵件操作的入口：讀取作用對象的事實、套用策略、在一個交易中寫入日誌與投影。</summary>
public interface IMailOperations
{
    /// <summary>
    /// 對討論串執行一個動作。日誌與投影寫入之後才完成，所以完成時介面已經能讀到投影後的狀態；
    /// 送往伺服器在之後由各帳號的同步執行者進行。
    /// </summary>
    /// <param name="action">動作。</param>
    /// <param name="view">目前的檢視。</param>
    /// <param name="threads">作用對象，依清單順序；已不存在的討論串略過。</param>
    /// <param name="source">批次的來源。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    ValueTask<OperationOutcome> PerformAsync(
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> threads,
        OperationSource source,
        CancellationToken cancellationToken);
}
