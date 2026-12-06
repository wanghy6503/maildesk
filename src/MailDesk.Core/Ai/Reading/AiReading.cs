using System.Text.RegularExpressions;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Reading;

/// <summary>閱讀助手的範圍種類。</summary>
public enum AiReadingScopeKind
{
    /// <summary>單封郵件：它的新內容，另附它的引文（最多 2,000 個字元，標示為引文）。</summary>
    Message,

    /// <summary>整串（不含尚未寄出的草稿），依時間順序；每封只取它自己的新內容，偵測到的引文去掉。</summary>
    Thread,

    /// <summary>使用者在一封郵件中選取的文字；來源是那封郵件，另帶選取文字的雜湊。</summary>
    Selection,
}

/// <summary>閱讀助手的範圍。以 <see cref="ForThread"/>、<see cref="ForMessage"/> 或 <see cref="ForSelection"/> 建立。</summary>
public sealed record AiReadingScope
{
    private AiReadingScope(ThreadId thread, AiReadingScopeKind kind, MessageId? message, string? selectedText)
    {
        Thread = thread;
        Kind = kind;
        Message = message;
        SelectedText = selectedText;
    }

    /// <summary>討論串；單封與選取文字的郵件也要屬於它。</summary>
    public ThreadId Thread { get; }

    public AiReadingScopeKind Kind { get; }

    /// <summary>單封或選取文字所屬的郵件；整串時為 <see langword="null"/>。</summary>
    public MessageId? Message { get; }

    /// <summary>選取的文字（閱讀區複製出來的文字，原樣送出）；其他範圍為 <see langword="null"/>。</summary>
    public string? SelectedText { get; }

    public static AiReadingScope ForThread(ThreadId thread) => new(thread, AiReadingScopeKind.Thread, null, null);

    public static AiReadingScope ForMessage(ThreadId thread, MessageId message) => new(thread, AiReadingScopeKind.Message, message, null);

    /// <exception cref="ArgumentException">選取的文字是空白。</exception>
    public static AiReadingScope ForSelection(ThreadId thread, MessageId message, string selectedText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selectedText);
        return new(thread, AiReadingScopeKind.Selection, message, selectedText);
    }
}

/// <summary>
/// 輸出的語言，以 BCP 47 的語言標籤表示（例如 <c>zh-TW</c>、<c>en</c>、<c>ja</c>）。提示詞要求模型以它回答；
/// 標籤是快取鍵的一部分，所以同一個語言要一律使用同一種寫法。
/// </summary>
public sealed partial record AiOutputLanguage
{
    /// <exception cref="ArgumentException">不是語言標籤的形式（2 或 3 個字母，之後可以有以連字號分隔的子標籤）。</exception>
    public AiOutputLanguage(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (!TagPattern().IsMatch(tag))
        {
            throw new ArgumentException("The language must be a BCP 47 language tag.", nameof(tag));
        }

        Tag = tag;
    }

    public string Tag { get; }

    /// <summary>台灣繁體中文（介面語言）。</summary>
    public static AiOutputLanguage TraditionalChinese { get; } = new("zh-TW");

    /// <summary>英文（介面語言）。</summary>
    public static AiOutputLanguage English { get; } = new("en");

    public override string ToString() => Tag;

    [GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z0-9]{1,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();
}

/// <summary>一次閱讀動作的選項。</summary>
/// <param name="Language">
/// 輸出的語言：介面語言；翻譯時是翻譯的目標語言。它與推理強度一起放進快取鍵的輸出選項。
/// </param>
public sealed record AiReadingOptions(AiOutputLanguage Language)
{
    /// <summary>使用者在面板中選的模型設定檔；<see langword="null"/> 時使用動作的模型或預設模型。</summary>
    public AiModelProfileId? Model { get; init; }

    /// <summary>先查結果快取；使用者按「重試」時為否（完成的結果仍然寫入快取並取代舊的）。</summary>
    public bool ReadCache { get; init; } = true;
}

/// <summary>同一個討論串先前的一次提問與回答（面板中的對話，只在記憶體）。</summary>
/// <param name="Question">使用者的問題。</param>
/// <param name="Answer">當時的回答文字。</param>
public sealed record AiThreadExchange(string Question, string Answer);

/// <summary>
/// 送出的一封郵件：模型以 <see cref="Code"/> 引用它，後處理以它把代號對回郵件，並以 <see cref="Text"/> 驗證引用的原文與負責人。
/// </summary>
/// <param name="Code">短代號（<c>m1</c>、<c>m2</c>… 依時間順序；太長而分段送出的郵件，各段的代號是 <c>m1#1</c>、<c>m1#2</c>，仍對回這封）。</param>
/// <param name="Message">郵件。</param>
/// <param name="From">寄件者。</param>
/// <param name="Date">郵件的時間；擷取的期限以它為基準解析。</param>
/// <param name="Text">模型看到的這封郵件的完整資料（標頭與內文，已經過圍欄的清洗，不含圍欄標籤）。</param>
public sealed record AiReadingSource(string Code, MessageId Message, EmailAddress From, DateTimeOffset Date, string Text);

/// <summary>
/// 建構完成、可以預覽與執行的閱讀動作。預覽與執行使用同一個物件：<see cref="Preview"/> 的段落就是 <see cref="Definition"/> 的段落，
/// <see cref="IAiReadingAssistant.StartAsync"/> 把 <see cref="Definition"/> 原樣交給閘道。來源在建構時凍結。
/// </summary>
public sealed record AiReadingRequest
{
    public required AiAction Action { get; init; }

    public required AiReadingScope Scope { get; init; }

    /// <summary>輸出的語言（翻譯時是目標語言）。</summary>
    public required AiOutputLanguage Language { get; init; }

    /// <summary>送出的郵件，依時間順序；介面以它列出來源（代號、寄件者、時間）。</summary>
    public required IReadOnlyList<AiReadingSource> Sources { get; init; }

    /// <summary>等待下載之後仍然沒有內文、沒有送出的郵件；有任何一封時結果最多是未完整。</summary>
    public IReadOnlyList<MessageId> MissingBodies { get; init; } = [];

    /// <summary>超出長度而沒有送出或只送出一部分的郵件（建議回覆只送最近的郵件）；有任何一封時結果最多是未完整。</summary>
    public IReadOnlyList<MessageId> OmittedForLength { get; init; } = [];

    /// <summary>建構時討論串中的郵件（不含草稿）；之後出現不在其中的郵件，就是「之後有新郵件」。</summary>
    public IReadOnlyList<MessageId> ThreadMessages { get; init; } = [];

    /// <summary>交給閘道的任務定義（含提示詞版本、輸出選項、來源綁定與缺口）。</summary>
    public required AiTaskDefinition Definition { get; init; }

    /// <summary>送出前的檢視。</summary>
    public required AiRequestPreview Preview { get; init; }
}

/// <summary>
/// 一次執行中的閱讀動作：閘道的任務，以及整串範圍中「任務建立之後討論串有新郵件」的偵測。
/// 釋放之前持續監看討論串；釋放只停止監看，不取消任務（切換郵件時任務繼續執行並寫入快取）。
/// </summary>
public interface IAiReadingRun : IDisposable
{
    AiReadingRequest Request { get; }

    /// <summary>閘道的任務；以它的快照、通知、取消與完成追蹤進度。</summary>
    IAiTask Task { get; }

    /// <summary>
    /// 建構之後討論串出現了新郵件，結果不包含它（只有整串範圍會監看）。任務還沒結束時，任務也會以「之後有新郵件」的缺口結束（未完整）；
    /// 任務結束之後才出現時，只有這個屬性與 <see cref="NewerMessagesArrived"/>，介面據此標示並提供重新執行。
    /// </summary>
    bool HasNewerMessages { get; }

    /// <summary>第一次偵測到新郵件時引發一次，在背景執行緒上；介面要自行切換到介面執行緒，處理常式不得擲出例外。</summary>
    event EventHandler? NewerMessagesArrived;
}

/// <summary>閱讀動作無法建構的原因。</summary>
public enum AiReadingProblem
{
    /// <summary>討論串或郵件已不存在（或郵件不屬於這個討論串）。</summary>
    SourceNotFound,

    /// <summary>範圍內沒有任何一封郵件有內文（下載等待之後仍然沒有），沒有可以送出的內容。</summary>
    NoContent,
}

/// <summary>閱讀動作無法建構。訊息只含原因，不含任何郵件內容。</summary>
public sealed class AiReadingException : Exception
{
    public AiReadingException(AiReadingProblem problem, IReadOnlyList<MessageId>? missingBodies = null)
        : base($"The reading action could not be prepared ({problem}).")
    {
        Problem = problem;
        MissingBodies = missingBodies ?? [];
    }

    public AiReadingProblem Problem { get; }

    /// <summary>沒有內文的郵件（<see cref="AiReadingProblem.NoContent"/>）。</summary>
    public IReadOnlyList<MessageId> MissingBodies { get; }
}

/// <summary>快取中的摘要（閱讀區的精簡卡片）。</summary>
/// <param name="Summary">解析並經過後處理的摘要。</param>
/// <param name="Result">快取的結果：產生的時間與模型。</param>
public sealed record AiCachedSummary(AiSummaryResult Summary, AiCachedResult Result);

/// <summary>
/// 閱讀助手：摘要、翻譯、擷取待辦、建議回覆與針對討論串提問。每種動作先「準備」——讀取郵件（缺少的內文以互動優先級要求下載，最多等 15 秒）、
/// 建構圍欄後的輸入與提示詞、依模型的 context 與動作的上限分段——得到可以預覽與執行的 <see cref="AiReadingRequest"/>；
/// 再以 <see cref="StartAsync"/> 執行，完成後以對應的解析方法得到型別化的結果（含後處理的標示，來源代號已對回郵件）。
/// 所有成員都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// 準備的方法在 AI 尚未設定時擲出 <see cref="AiGatewayException"/>（<see cref="AiFailureReason.NotConfigured"/>），
/// 範圍無法建構時擲出 <see cref="AiReadingException"/>；取消時擲出 <see cref="OperationCanceledException"/>。
/// 送出的內文一律是閱讀的文字服務提供的原文（未經台灣繁體顯示的轉換）。
/// </remarks>
public interface IAiReadingAssistant
{
    /// <summary>摘要：重點、對方的要求與是否需要處理。</summary>
    Task<AiReadingRequest> PrepareSummaryAsync(AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken);

    /// <summary>翻譯成 <see cref="AiReadingOptions.Language"/>（目標語言），逐段輸出以便與原文對照；不翻譯引文。</summary>
    Task<AiReadingRequest> PrepareTranslationAsync(AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken);

    /// <summary>擷取待辦：待辦、負責人、期限的原文、引用的原文與來源。</summary>
    Task<AiReadingRequest> PrepareTodosAsync(AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken);

    /// <summary>建議回覆（最多三則）；太長時只送最近的郵件（<see cref="AiReadingRequest.OmittedForLength"/>）。</summary>
    Task<AiReadingRequest> PrepareReplySuggestionsAsync(AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken);

    /// <summary>針對範圍提問；<paramref name="history"/> 是同一個討論串先前的問答，依時間順序（可以是空的）。</summary>
    /// <exception cref="ArgumentException">問題是空白。</exception>
    Task<AiReadingRequest> PrepareQuestionAsync(
        AiReadingScope scope,
        string question,
        IReadOnlyList<AiThreadExchange> history,
        AiReadingOptions options,
        CancellationToken cancellationToken);

    /// <summary>
    /// 把 <see cref="AiReadingRequest.Definition"/> 交給閘道開始任務；整串範圍同時開始監看討論串的新郵件。
    /// 設定、同意與預算的問題不擲出例外，而是讓任務以對應的原因失敗（與閘道相同）。
    /// </summary>
    Task<IAiReadingRun> StartAsync(AiReadingRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// 把摘要的結果解析成型別化的結果：無效的來源代號被移除並標示，沒有有效來源的項目標示。
    /// 沒有可以解析的輸出（例如失敗、或被截斷而不是完整的 JSON）時為 <see langword="null"/>。
    /// </summary>
    /// <exception cref="ArgumentException">請求不是這個動作。</exception>
    AiSummaryResult? ParseSummary(AiReadingRequest request, AiTaskSnapshot snapshot);

    /// <summary>把翻譯的結果依郵件分開並分段；沒有任何輸出時為 <see langword="null"/>。</summary>
    /// <exception cref="ArgumentException">請求不是這個動作。</exception>
    AiTranslationResult? ParseTranslation(AiReadingRequest request, AiTaskSnapshot snapshot);

    /// <summary>
    /// 把擷取的待辦解析成型別化的結果並套用後處理（來源、引用的原文、以郵件日期為基準的期限、負責人）。
    /// 分段處理時合併各段的項目。沒有可以解析的輸出時為 <see langword="null"/>。
    /// </summary>
    /// <exception cref="ArgumentException">請求不是這個動作。</exception>
    AiTodoResult? ParseTodos(AiReadingRequest request, AiTaskSnapshot snapshot);

    /// <summary>把建議回覆解析成型別化的結果；沒有可以解析的輸出時為 <see langword="null"/>。</summary>
    /// <exception cref="ArgumentException">請求不是這個動作。</exception>
    AiReplySuggestionsResult? ParseReplySuggestions(AiReadingRequest request, AiTaskSnapshot snapshot);

    /// <summary>把提問的回答解析成文字與引用（只有這次輸入中的代號是有效的引用）；沒有任何輸出時為 <see langword="null"/>。</summary>
    /// <exception cref="ArgumentException">請求不是這個動作。</exception>
    AiThreadAnswer? ParseAnswer(AiReadingRequest request, AiTaskSnapshot snapshot);

    /// <summary>
    /// 查詢討論串在快取中的摘要（閱讀區的精簡卡片），不執行任何 AI、不下載內文：AI 尚未設定、任何一封郵件沒有內文或沒有快取時為 <see langword="null"/>。
    /// </summary>
    Task<AiCachedSummary?> FindCachedSummaryAsync(ThreadId thread, AiReadingOptions options, CancellationToken cancellationToken);
}
