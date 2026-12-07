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

    /// <summary>來信規則的動作；不加入復原堆疊，活動明細以規則的名稱說明。</summary>
    Rule,

    /// <summary>新郵件通知上的動作；與使用者在視窗中下的命令一樣可以復原。</summary>
    Notification,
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
    /// <param name="source">批次的來源；不能是 <see cref="OperationSource.Rule"/>（規則的批次帶有規則的名稱，由規則的執行寫入）。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    ValueTask<OperationOutcome> PerformAsync(
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> threads,
        OperationSource source,
        CancellationToken cancellationToken);
}

/// <summary>復原堆疊中的一個項目：一個可以復原的批次。</summary>
/// <param name="Batch">批次。</param>
/// <param name="Action">批次實際執行的動作，供介面說明。</param>
/// <param name="ThreadCount">批次處理的討論串數。</param>
public sealed record UndoEntry(long Batch, MailActionKind Action, int ThreadCount);

/// <summary>復原一個項目的結果。</summary>
/// <param name="Entry">被復原的項目。</param>
/// <param name="NotRestored">
/// 復原當時目標副本已不在原處（之後被移走或刪除）而沒有還原的郵件數；大於零時介面說明有些郵件已不在原處。
/// 送出中與等待目的地的操作要等它們完成才知道反向操作的目標，那時才略過的郵件不計入。
/// </param>
public sealed record UndoOutcome(UndoEntry Entry, int NotRestored);

/// <summary>
/// 整個應用程式一個的復原堆疊：在記憶體中，最多 50 個項目，超過時捨棄最舊的；重新啟動後是空的。
/// 不提供重做。可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// 復原一個項目時，項目先從堆疊移除，再在一個互動優先級、來源為本機操作的寫入交易中，
/// 依批次當時的狀態取消還沒送出的操作並寫入反向操作（批次的來源是復原）。
/// 寫入失敗時擲出例外，項目不放回堆疊。帳號被移除後，項目中屬於它的操作不再復原；
/// 只剩那些操作的項目從堆疊移除。
/// </remarks>
public interface IUndoHistory
{
    /// <summary>堆疊中有項目；<c>edit.undo</c> 以它決定可用性。</summary>
    bool CanUndo { get; }

    /// <summary>項目加入或移除之後引發，在改變堆疊的那個執行緒上；介面要自行轉到介面執行緒。</summary>
    event EventHandler? Changed;

    /// <summary>
    /// 執行動作的一方在 <see cref="IMailOperations.PerformAsync"/> 完成後呼叫。
    /// 結果可以復原（<see cref="OperationOutcome.CanUndo"/> 而且有批次）時加入一個項目並傳回它；
    /// 否則（自動標已讀、復原、永久刪除、清空資料夾、沒有產生操作）不加入並傳回 <see langword="null"/>。
    /// 介面以傳回值決定短暫通知是否帶「復原」按鈕。
    /// </summary>
    /// <param name="requested">請求的動作；結果沒有帶實際動作時，項目以它說明。</param>
    /// <param name="outcome">動作的結果。</param>
    UndoEntry? Push(MailActionKind requested, OperationOutcome outcome);

    /// <summary>復原最上面的項目（<c>edit.undo</c>）；堆疊是空的時傳回 <see langword="null"/>。</summary>
    ValueTask<UndoOutcome?> UndoLatestAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 復原指定批次的項目（短暫通知的「復原」按鈕），不論它是否在最上面。
    /// 項目已不在堆疊中（已經復原、被捨棄或它的帳號都已移除）時傳回 <see langword="null"/>。
    /// </summary>
    ValueTask<UndoOutcome?> UndoAsync(long batch, CancellationToken cancellationToken);
}
