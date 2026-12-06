using System.Globalization;
using System.Text.RegularExpressions;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Agent;

/// <summary>「詢問信箱」每個問題的上限。</summary>
public sealed record AskMailboxLimits
{
    /// <summary>預設：每個問題最多 12 輪工具呼叫、200,000 個輸入 token。</summary>
    public static AskMailboxLimits Default { get; } = new();

    /// <summary>
    /// 每個問題最多執行幾輪工具呼叫（模型一次回應中要求的所有工具算一輪）。已執行這麼多輪之後模型仍要求工具時，
    /// 問題停止並標示未完整。
    /// </summary>
    public int MaxToolRounds { get; init; } = 12;

    /// <summary>
    /// 每個問題累計的輸入 token 上限：每一輪以閘道回報的輸入 token 計算，沒有回報時以送出前的估計計算；
    /// 下一輪送出前，已用的加上下一輪的估計超過上限時，問題停止並標示未完整。
    /// </summary>
    public long MaxInputTokens { get; init; } = 200_000;
}

/// <summary>問題停止而標示未完整的原因。</summary>
public enum AskMailboxGapKind
{
    /// <summary>已執行 <see cref="AskMailboxLimits.MaxToolRounds"/> 輪工具呼叫，模型仍要求更多。</summary>
    ToolRoundLimit,

    /// <summary>下一輪會超過 <see cref="AskMailboxLimits.MaxInputTokens"/>。</summary>
    TokenLimit,

    /// <summary>模型的輸出達到上限而被截斷。</summary>
    OutputTruncated,

    /// <summary>模型的回應以無法辨識的原因結束。</summary>
    UnknownFinish,

    /// <summary>
    /// 回應中斷：串流沒有結束訊號就結束（<see cref="AskMailboxGap.Failure"/> 為 <see langword="null"/>），
    /// 或已有回答的文字之後呼叫失敗（<see cref="AskMailboxGap.Failure"/> 說明原因）。
    /// </summary>
    Interrupted,
}

/// <summary>未完整的原因。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Failure">中斷的原因；只有 <see cref="AskMailboxGapKind.Interrupted"/> 可能有值。</param>
public sealed record AskMailboxGap(AskMailboxGapKind Kind, AiFailure? Failure = null);

/// <summary>
/// 一次工具呼叫的軌跡：只有工具、結果的分類與項目數，不含參數或任何郵件內容，介面據此顯示「搜尋：12 個討論串」之類的摘要。
/// </summary>
/// <param name="Round">在這個問題的第幾輪（從 1 開始）。</param>
/// <param name="Tool">工具名稱（<see cref="MailboxToolNames"/>）；模型要求了不存在的工具時是它給的名稱，不可信，只當文字顯示。</param>
/// <param name="Outcome">結果的分類。</param>
/// <param name="ItemCount">結果的項目數（<see cref="MailboxToolResult.ItemCount"/>）。</param>
/// <param name="Proposal">建立的提案；沒有建立提案時為 <see langword="null"/>。</param>
public sealed record AskMailboxToolStep(int Round, string Tool, MailboxToolOutcome Outcome, int ItemCount, AiProposalId? Proposal);

/// <summary>
/// 回答中的一個引用：討論串 <c>t:&lt;數字&gt;</c> 或郵件 <c>m:&lt;數字&gt;</c>。只有這次對話中工具實際回傳過的識別碼才是有效的引用；
/// 其他的（模型自己寫的、郵件內容中出現的、或格式正確卻沒有回傳過的）都是無效的。
/// </summary>
/// <param name="Start">在回答文字中的起點（UTF-16 的位置）。</param>
/// <param name="Length">長度。</param>
/// <param name="Text">引用的原文，例如 <c>t:12</c>。</param>
/// <param name="Thread">討論串的引用；是郵件的引用時為 <see langword="null"/>。</param>
/// <param name="Message">郵件的引用；是討論串的引用時為 <see langword="null"/>。</param>
/// <param name="IsValid">這次對話中工具回傳過這個識別碼。</param>
public sealed record AskMailboxCitation(int Start, int Length, string Text, ThreadId? Thread, MessageId? Message, bool IsValid);

/// <summary>在回答的文字中找出 <c>t:</c> 與 <c>m:</c> 識別碼並判斷是否有效。</summary>
public static partial class AskMailboxCitations
{
    /// <summary>
    /// 依出現的順序列出文字中的引用。識別碼必須是工具使用的正規寫法（<see cref="MailboxToolIds"/>）；前面緊接英文字母、數字、
    /// 底線、冒號或斜線的不算（例如 <c>at:12</c>），附件的寫法 <c>m:12/1</c> 視為郵件 <c>m:12</c> 的引用。
    /// </summary>
    /// <param name="text">回答的文字。</param>
    /// <param name="threads">這次對話中工具回傳過的討論串。</param>
    /// <param name="messages">這次對話中工具回傳過的郵件。</param>
    public static IReadOnlyList<AskMailboxCitation> Find(string text, IReadOnlySet<ThreadId> threads, IReadOnlySet<MessageId> messages)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(messages);
        List<AskMailboxCitation> found = [];
        foreach (Match match in Identifier().Matches(text))
        {
            if (MailboxToolIds.TryParseThread(match.Value, out ThreadId thread))
            {
                found.Add(new AskMailboxCitation(match.Index, match.Length, match.Value, thread, null, threads.Contains(thread)));
            }
            else if (MailboxToolIds.TryParseMessage(match.Value, out MessageId message))
            {
                found.Add(new AskMailboxCitation(match.Index, match.Length, match.Value, null, message, messages.Contains(message)));
            }
        }

        return found;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_:/])[tm]:[1-9][0-9]{0,18}(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();
}

/// <summary>問題進行中的通知。在執行問題的背景執行緒上依序送出；介面要自行切換到介面執行緒。</summary>
public abstract record AskMailboxProgress;

/// <summary>工作階段已開啟（設定、能力、金鑰與同意都已確認），之後的每一輪都會送出。</summary>
/// <param name="Endpoint">使用的端點與模型。</param>
public sealed record AskMailboxStarted(AiEndpointDescription Endpoint) : AskMailboxProgress;

/// <summary>開始送出第幾輪的請求（從 1 開始；送出之前可能還在閘道的佇列中）。</summary>
/// <param name="Round">輪次。</param>
public sealed record AskMailboxRoundStarted(int Round) : AskMailboxProgress;

/// <summary>回答的文字增量。上一輪已有文字時，新一輪的第一個增量之前先送出分段用的空行。</summary>
/// <param name="Text">增量。</param>
public sealed record AskMailboxTextAdded(string Text) : AskMailboxProgress;

/// <summary>一次工具呼叫完成。</summary>
/// <param name="Step">軌跡。</param>
public sealed record AskMailboxToolFinished(AskMailboxToolStep Step) : AskMailboxProgress;

/// <summary>這個問題到目前為止的用量與費用（每一輪結束時）；未知的部分是 <see langword="null"/>。</summary>
/// <param name="Usage">用量。</param>
public sealed record AskMailboxUsageUpdated(AiUsageTotals Usage) : AskMailboxProgress;

/// <summary>一個問題的結果。</summary>
public sealed record AskMailboxAnswer
{
    /// <summary>
    /// 結束的狀態：<see cref="AiTaskState.Completed"/>、<see cref="AiTaskState.Incomplete"/>（<see cref="Gaps"/> 說明原因）、
    /// <see cref="AiTaskState.Failed"/>（<see cref="Failure"/> 說明原因）或 <see cref="AiTaskState.Cancelled"/>。
    /// </summary>
    public required AiTaskState State { get; init; }

    /// <summary>回答的文字（模型的輸出，不可信，只當資料呈現）；各輪的文字以空行連接。未完整、失敗與取消時是已收到的部分。</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>工具呼叫的軌跡，依執行的順序。</summary>
    public IReadOnlyList<AskMailboxToolStep> Steps { get; init; } = [];

    /// <summary>未完整的原因；狀態是未完整時至少一項。</summary>
    public IReadOnlyList<AskMailboxGap> Gaps { get; init; } = [];

    /// <summary>失敗的原因；只有狀態是失敗時有值。</summary>
    public AiFailure? Failure { get; init; }

    /// <summary>這個問題的用量與費用（所有輪次，含閘道的重試）；未知的部分是 <see langword="null"/>。</summary>
    public AiUsageTotals Usage { get; init; } = AiUsageTotals.Zero;

    /// <summary>使用的端點與模型；工作階段沒有開啟（例如尚未設定）時為 <see langword="null"/>。</summary>
    public AiEndpointDescription? Endpoint { get; init; }

    /// <summary>實際回答的模型（供應者有回報時）。</summary>
    public string? ResponseModel { get; init; }

    /// <summary>送出的輪數。</summary>
    public int Rounds { get; init; }

    /// <summary>回答中的引用與它們是否有效（依問題結束時這次對話中工具回傳過的識別碼判斷）。</summary>
    public IReadOnlyList<AskMailboxCitation> Citations { get; init; } = [];
}

/// <summary>「檢視將送出的內容」：下一個問題第一輪會送出的完整請求。檢視與實際送出使用同一個建構的方法。</summary>
/// <param name="Endpoint">會使用的端點與模型；AI 尚未設定時為 <see langword="null"/>。</param>
/// <param name="Request">請求：固定指令、對話歷史（含上一輪的工具結果與供應者的不透明內容）、這個問題與授權等級允許的工具。</param>
/// <param name="EstimatedInputTokens">保守估計的輸入 token。</param>
public sealed record AskMailboxPreview(AiEndpointDescription? Endpoint, AiModelRequest Request, long EstimatedInputTokens);

/// <summary>
/// 一個「詢問信箱」的對話：對話歷史、這次對話中工具回傳過的識別碼與它的提案來源，只保存在記憶體，應用程式結束時消失。
/// 可以從任何執行緒呼叫，但同時只能有一個問題在進行。
/// </summary>
public interface IAskMailboxConversation
{
    /// <summary>提案的來源：用戶端是 <see cref="AiClientKind.Assistant"/>，工作階段是這個對話的識別（「在本次對話內記住」的範圍）。</summary>
    AiProposalOrigin Origin { get; }

    /// <summary>有問題正在進行。</summary>
    bool IsAsking { get; }

    /// <summary>以這次對話中工具到目前為止回傳過的識別碼，找出文字中的引用並判斷是否有效。</summary>
    IReadOnlyList<AskMailboxCitation> FindCitations(string text);

    /// <summary>
    /// 下一個問題第一輪會送出的請求（以目前的授權等級決定工具、以 <paramref name="language"/> 決定回答的語言）。
    /// 不送出任何東西、不改變對話。
    /// </summary>
    AskMailboxPreview Preview(string question, CultureInfo language);

    /// <summary>
    /// 提出一個問題並執行代理迴圈：授權（決定提供哪些工具）在開始時讀取；每一輪以閘道的單次呼叫送出，收到工具呼叫時依序執行信箱工具，
    /// 把所有結果（含錯誤）一次放回對話，直到模型正常結束，或達到 <see cref="AskMailboxLimits"/> 的上限。
    /// 工具只能讀取授權範圍內的資料或建立待使用者確認的提案；這個方法沒有任何其他副作用。
    /// </summary>
    /// <param name="question">使用者的問題（不得空白）。</param>
    /// <param name="language">回答的語言（介面語言）：中文是台灣繁體中文，其他是英文。</param>
    /// <param name="progress">進行中的通知；在背景執行緒上呼叫，必須立即返回、不得擲出例外。</param>
    /// <param name="cancellationToken">取消：停止送出與工具呼叫，結果是 <see cref="AiTaskState.Cancelled"/>（已收到的文字保留）。</param>
    /// <returns>結果；失敗與取消也以結果表示，不擲出例外。</returns>
    /// <exception cref="ArgumentException"><paramref name="question"/> 是空白。</exception>
    /// <exception cref="InvalidOperationException">已有問題正在進行。</exception>
    Task<AskMailboxAnswer> AskAsync(string question, CultureInfo language, Action<AskMailboxProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>「詢問信箱」助手：建立對話。整個程序一個，可以從任何執行緒呼叫。</summary>
public interface IAskMailboxAgent
{
    /// <summary>開始一個新的對話（新的工作階段識別、空的歷史）。</summary>
    IAskMailboxConversation StartConversation();
}
