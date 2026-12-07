namespace MailDesk.Presentation.Compose.Editor;

/// <summary>
/// 撰寫檢視的內文編輯器，由撰寫的 ViewModel 驅動。實作承載一個編輯器頁面（桌面程式中是 WebView2），
/// 這個介面本身不含任何介面框架的型別；測試以假實作代替。
/// </summary>
/// <remarks>
/// <para>
/// <b>工作階段</b>：<see cref="Start"/> 開始一份草稿（以新的工作階段重新載入編輯器頁面），初始化完成時引發 <see cref="Ready"/>。
/// 頁面之後可能不在（網頁區卸載、渲染程序當掉、頁面自己重新載入）：那時引發 <see cref="PageLost"/>，所有未完成的要求以
/// <see cref="ComposeEditorStatus.PageLost"/> 結束；頁面恢復並重新初始化後再引發一次 <see cref="Ready"/>，
/// 此時頁面是空的，呼叫端要重送文件（引文的顯示、內嵌圖片的來源與唯讀狀態由實作自動重送）。
/// 因此建議只在 <see cref="Ready"/> 的處理常式中送出文件；在那之前送出的要求會排隊，初始化完成後依序送出。
/// </para>
/// <para>
/// <b>修訂</b>：實作記錄編輯器回報的最新修訂（<see cref="Revision"/>），每個要求都帶它送出。
/// 使用者的編輯還沒回報時要求會以 <see cref="ComposeEditorStatus.StaleRevision"/> 結束，呼叫端依語意決定是否再送；
/// 讀取內容例外，實作會以新的修訂自動重送。
/// </para>
/// <para>
/// <b>組字</b>：輸入法組字期間編輯器不接受修改與讀取，實作以短間隔自動重試，超過上限時以 <see cref="ComposeEditorStatus.Composing"/> 結束。
/// </para>
/// <para>
/// 要求依呼叫的順序一次一個送出。所有成員與事件都在介面執行緒上；事件不在瀏覽器的回呼中引發，處理常式可以開啟對話框或呼叫這個介面。
/// </para>
/// </remarks>
public interface IComposeEditor
{
    /// <summary>目前的格式：<see cref="Start"/> 指定的格式，轉換命令成功後隨之改變。</summary>
    ComposeEditorFormat Format { get; }

    /// <summary>頁面已初始化，要求會立即送出。</summary>
    bool IsReady { get; }

    /// <summary>編輯器回報的最新文件修訂；每次 <see cref="Ready"/> 前歸零。</summary>
    long Revision { get; }

    /// <summary>
    /// 編輯器回報輸入法正在組字。組字期間不套用任何取代（撰寫助手的採用要停用）；組字結束的回報在組字之後的那一次 <see cref="Changed"/> 之後。
    /// 頁面不在或換了草稿時為否。
    /// </summary>
    bool IsComposing { get; }

    /// <summary>頁面初始化完成，可以送出文件。每次頁面重新初始化都會引發。</summary>
    event EventHandler? Ready;

    /// <summary>頁面不在了，未完成的要求都已結束。</summary>
    event EventHandler<ComposeEditorPageLost>? PageLost;

    /// <summary>文件改變（使用者的編輯、主機的要求，或使用者展開摺疊引文）。</summary>
    event EventHandler<ComposeEditorChange>? Changed;

    /// <summary>工具列狀態改變。</summary>
    event EventHandler<ComposeEditorSelection>? SelectionChanged;

    /// <summary><see cref="IsComposing"/> 改變。</summary>
    event EventHandler? CompositionChanged;

    /// <summary>貼上時有內容被攤平或丟棄，或匯入 HTML 完成。</summary>
    event EventHandler<ComposeEditorReport>? ContentReported;

    /// <summary>使用者貼上或拖入圖片。</summary>
    event EventHandler<ComposePastedImage>? ImagePasted;

    /// <summary>使用者把檔案拖入編輯器。</summary>
    event EventHandler<ComposeDroppedFiles>? FilesDropped;

    /// <summary>使用者以 Tab 或 Shift+Tab 離開編輯器；鍵盤焦點已移到撰寫檢視中相鄰的控制項（見承載者的說明）。</summary>
    event EventHandler<ComposeEditorFocusDirection>? FocusLeft;

    /// <summary>編輯器要求確認一個動作；確認後由呼叫端送出對應的命令，取消時不必做任何事。</summary>
    event EventHandler<ComposeEditorConfirmation>? ConfirmationRequested;

    /// <summary>
    /// 開始一份草稿：結束目前的工作階段（未完成的要求以 <see cref="ComposeEditorStatus.PageLost"/> 結束，引文顯示、圖片來源與唯讀狀態清除），
    /// 以新的工作階段重新載入編輯器頁面。不重建瀏覽器。
    /// </summary>
    /// <param name="format">這份草稿的格式。</param>
    void Start(ComposeEditorFormat format);

    /// <summary>結束目前的工作階段而不開始新的（例如關閉撰寫檢視前，已經讀取並保存了內容）。之後的要求以 <see cref="ComposeEditorStatus.NotStarted"/> 結束。</summary>
    void EndDraft();

    /// <summary>取代整份文件（不進入復原紀錄）。編輯器之後回報一次來源為主機的 <see cref="Changed"/>。</summary>
    /// <param name="documentJson">文件模型的 JSON（例如初始文件產生器的結果）；不符合文件模型時整份拒絕，文件不變。</param>
    /// <param name="cancellationToken">取消等待；已送出的要求仍會被編輯器處理。</param>
    /// <exception cref="ArgumentException">不是 JSON 物件。</exception>
    Task<ComposeEditorStatus> SetDocumentAsync(string documentJson, CancellationToken cancellationToken = default);

    /// <summary>以貼上相同的消毒與轉換規則把 HTML 轉為文件並取代整份文件；完成時引發匯入的 <see cref="ContentReported"/>，其中的圖片以 <see cref="ImagePasted"/> 交出。</summary>
    Task<ComposeEditorStatus> ImportHtmlAsync(string html, CancellationToken cancellationToken = default);

    /// <summary>執行一個命令。</summary>
    Task<ComposeEditorStatus> RunCommandAsync(ComposeEditorCommand command, CancellationToken cancellationToken = default);

    /// <summary>讀取目前的內容（文件模型與序列化的 HTML、純文字）。</summary>
    Task<ComposeEditorContentResult> RequestContentAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 讀出目前選取的範圍與文字（沒有可用的選取時是整份內文），編輯器記住這個範圍供 <see cref="ComposeEditorCommand.ReplaceRange"/> 使用。
    /// 與讀取內容一樣：使用者的編輯還沒回報時以新的修訂自動重送，組字中以短間隔重試。
    /// </summary>
    Task<ComposeEditorTextRangeResult> RequestSelectionAsync(CancellationToken cancellationToken = default);

    /// <summary>提供引文的顯示用 HTML（<c>cid:</c> 已換成 <c>data:</c> 網址）；只保留最新的一份。不改變文件。</summary>
    /// <param name="sourceMessageId">引文節點的來源 Message-ID。</param>
    /// <param name="html">顯示用的 HTML，在沒有任何能力的沙箱框架中顯示。</param>
    void SetQuoteDisplay(string sourceMessageId, string html);

    /// <summary>
    /// 登記內嵌圖片，整份取代先前的登記。實作把每張圖片以只限這個工作階段的網址提供給編輯器顯示；
    /// 只有登記過、而且內容是 PNG、GIF、JPEG 或 WebP 的圖片會被提供。不改變文件。
    /// </summary>
    /// <param name="images">Content-ID（不含角括號）到圖片的內容；最多 1000 張。</param>
    /// <exception cref="ArgumentException">Content-ID 不合法或超過數量上限。</exception>
    void SetImageSources(IReadOnlyDictionary<string, ComposeEditorImage> images);

    /// <summary>設定唯讀（寄送等待附件時）；保留焦點與選取。</summary>
    void SetLocked(bool locked);

    /// <summary>把鍵盤焦點交給編輯器（承載的控制項與頁面中的編輯區）。</summary>
    void Focus(ComposeEditorFocusPosition position);
}
