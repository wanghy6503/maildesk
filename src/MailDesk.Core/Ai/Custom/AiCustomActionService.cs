using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Custom;

/// <summary>
/// 自訂動作作用在草稿上的輸入：撰寫助手從編輯器取得的純文字，與它所屬的草稿修訂。
/// </summary>
/// <param name="Draft">草稿。</param>
/// <param name="Revision">取得文字時草稿的修訂；結果綁定這個修訂，採用前由撰寫助手再次核對。</param>
/// <param name="Text">動作作用的文字：整份內文，或使用者選取的部分（<see cref="IsSelection"/>）。</param>
public sealed record AiCustomDraftInput(DraftId Draft, long Revision, string Text)
{
    /// <summary><see cref="Text"/> 是使用者在草稿中選取的部分；任務的來源另帶它的雜湊。</summary>
    public bool IsSelection { get; init; }

    /// <summary>草稿所屬的帳號；不知道時為 <see langword="null"/>。</summary>
    public AccountId? Account { get; init; }
}

/// <summary>
/// 建構完成、可以預覽與執行的草稿自訂動作。<see cref="Preview"/> 的段落就是 <see cref="Definition"/> 的段落，
/// <see cref="IAiCustomActionService.StartAsync"/> 把 <see cref="Definition"/> 原樣交給閘道，所以檢視與送出的內容相同。
/// </summary>
public sealed record AiCustomDraftRequest
{
    /// <summary>準備時的自訂動作（名稱、輸出類型等；之後在設定中修改不影響這個請求）。</summary>
    public required AiCustomAction Action { get; init; }

    public required AiCustomDraftInput Input { get; init; }

    /// <summary>交給閘道的任務定義：來源是草稿與它的修訂（不寫入結果快取），沒有任何工具。</summary>
    public required AiTaskDefinition Definition { get; init; }

    /// <summary>送出前的檢視。</summary>
    public required AiRequestPreview Preview { get; init; }
}

/// <summary>
/// 自訂動作的執行：以使用者的指示建構請求，沿用內容處理類動作的輸入建構、圍欄、任務與結果機制。
/// 使用者的指示放在固定指令之後、資料之前，以 <c>&lt;instructions&gt;</c> 區塊標示為使用者的指示；
/// 提示詞的版本包含指示的雜湊，所以指示改變之後不會命中先前的快取結果。請求沒有任何工具，
/// 這個服務也不參考提案、存取政策或任何會造成副作用的服務：結果只是文字或建議回覆。所有成員都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// <para><b>閱讀的範圍</b>（單封、整串、選取的文字）：以 <see cref="PrepareAsync"/> 準備，得到與閱讀助手相同的
/// <see cref="AiReadingRequest"/>（<see cref="AiReadingRequest.Action"/> 是 <see cref="AiAction.CustomAction"/>），
/// 以 <see cref="IAiReadingAssistant.StartAsync"/> 執行（整串的範圍同樣監看之後的新郵件），完成後依輸出類型以
/// <see cref="ParseText"/> 或 <see cref="ParseReplies"/> 解析。結果與閱讀助手的結果一樣寫入快取。</para>
/// <para><b>草稿的範圍</b>（撰寫助手）：</para>
/// <list type="number">
/// <item>以 <c>settings.Current.CustomActionsFor(AiCustomActionScopes.Draft)</c> 列出選單的項目（依設定中的順序；設定改變時重新列出）。</item>
/// <item>使用者選了一項時，以編輯器的純文字與草稿的修訂呼叫 <see cref="PrepareForDraft"/>；需要「檢視將送出的內容」時顯示
/// <see cref="AiCustomDraftRequest.Preview"/>。</item>
/// <item>以 <see cref="StartAsync"/> 開始任務，追蹤 <see cref="IAiTask"/> 的快照與完成。</item>
/// <item>完成（或未完整）時：輸出類型是文字時以 <see cref="ParseDraftText"/> 取得純文字，作為撰寫助手的建議（以差異比較呈現，
/// 採用前核對草稿的修訂與選取）；是建議回覆時以 <see cref="ParseReplies"/> 取得各則回覆，由使用者選擇一則再以同樣的方式採用。
/// 自訂動作本身不修改草稿。</item>
/// </list>
/// </remarks>
public interface IAiCustomActionService
{
    /// <summary>
    /// 準備閱讀範圍的自訂動作：讀取郵件（缺少的內文以互動優先級要求下載，最多等 15 秒）、建構圍欄後的輸入、依模型的 context 分段
    /// （文字輸出以一次請求彙整；建議回覆只送放得下的最近郵件）。模型依序是 <see cref="AiReadingOptions.Model"/>、自訂動作指定的模型、
    /// 「自訂動作」這個動作的模型與預設模型。
    /// </summary>
    /// <exception cref="ArgumentException">自訂動作不適用於這個範圍。</exception>
    /// <exception cref="AiGatewayException">AI 尚未設定（<see cref="AiFailureReason.NotConfigured"/>）。</exception>
    /// <exception cref="AiReadingException">範圍無法建構（郵件不存在或沒有任何內文）。</exception>
    /// <exception cref="OperationCanceledException">取消。</exception>
    Task<AiReadingRequest> PrepareAsync(AiCustomAction action, AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// 準備草稿範圍的自訂動作：草稿的文字放在 <c>&lt;draft&gt;</c> 圍欄，任務的來源是草稿與它的修訂（選取時另帶選取文字的雜湊）。
    /// 不讀取任何郵件，所以不需要等待。
    /// </summary>
    /// <param name="action">自訂動作。</param>
    /// <param name="input">草稿的文字與修訂。</param>
    /// <param name="language">輸出的語言（介面語言）；使用者的指示要求其他語言時以指示為準。</param>
    /// <param name="model">使用者選的模型設定檔；<see langword="null"/> 時使用自訂動作指定的模型、「自訂動作」這個動作的模型或預設模型。</param>
    /// <exception cref="ArgumentException">自訂動作不適用於草稿，或文字是空白。</exception>
    /// <exception cref="AiGatewayException">AI 尚未設定（<see cref="AiFailureReason.NotConfigured"/>）。</exception>
    AiCustomDraftRequest PrepareForDraft(AiCustomAction action, AiCustomDraftInput input, AiOutputLanguage language, AiModelProfileId? model = null);

    /// <summary>
    /// 把草稿的請求交給閘道開始任務。設定、同意與預算的問題不擲出例外，而是讓任務以對應的原因失敗（與閘道相同）。
    /// </summary>
    Task<IAiTask> StartAsync(AiCustomDraftRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// 文字輸出（閱讀的範圍）的結果：受限的 Markdown 與它的引用，只有這次輸入中的代號是有效的引用。沒有任何文字時為 <see langword="null"/>。
    /// </summary>
    /// <exception cref="ArgumentException">請求不是自訂動作。</exception>
    AiThreadAnswer? ParseText(AiReadingRequest request, AiTaskSnapshot snapshot);

    /// <summary>建議回覆輸出的結果（閱讀或草稿的範圍）；沒有可以解析的輸出時為 <see langword="null"/>。</summary>
    AiReplySuggestionsResult? ParseReplies(AiTaskSnapshot snapshot);

    /// <summary>文字輸出（草稿的範圍）的結果：去掉前後空白的純文字；沒有任何文字時為 <see langword="null"/>。</summary>
    string? ParseDraftText(AiTaskSnapshot snapshot);

    /// <summary>
    /// 管理視窗的「預覽將送出的內容」：以尚未儲存的內容與一種範圍，建構與實際執行相同的請求，郵件或草稿的資料以
    /// <paramref name="placeholder"/> 代替（同樣放在圍欄中）。不讀取任何郵件、不執行任何 AI。AI 尚未設定或指定的模型設定檔不存在時為 <see langword="null"/>。
    /// </summary>
    /// <param name="draft">自訂動作的內容（可以尚未儲存）。</param>
    /// <param name="scope">一種範圍。</param>
    /// <param name="language">輸出的語言（介面語言）。</param>
    /// <param name="placeholder">代替資料的說明文字（介面文字）。</param>
    /// <exception cref="ArgumentException">範圍不是單一的一種。</exception>
    AiRequestPreview? PreviewTemplate(AiCustomActionDraft draft, AiCustomActionScopes scope, AiOutputLanguage language, string placeholder);
}
