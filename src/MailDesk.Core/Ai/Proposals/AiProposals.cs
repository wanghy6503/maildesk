using MailDesk.Core.Ai.Access;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Proposals;

/// <summary>提案的識別碼。</summary>
public readonly record struct AiProposalId(long Value);

/// <summary>提案的種類；每種對應一個授權等級（<see cref="AiProposalKinds.LevelOf"/>）。</summary>
public enum AiProposalKind
{
    Archive,
    MarkRead,
    MarkUnread,
    Star,
    Unstar,
    Move,
    Label,
    Snooze,
    CreateDraft,
    CreateReplyDraft,

    /// <summary>寄送要求：確認後建立草稿並開啟撰寫視窗，由使用者按下傳送；永遠不會自動寄出。</summary>
    RequestSend,
}

public static class AiProposalKinds
{
    /// <summary>提出這種提案需要的授權等級。</summary>
    public static MailboxAccessLevel LevelOf(AiProposalKind kind) => kind switch
    {
        AiProposalKind.CreateDraft or AiProposalKind.CreateReplyDraft => MailboxAccessLevel.Draft,
        AiProposalKind.RequestSend => MailboxAccessLevel.Send,
        _ => MailboxAccessLevel.Organize,
    };
}

/// <summary>提案的來源。</summary>
/// <param name="Client">用戶端的種類；決定使用哪一份授權。</param>
/// <param name="SessionId">對話或 MCP 工作階段的識別；「在本次對話內記住」以它為範圍。</param>
/// <param name="DisplayName">顯示給使用者的來源名稱（例如外部代理回報的用戶端名稱）；不可信，只當文字顯示。</param>
public sealed record AiProposalOrigin(AiClientKind Client, string SessionId, string DisplayName);

/// <summary>提案的參數；種類與參數的對應由 <see cref="AiProposalRequest"/> 的建構檢查。</summary>
public abstract record AiProposalParameters;

/// <summary>沒有參數（封存、已讀、未讀、星號）。</summary>
public sealed record NoProposalParameters : AiProposalParameters
{
    public static NoProposalParameters Instance { get; } = new();
}

/// <summary>搬移的目的資料夾。</summary>
public sealed record MoveParameters(FolderId Destination) : AiProposalParameters;

/// <summary>加上與去掉的標籤；至少一個。</summary>
public sealed record LabelParameters(IReadOnlyList<FolderId> Add, IReadOnlyList<FolderId> Remove) : AiProposalParameters;

/// <summary>稍後處理的喚回時間。</summary>
public sealed record SnoozeParameters(DateTimeOffset Until) : AiProposalParameters;

/// <summary>新草稿或寄送要求的內容；內文是純文字。收件者是位址的文字，由提案的執行者驗證。</summary>
public sealed record DraftParameters(
    AccountId Account,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    IReadOnlyList<string> Bcc,
    string Subject,
    string Body) : AiProposalParameters;

/// <summary>回覆草稿：回覆的郵件、是否全部回覆、純文字內文。</summary>
public sealed record ReplyDraftParameters(MessageId Message, bool ReplyAll, string Body) : AiProposalParameters;

/// <summary>建立提案的請求。</summary>
public sealed record AiProposalRequest
{
    /// <exception cref="ArgumentException">參數的型別與種類不符，或需要討論串的種類沒有討論串。</exception>
    public AiProposalRequest(
        AiProposalOrigin origin,
        AiProposalKind kind,
        IReadOnlyList<ThreadId> threads,
        AiProposalParameters parameters,
        string? explanation)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(parameters);
        bool matches = kind switch
        {
            AiProposalKind.Move => parameters is MoveParameters,
            AiProposalKind.Label => parameters is LabelParameters label && (label.Add.Count + label.Remove.Count) > 0,
            AiProposalKind.Snooze => parameters is SnoozeParameters,
            AiProposalKind.CreateDraft or AiProposalKind.RequestSend => parameters is DraftParameters,
            AiProposalKind.CreateReplyDraft => parameters is ReplyDraftParameters,
            _ => parameters is NoProposalParameters,
        };
        if (!matches)
        {
            throw new ArgumentException($"Parameters of type {parameters.GetType().Name} do not fit {kind}.", nameof(parameters));
        }

        bool needsThreads = kind is not (AiProposalKind.CreateDraft or AiProposalKind.RequestSend or AiProposalKind.CreateReplyDraft);
        if (needsThreads && threads.Count == 0)
        {
            throw new ArgumentException($"{kind} needs at least one thread.", nameof(threads));
        }

        Origin = origin;
        Kind = kind;
        Threads = threads;
        Parameters = parameters;
        Explanation = explanation;
    }

    public AiProposalOrigin Origin { get; }

    public AiProposalKind Kind { get; }

    /// <summary>作用的討論串；草稿類是空的（回覆草稿以郵件指定）。</summary>
    public IReadOnlyList<ThreadId> Threads { get; }

    public AiProposalParameters Parameters { get; }

    /// <summary>模型對這個提案的說明；不可信，介面只以引文的文字顯示。</summary>
    public string? Explanation { get; }
}

/// <summary>提案的狀態。</summary>
public enum AiProposalStatus
{
    Pending,
    Accepted,
    Rejected,
    Expired,

    /// <summary>使用者採用了，但執行時授權或作用對象已不成立，或執行的命令失敗。</summary>
    Failed,
}

/// <summary>
/// 工具與代理建立提案的唯一入口。只記錄提案並通知介面，**不執行任何動作**；
/// 執行只由介面的確認命令進行。呼叫端在呼叫前已經以存取政策檢查過等級與作用對象。
/// </summary>
public interface IAiProposalSink
{
    /// <summary>記錄一個待確認的提案並傳回它的識別碼。</summary>
    ValueTask<AiProposalId> SubmitAsync(AiProposalRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// 提案目前的狀態；提案不存在，或不是同一個用戶端種類與工作階段建立的，傳回 <see langword="null"/>
    /// （呼叫端對外與「找不到」相同）。
    /// </summary>
    ValueTask<AiProposalStatus?> GetStatusAsync(AiProposalId id, AiProposalOrigin origin, CancellationToken cancellationToken);
}
