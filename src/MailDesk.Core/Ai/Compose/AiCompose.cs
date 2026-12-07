using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Compose;

/// <summary>改寫的方式。</summary>
public enum AiRewriteStyle
{
    /// <summary>潤飾：更清楚、更通順，意思、語氣與長度大致不變。</summary>
    Polish,

    /// <summary>精簡：去掉重複，保留每個要點。</summary>
    Shorten,

    /// <summary>擴寫：補充細節與銜接，不加入原文沒有的事實。</summary>
    Expand,

    /// <summary>語氣：正式。</summary>
    Formal,

    /// <summary>語氣：友善。</summary>
    Friendly,

    /// <summary>語氣：直接。</summary>
    Direct,

    /// <summary>翻譯成指定的語言。</summary>
    Translate,

    /// <summary>修正文法、拼字與標點，其他不變。</summary>
    FixGrammar,
}

/// <summary>
/// 撰寫助手作用的草稿：建構請求時凍結。<see cref="Revision"/> 是草稿最後保存的修訂，記錄在任務的來源中；
/// 採用時的核對以編輯器回報的範圍與文字（或主旨）為準，不只看修訂。
/// </summary>
public sealed record AiComposeDraft
{
    public required DraftId Draft { get; init; }

    /// <summary>草稿最後保存的修訂。</summary>
    public required long Revision { get; init; }

    /// <summary>草稿所屬的帳號。</summary>
    public required AccountId Account { get; init; }

    public required DraftKind Kind { get; init; }

    /// <summary>本機草稿郵件所屬的討論串；回覆與轉寄是來源郵件的討論串。</summary>
    public ThreadId? Thread { get; init; }

    /// <summary>回覆與轉寄的來源郵件；新信或來源已被清除時為 <see langword="null"/>。</summary>
    public MessageId? Source { get; init; }

    /// <summary>
    /// 起草與主旨建議會附上來源郵件：回覆、全部回覆、轉寄與以附件轉寄，而且知道來源郵件與它的討論串。
    /// 改寫只送要改寫的文字，不附來源郵件。
    /// </summary>
    public bool HasSourceMessage => Kind is DraftKind.Reply or DraftKind.ReplyAll or DraftKind.Forward or DraftKind.ForwardAsAttachment
        && Source is not null && Thread is not null;
}

/// <summary>要改寫或起草的文字：編輯器讀出的選取，或沒有可用的選取時的整份內文（簽名、轉寄標頭與引文之前）。</summary>
/// <param name="Text">文字；段落之間以換行（LF）分隔。</param>
/// <param name="IsSelection">是使用者選取的文字；為否時是整份內文。</param>
public sealed record AiComposeTarget(string Text, bool IsSelection);

/// <summary>一次撰寫助手動作的選項。</summary>
/// <param name="Language">
/// 介面語言：起草與主旨在指示、草稿與來源郵件都沒有表明語言時使用它；改寫一律保留原文的語言（翻譯除外）。
/// </param>
public sealed record AiComposeOptions(AiOutputLanguage Language)
{
    /// <summary>使用者選的模型設定檔；<see langword="null"/> 時使用動作的模型或預設模型。</summary>
    public AiModelProfileId? Model { get; init; }
}

/// <summary>
/// 建構完成、可以預覽與執行的撰寫助手動作。預覽與執行使用同一個物件：<see cref="Preview"/> 的段落就是 <see cref="Definition"/> 的段落，
/// <see cref="IAiComposeAssistant.StartAsync"/> 把 <see cref="Definition"/> 原樣交給閘道。
/// </summary>
public sealed record AiComposeRequest
{
    /// <summary><see cref="AiAction.Draft"/>、<see cref="AiAction.Rewrite"/> 或 <see cref="AiAction.SuggestSubject"/>。</summary>
    public required AiAction Action { get; init; }

    /// <summary>改寫的方式；其他動作為 <see langword="null"/>。</summary>
    public AiRewriteStyle? Style { get; init; }

    /// <summary>翻譯的目標語言；其他方式與動作為 <see langword="null"/>。</summary>
    public AiOutputLanguage? TranslateTo { get; init; }

    public required AiComposeDraft Draft { get; init; }

    /// <summary>
    /// 建議要取代的原文：起草與改寫是 <see cref="AiComposeTarget.Text"/>，主旨建議是建構時的主旨。差異比較與採用時的核對都以它為準。
    /// </summary>
    public required string Original { get; init; }

    /// <summary>起草與改寫作用在使用者選取的文字（為否時是整份內文）；主旨建議為否。</summary>
    public bool IsSelection { get; init; }

    /// <summary>附上了來源郵件（回覆與轉寄的起草與主旨建議）。</summary>
    public bool IncludesSourceMessage { get; init; }

    /// <summary>
    /// 應該附上來源郵件，但它的內文在等待下載之後仍然沒有（或郵件已不存在）、或太長放不下：沒有附上。結果因此最多是未完整。
    /// </summary>
    public bool SourceMessageOmitted { get; init; }

    public required AiTaskDefinition Definition { get; init; }

    public required AiRequestPreview Preview { get; init; }
}

/// <summary>一則建議：已整理過的純文字（LF 換行，只有換行與 Tab 這兩種控制字元）。</summary>
/// <param name="Text">
/// 起草與改寫是要取代原文的內文，前後保留原文開頭與結尾的空白（例如段落之間的空行）；主旨建議是單行的主旨。
/// </param>
public sealed record AiComposeSuggestion(string Text);

/// <summary>撰寫助手的動作無法建構的原因。</summary>
public enum AiComposeProblem
{
    /// <summary>沒有可以改寫的文字（選取或內文是空白）。</summary>
    NothingToRewrite,

    /// <summary>文字太長：超過模型的 context 或輸出上限。</summary>
    TooLong,
}

/// <summary>撰寫助手的動作無法建構。訊息只含原因，不含任何草稿或郵件內容。</summary>
public sealed class AiComposeException : Exception
{
    public AiComposeException(AiComposeProblem problem)
        : base($"The writing assistant request could not be prepared ({problem}).")
    {
        Problem = problem;
    }

    public AiComposeProblem Problem { get; }
}

/// <summary>
/// 撰寫助手：依指示起草、改寫選取的文字與主旨建議。每種動作先「準備」——建構圍欄後的輸入（草稿是 <c>&lt;draft&gt;</c>、選取是
/// <c>&lt;selection&gt;</c>、回覆與轉寄的來源郵件是 <c>&lt;email&gt;</c>）、提示詞與輸出格式——得到可以預覽與執行的 <see cref="AiComposeRequest"/>；
/// 再以 <see cref="StartAsync"/> 執行，完成後以 <see cref="ParseSuggestion"/> 取得建議。所有成員都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// <para>
/// 撰寫助手只產生建議的文字，<b>不會修改草稿、收件者或寄件身分，也沒有任何寄送的路徑</b>；採用與否由介面在核對草稿之後決定。
/// 任務的來源是草稿與它的修訂（選取時另帶選取文字的雜湊），閘道不查也不寫結果快取：草稿一直在改變，建議只對請求當時的內容有意義。
/// </para>
/// <para>
/// 準備的方法在 AI 尚未設定時擲出 <see cref="AiGatewayException"/>（<see cref="AiFailureReason.NotConfigured"/>），
/// 文字是空白或太長時擲出 <see cref="AiComposeException"/>；取消時擲出 <see cref="OperationCanceledException"/>。
/// </para>
/// </remarks>
public interface IAiComposeAssistant
{
    /// <summary>
    /// 依指示起草：模型收到使用者的指示、目前的文字（選取或整份內文，可以是空的）與回覆或轉寄的來源郵件，寫出取代目前文字的內文。
    /// </summary>
    /// <param name="draft">草稿。</param>
    /// <param name="instruction">使用者的指示。</param>
    /// <param name="target">要取代的文字。</param>
    /// <param name="options">選項。</param>
    /// <param name="cancellationToken">取消（來源郵件的讀取與下載）。</param>
    /// <exception cref="ArgumentException">指示是空白。</exception>
    Task<AiComposeRequest> PrepareDraftAsync(AiComposeDraft draft, string instruction, AiComposeTarget target, AiComposeOptions options, CancellationToken cancellationToken);

    /// <summary>改寫：模型只收到要改寫的文字與改寫的方式（不附來源郵件），保留原文的語言（翻譯除外）。</summary>
    /// <param name="draft">草稿。</param>
    /// <param name="style">改寫的方式。</param>
    /// <param name="target">要改寫的文字；空白時擲出 <see cref="AiComposeException"/>（<see cref="AiComposeProblem.NothingToRewrite"/>）。</param>
    /// <param name="options">選項。</param>
    /// <param name="translateTo">翻譯的目標語言；只有 <see cref="AiRewriteStyle.Translate"/> 需要，而且一定要有。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ArgumentException">翻譯沒有目標語言，或其他方式帶了目標語言。</exception>
    Task<AiComposeRequest> PrepareRewriteAsync(
        AiComposeDraft draft,
        AiRewriteStyle style,
        AiComposeTarget target,
        AiComposeOptions options,
        AiOutputLanguage? translateTo,
        CancellationToken cancellationToken);

    /// <summary>主旨建議：模型收到內文（不含簽名與引文）、目前的主旨與回覆或轉寄的來源郵件，建議一行主旨。</summary>
    /// <param name="draft">草稿。</param>
    /// <param name="body">內文（使用者撰寫的部分）；可以是空的，但內文與來源郵件都沒有時擲出 <see cref="AiComposeException"/>。</param>
    /// <param name="subject">目前的主旨；採用時只在主旨仍然是它時取代。</param>
    /// <param name="options">選項。</param>
    /// <param name="cancellationToken">取消。</param>
    Task<AiComposeRequest> PrepareSubjectAsync(AiComposeDraft draft, string body, string subject, AiComposeOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// 把 <see cref="AiComposeRequest.Definition"/> 交給閘道開始任務。設定、同意與預算的問題不擲出例外，而是讓任務以對應的原因失敗（與閘道相同）。
    /// </summary>
    Task<IAiTask> StartAsync(AiComposeRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// 把任務的結果解析成建議：輸出必須是合格的結構（閘道已附上錯誤重試過一次）、沒有被截斷，而且整理之後不是空白。
    /// 失敗、已取消、被截斷或沒有可以解析的輸出時為 <see langword="null"/>；只缺來源郵件（未完整）時仍然有建議。
    /// </summary>
    AiComposeSuggestion? ParseSuggestion(AiComposeRequest request, AiTaskSnapshot snapshot);
}
