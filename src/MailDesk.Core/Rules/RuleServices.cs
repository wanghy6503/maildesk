using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Rules;

/// <summary>一個帳號的規則清單改變了（新增、修改、刪除、排序或自動停用）。</summary>
/// <param name="account">帳號。</param>
public sealed class RulesChangedEventArgs(AccountId account) : EventArgs
{
    public AccountId Account { get; } = account;
}

/// <summary>一條規則在執行時被自動停用。</summary>
/// <param name="account">規則所屬的帳號。</param>
/// <param name="rule">規則。</param>
/// <param name="name">規則停用當時的名稱。</param>
/// <param name="reason">停用的原因。</param>
public sealed class RuleDisabledEventArgs(AccountId account, RuleId rule, string name, RuleDisabledReason reason) : EventArgs
{
    public AccountId Account { get; } = account;

    public RuleId Rule { get; } = rule;

    public string Name { get; } = name;

    public RuleDisabledReason Reason { get; } = reason;
}

/// <summary>
/// 規則的讀取、新增、修改、刪除與排序。規則只存在這台電腦。任何改變都讓該帳號的規則版本加一，
/// 只套用於之後才評估的郵件；已評估過的郵件不因此重新評估（要對既有的郵件套用時使用 <see cref="IRuleRunner.RerunAsync"/>）。
/// 所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface IMailRules
{
    /// <summary>
    /// 規則清單改變之後引發（含執行時的自動停用），在提交寫入的那個執行緒上；介面要自行轉到介面執行緒。
    /// </summary>
    event EventHandler<RulesChangedEventArgs>? Changed;

    /// <summary>
    /// 執行時有規則被自動停用之後引發（正規表示式逾時或錯誤、目的資料夾或標籤不存在），在背景執行緒上；
    /// 介面以它在通知列說明並提供「開啟規則」。同一次停用之後也會引發 <see cref="Changed"/>。
    /// </summary>
    event EventHandler<RuleDisabledEventArgs>? RuleDisabled;

    /// <summary>帳號的規則清單與規則版本；帳號不存在時是空的清單、版本為 0。</summary>
    Task<RuleSet> GetRulesAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>在帳號的規則清單最後新增一條規則。</summary>
    /// <returns>新增的規則。</returns>
    /// <exception cref="RuleValidationException">內容有問題（含目的地不存在、帳號不支援的動作）；沒有寫入。</exception>
    /// <exception cref="KeyNotFoundException">帳號不存在。</exception>
    Task<MailRule> CreateAsync(AccountId account, RuleDefinition definition, CancellationToken cancellationToken);

    /// <summary>以新的內容取代規則；順序不變。改為啟用時清除自動停用的原因。</summary>
    /// <returns>修改後的規則。</returns>
    /// <exception cref="RuleValidationException">內容有問題；沒有寫入。</exception>
    /// <exception cref="KeyNotFoundException">規則不存在。</exception>
    Task<MailRule> UpdateAsync(RuleId rule, RuleDefinition definition, CancellationToken cancellationToken);

    /// <summary>刪除規則；之後的規則往前遞補。規則不存在時不做任何事。</summary>
    Task DeleteAsync(RuleId rule, CancellationToken cancellationToken);

    /// <summary>以指定的順序重新排列帳號的規則。</summary>
    /// <param name="account">帳號。</param>
    /// <param name="order">帳號的每一條規則恰好出現一次，依新的順序。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    /// <exception cref="ArgumentException"><paramref name="order"/> 不是帳號的規則的一個排列；沒有寫入。</exception>
    Task ReorderAsync(AccountId account, IReadOnlyList<RuleId> order, CancellationToken cancellationToken);
}

/// <summary>模擬執行的結果：沒有寫入任何東西，也沒有送出伺服器命令。</summary>
/// <param name="ThreadCount">會符合的討論串數（討論串中至少一封在資料夾中的郵件符合條件）。</param>
/// <param name="FirstThreads">依清單順序（最後時間由新到舊）的前 <see cref="IRuleRunner.SimulationListLimit"/> 個會符合的討論串。</param>
/// <param name="MessagesWithoutBody">
/// 條件用到內文、而內文還沒下載的郵件數；這些郵件的內文條件以不符合計算（模擬不下載內文）。條件沒有用到內文時是 0。
/// </param>
/// <param name="RegexTimedOut">有郵件的正規表示式比對逾時；那些郵件以不符合計算。</param>
public sealed record RuleSimulation(int ThreadCount, IReadOnlyList<ThreadId> FirstThreads, int MessagesWithoutBody, bool RegexTimedOut);

/// <summary>對資料夾重跑的進度。</summary>
/// <param name="ProcessedThreads">已處理的討論串數。</param>
/// <param name="TotalThreads">開始時資料夾中的討論串數；重跑期間到達的討論串不在其中，只供估計。</param>
public readonly record struct RuleRerunProgress(int ProcessedThreads, int TotalThreads);

/// <summary>對資料夾重跑的結果。</summary>
/// <param name="ProcessedThreads">處理的討論串數。</param>
/// <param name="EvaluatedMessages">這次評估的郵件數（已在目前的規則版本評估過、或正在等待評估的郵件略過）。</param>
/// <param name="MatchedMessages">其中符合至少一條規則而執行了動作的郵件數。</param>
public sealed record RuleRerunResult(int ProcessedThreads, int EvaluatedMessages, int MatchedMessages);

/// <summary>對既有郵件的模擬執行與重跑。所有方法都可以從任何執行緒呼叫。</summary>
public interface IRuleRunner
{
    /// <summary>模擬執行最多列出的討論串數。</summary>
    const int SimulationListLimit = 50;

    /// <summary>重跑每個批次（一個寫入交易）處理的討論串數。</summary>
    const int RerunBatchSize = 50;

    /// <summary>
    /// 對資料夾以一條規則的條件比對資料夾中既有的郵件（不是草稿、寄件者不是帳號本身），傳回會符合的討論串。
    /// 不寫入、不送出伺服器命令；規則不必已經儲存。
    /// </summary>
    /// <param name="folder">資料夾或標籤。</param>
    /// <param name="definition">規則的內容；只用到條件與比對方式，動作不必合法。</param>
    /// <param name="cancellationToken">取消時擲出 <see cref="OperationCanceledException"/>。</param>
    /// <exception cref="RuleValidationException">條件有問題（例如正規表示式的語法錯誤）。</exception>
    /// <exception cref="KeyNotFoundException">資料夾不存在。</exception>
    Task<RuleSimulation> SimulateAsync(FolderId folder, RuleDefinition definition, CancellationToken cancellationToken);

    /// <summary>
    /// 對資料夾以目前的規則重新執行：資料夾中每封不是草稿、寄件者不是帳號本身的郵件依規則的順序比對，
    /// 符合的動作經操作日誌寫入（來源是規則，不進入復原堆疊），與新郵件的執行相同；動作的來源範圍是這個資料夾。
    /// 每 <see cref="RerunBatchSize"/> 個討論串一個背景優先級的交易，評估紀錄與動作在同一個交易中寫入。
    /// 已在目前的規則版本評估過的郵件不再執行（一封郵件在一個規則版本下的動作最多執行一次），正在等待評估的郵件留給新郵件的執行；
    /// 還沒下載內文的郵件，內文條件以不符合計算。
    /// </summary>
    /// <param name="folder">資料夾或標籤。</param>
    /// <param name="progress">每個批次提交之後回報一次，開始時先回報一次已處理 0 個。</param>
    /// <param name="cancellationToken">在批次之間取消，擲出 <see cref="OperationCanceledException"/>；已提交的批次不復原。</param>
    /// <exception cref="KeyNotFoundException">資料夾不存在。</exception>
    Task<RuleRerunResult> RerunAsync(FolderId folder, IProgress<RuleRerunProgress>? progress, CancellationToken cancellationToken);
}
