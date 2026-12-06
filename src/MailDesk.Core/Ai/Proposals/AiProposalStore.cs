using MailDesk.Core.Ai.Access;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Proposals;

/// <summary>提案的一個討論串與建立當時的寄件者、主旨與時間（只供顯示；討論串之後可能已改變或不存在）。</summary>
/// <param name="Thread">討論串。</param>
/// <param name="Sender">建立時的寄件者（名稱，沒有名稱時是位址）；沒有時是空字串。不可信的郵件資料，只當文字顯示。</param>
/// <param name="Subject">建立時的主旨；不可信的郵件資料，只當文字顯示。</param>
/// <param name="LastActivity">建立時最後一封郵件的收信時間（回覆草稿是那封郵件的時間）；沒有郵件時為 <see langword="null"/>。</param>
public sealed record AiProposalThread(ThreadId Thread, string Sender, string Subject, DateTimeOffset? LastActivity);

/// <summary>提案執行失敗的原因。</summary>
public enum AiProposalFailure
{
    /// <summary>
    /// 存取政策不再允許這個等級，或任何一個作用對象已不存在或不在授權範圍內。刻意不區分是哪一項，
    /// 介面也不說明，避免透露排除的位置或其他帳號的資料。
    /// </summary>
    NotAllowed,

    /// <summary>參數不能執行（例如收件者不是位址、喚回時間已經過去、目的地不是可以搬移的位置）。</summary>
    InvalidParameters,

    /// <summary>回覆的郵件已經有編輯中的回覆草稿；沒有建立新的草稿，也沒有改動既有的草稿。</summary>
    ReplyDraftExists,

    /// <summary>執行的命令失敗（例如寫入錯誤）。</summary>
    Error,

    /// <summary>執行中應用程式結束；可能只完成了一部分。</summary>
    Interrupted,
}

/// <summary>已採用的提案的結果。</summary>
/// <param name="Batches">寫入操作日誌的批次，依執行的順序；稍後處理與草稿類是空的，沒有需要變更時也是空的。</param>
/// <param name="Draft">建立的草稿；不是草稿類時為 <see langword="null"/>。</param>
public sealed record AiProposalResult(IReadOnlyList<long> Batches, DraftId? Draft)
{
    /// <summary>沒有批次也沒有草稿（例如稍後處理）。</summary>
    public static AiProposalResult None { get; } = new([], null);
}

/// <summary>一個記錄下來的提案。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Origin">來源。</param>
/// <param name="Kind">種類。</param>
/// <param name="Account">作用的帳號：整理類是討論串所屬的帳號，草稿類是草稿的帳號，回覆草稿是回覆的郵件所屬的帳號。</param>
/// <param name="Threads">
/// 討論串與建立時的快照：整理類是作用對象，依提案的順序；回覆草稿是回覆的郵件所在的討論串（只供顯示）；新的草稿與寄送要求是空的。
/// </param>
/// <param name="Parameters">參數；已採用的提案是使用者確認的參數。</param>
/// <param name="Explanation">模型的說明；不可信，只以引文的文字顯示。</param>
/// <param name="Status">狀態；處理中的提案仍是 <see cref="AiProposalStatus.Pending"/>，另以 <see cref="IsApplying"/> 標示。</param>
/// <param name="CreatedAt">建立的時間。</param>
public sealed record AiProposal(
    AiProposalId Id,
    AiProposalOrigin Origin,
    AiProposalKind Kind,
    AccountId Account,
    IReadOnlyList<AiProposalThread> Threads,
    AiProposalParameters Parameters,
    string? Explanation,
    AiProposalStatus Status,
    DateTimeOffset CreatedAt)
{
    /// <summary>使用者已採用、正在執行；這時不能再採用或拒絕。</summary>
    public bool IsApplying { get; init; }

    /// <summary>採用、拒絕或過期的時間；待確認時為 <see langword="null"/>。</summary>
    public DateTimeOffset? DecidedAt { get; init; }

    /// <summary>已採用時的結果；其他狀態為 <see langword="null"/>。</summary>
    public AiProposalResult? Result { get; init; }

    /// <summary>執行失敗時的原因；其他狀態為 <see langword="null"/>。</summary>
    public AiProposalFailure? Failure { get; init; }

    /// <summary>提出這種提案需要的授權等級；執行前以它再次檢查存取政策。</summary>
    public MailboxAccessLevel Level => AiProposalKinds.LevelOf(Kind);

    /// <summary>整理類（郵件操作與稍後處理）；只有這一類可以「在本次對話內記住」。</summary>
    public bool IsOrganize => Level == MailboxAccessLevel.Organize;

    /// <summary>還可以採用或拒絕：待確認而且不在處理中。</summary>
    public bool IsOpen => Status == AiProposalStatus.Pending && !IsApplying;

    /// <summary>整理類的作用對象；草稿類是空的（回覆草稿以參數中的郵件為準）。</summary>
    public IReadOnlyList<ThreadId> Targets => IsOrganize ? [.. Threads.Select(thread => thread.Thread)] : [];
}

/// <summary>提案的狀態改變了（新的提案、處理中、採用、拒絕、過期、失敗）。</summary>
/// <param name="proposals">狀態改變的提案。</param>
public sealed class AiProposalsChangedEventArgs(IReadOnlyList<AiProposalId> proposals) : EventArgs
{
    public IReadOnlyList<AiProposalId> Proposals { get; } = proposals;
}

/// <summary>記錄了一個新的待確認提案。</summary>
/// <param name="proposal">新的提案。</param>
public sealed class AiProposalSubmittedEventArgs(AiProposal proposal) : EventArgs
{
    public AiProposal Proposal { get; } = proposal;
}

/// <summary>
/// 提案的保存，供介面的確認路徑使用：列出與觀察提案、讀取詳情，以及只有確認路徑才會做的狀態轉換。
/// 這個介面本身不執行任何動作；執行提案的型別在介面層，只由使用者的確認（或「在本次對話內記住」）呼叫。
/// 所有方法都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// 狀態只會向前：待確認 → 處理中 → 已採用或執行失敗；待確認 → 已拒絕或已過期。已決定的提案不能再改變，
/// 所以拒絕、過期與失敗的提案不能再採用，同一個提案也只能被採用一次。
/// </remarks>
public interface IAiProposalStore
{
    /// <summary>記錄了新的待確認提案之後引發，在完成寫入的那個執行緒上；介面要自行轉到介面執行緒。</summary>
    event EventHandler<AiProposalSubmittedEventArgs>? Submitted;

    /// <summary>任何提案的狀態改變之後引發（包含新的提案），在完成寫入的那個執行緒上；介面要自行轉到介面執行緒。</summary>
    event EventHandler<AiProposalsChangedEventArgs>? Changed;

    /// <summary>
    /// 待確認與處理中的提案，由舊到新。建立超過 <see cref="AiProposalRules.Lifetime"/> 的待確認提案視為已過期，不列出
    /// （以 <see cref="ExpireAsync"/> 寫入過期的狀態）。
    /// </summary>
    Task<IReadOnlyList<AiProposal>> ListOpenAsync(CancellationToken cancellationToken);

    /// <summary>已決定的提案（已採用、已拒絕、已過期、執行失敗），由新到舊，最多 <paramref name="limit"/> 個。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> 小於 1。</exception>
    Task<IReadOnlyList<AiProposal>> ListRecentAsync(int limit, CancellationToken cancellationToken);

    /// <summary>一個提案；不存在（或已被清理）時為 <see langword="null"/>。</summary>
    Task<AiProposal?> GetAsync(AiProposalId id, CancellationToken cancellationToken);

    /// <summary>
    /// 原子地把待確認的提案改為處理中，並以 <paramref name="parameters"/>（使用者確認的參數）取代原本的參數。
    /// 只有一個呼叫端會成功：提案不存在、不是待確認、已在處理中，或建立已超過 <see cref="AiProposalRules.Lifetime"/>
    /// （這時同時改為已過期）時傳回 <see langword="null"/>，什麼都不改變。
    /// </summary>
    /// <returns>處理中的提案（參數已取代）；無法採用時為 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentException"><paramref name="parameters"/> 的型別與提案的種類不符。</exception>
    Task<AiProposal?> BeginApplyAsync(AiProposalId id, AiProposalParameters parameters, CancellationToken cancellationToken);

    /// <summary>把處理中的提案改為已採用並記錄結果；提案不是處理中時傳回 <see langword="false"/>，什麼都不改變。</summary>
    Task<bool> CompleteAsync(AiProposalId id, AiProposalResult result, CancellationToken cancellationToken);

    /// <summary>把處理中的提案改為執行失敗並記錄原因；提案不是處理中時傳回 <see langword="false"/>，什麼都不改變。</summary>
    Task<bool> FailAsync(AiProposalId id, AiProposalFailure failure, CancellationToken cancellationToken);

    /// <summary>拒絕待確認的提案；提案不是待確認（含處理中）時傳回 <see langword="false"/>，什麼都不改變。</summary>
    Task<bool> RejectAsync(AiProposalId id, CancellationToken cancellationToken);

    /// <summary>把建立超過 <see cref="AiProposalRules.Lifetime"/> 的待確認提案改為已過期，傳回改變的數目。</summary>
    Task<int> ExpireAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 應用程式啟動時呼叫一次：助手的對話只存在記憶體、在應用程式結束時都已結束，所以助手的待確認提案全部改為已過期；
    /// 上次執行中斷時仍在處理中的提案改為執行失敗（<see cref="AiProposalFailure.Interrupted"/>）；並處理一般的過期。
    /// </summary>
    /// <returns>改變的提案數。</returns>
    Task<int> RecoverAfterRestartAsync(CancellationToken cancellationToken);

    /// <summary>郵件目前所在的討論串；郵件不存在時為 <see langword="null"/>。回覆草稿執行前以它再次檢查存取政策。</summary>
    Task<ThreadId?> FindThreadOfMessageAsync(MessageId message, CancellationToken cancellationToken);
}

/// <summary>提案的固定規則。</summary>
public static class AiProposalRules
{
    /// <summary>待確認的提案在建立之後多久過期。</summary>
    public static TimeSpan Lifetime { get; } = TimeSpan.FromHours(24);

    /// <summary>整理類的種類（郵件操作與稍後處理）。</summary>
    public static bool IsOrganize(AiProposalKind kind) => AiProposalKinds.LevelOf(kind) == MailboxAccessLevel.Organize;

    /// <summary>
    /// 參數的型別符合種類（與 <see cref="AiProposalRequest"/> 的建構相同的檢查）：標籤至少要有一個加上或去掉的標籤。
    /// </summary>
    public static bool Fits(AiProposalKind kind, AiProposalParameters parameters) => kind switch
    {
        AiProposalKind.Move => parameters is MoveParameters,
        AiProposalKind.Label => parameters is LabelParameters label && (label.Add.Count + label.Remove.Count) > 0,
        AiProposalKind.Snooze => parameters is SnoozeParameters,
        AiProposalKind.CreateDraft or AiProposalKind.RequestSend => parameters is DraftParameters,
        AiProposalKind.CreateReplyDraft => parameters is ReplyDraftParameters,
        _ => parameters is NoProposalParameters,
    };
}
