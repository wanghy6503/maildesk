namespace MailDesk.Presentation.Compose.Editor;

/// <summary>編輯器的格式。只在開始一份草稿時指定；之後只由轉換命令改變。</summary>
public enum ComposeEditorFormat
{
    Html,
    Plain,
}

/// <summary>一次要求（設定文件、匯入、命令、讀取內容）的結果。</summary>
public enum ComposeEditorStatus
{
    /// <summary>編輯器接受並執行了要求。</summary>
    Applied,

    /// <summary>
    /// 編輯器的文件在要求送達之前已經改變（使用者的編輯還沒回報）。<see cref="IComposeEditor.Revision"/> 已更新為最新的修訂，
    /// 呼叫端依操作的語意決定是否再送一次（再呼叫一次就會帶最新的修訂）。
    /// </summary>
    StaleRevision,

    /// <summary>編輯器拒絕了要求的內容：不符合文件模型、命令目前無法執行（例如沒有引文時展開引文），或格式不允許這個命令。</summary>
    Rejected,

    /// <summary>輸入法一直在組字，重試到上限仍無法執行。</summary>
    Composing,

    /// <summary>編輯器在時限內沒有回應。</summary>
    TimedOut,

    /// <summary>處理這個要求的頁面已經不在：頁面重新載入、瀏覽器程序結束、網頁區卸載，或已經換了草稿（<see cref="IComposeEditor.Start"/>、<see cref="IComposeEditor.EndDraft"/>）。</summary>
    PageLost,

    /// <summary>還沒有以 <see cref="IComposeEditor.Start"/> 開始一份草稿。</summary>
    NotStarted,
}

/// <summary>文件改變的來源。</summary>
public enum ComposeEditorChangeOrigin
{
    /// <summary>使用者的編輯；用來判斷草稿是否已修改。</summary>
    User,

    /// <summary>主機的訊息造成的改變，或使用者展開、摺疊引文（不使草稿成為已修改）。</summary>
    Host,
}

/// <summary>把焦點交給編輯器時游標的位置。</summary>
public enum ComposeEditorFocusPosition
{
    Start,
    End,

    /// <summary>回到上一次的選取。</summary>
    Restore,
}

/// <summary>使用者以 Tab 或 Shift+Tab 離開編輯器的方向。</summary>
public enum ComposeEditorFocusDirection
{
    Next,
    Previous,
}

/// <summary>內容報告的來源。</summary>
public enum ComposeEditorReportKind
{
    /// <summary>貼上或拖入；只在有內容被攤平或丟棄時送出。</summary>
    Paste,

    /// <summary>匯入 HTML；每次匯入完成都送出。</summary>
    Import,
}

/// <summary>編輯器要求主機以對話框確認的動作。確認之後由呼叫端送出對應的命令。</summary>
public enum ComposeEditorConfirmation
{
    /// <summary>把引文改為可編輯；確認後送出 <see cref="ComposeEditorCommand.MakeQuoteEditable"/>。</summary>
    MakeQuoteEditable,
}

/// <summary>編輯器頁面不在的原因。</summary>
public enum ComposeEditorPageLossReason
{
    /// <summary>網頁區卸載，瀏覽器已關閉。網頁區再次載入時會自動重新初始化。</summary>
    Unloaded,

    /// <summary>頁面的渲染程序結束或沒有回應；主機會自動以新的頁面重新初始化。</summary>
    ProcessFailed,

    /// <summary>整個瀏覽器程序結束；要等網頁區重新載入（例如重新顯示撰寫檢視）才能再使用。</summary>
    BrowserExited,

    /// <summary>頁面自己重新載入了；主機會立即重新初始化。</summary>
    Reloaded,

    /// <summary>編輯器拒絕了初始化的訊息；這是主機端的錯誤，不會自動恢復。</summary>
    InitializationRejected,
}

/// <summary>文件改變了。</summary>
/// <param name="Revision">改變之後的修訂。</param>
/// <param name="Origin">改變的來源。</param>
public sealed record ComposeEditorChange(long Revision, ComposeEditorChangeOrigin Origin);

/// <summary>編輯器目前的內容，由編輯器的序列化器產生；主機不產生也不修改郵件 HTML。</summary>
/// <param name="Revision">內容對應的修訂。</param>
/// <param name="DocumentJson">文件模型（JSON 文字），是草稿內文的真實來源。</param>
/// <param name="Html">序列化的郵件 HTML 片段。</param>
/// <param name="Text">序列化的純文字。</param>
/// <param name="UserText">不含簽名、引文與轉寄標頭的純文字，送出前檢查「提到附件」用。</param>
/// <param name="UnfilledVariables">還沒填寫的範本變數數量。</param>
public sealed record ComposeEditorContent(long Revision, string DocumentJson, string Html, string Text, string UserText, int UnfilledVariables);

/// <summary>讀取內容的結果。</summary>
/// <param name="Status">結果；只有 <see cref="ComposeEditorStatus.Applied"/> 時有內容。</param>
/// <param name="Content">內容；其他結果為 <see langword="null"/>。</param>
public sealed record ComposeEditorContentResult(ComposeEditorStatus Status, ComposeEditorContent? Content);

/// <summary>
/// 讀出的選取：範圍與其中的純文字（段落之間以換行分隔）。編輯器以 <see cref="RangeId"/> 記住這個範圍並隨之後的編輯移動它，
/// <see cref="ComposeEditorCommand.ReplaceRange"/> 只在範圍內的文字沒有被改動、而且仍等於 <see cref="Text"/> 時取代。
/// 整份文件被取代（重新載入、設定文件、匯入、格式轉換）之後，先前讀出的範圍全部作廢。
/// </summary>
/// <param name="Revision">讀出時的文件修訂。</param>
/// <param name="RangeId">範圍的識別（讀取要求的識別碼），取代時帶回。</param>
/// <param name="From">範圍在文件中的開始位置。</param>
/// <param name="To">範圍在文件中的結束位置。</param>
/// <param name="Text">範圍的純文字：換行節點是換行，範本變數寫成 <c>{{名稱}}</c>，圖片沒有文字。</param>
/// <param name="IsWholeBody">
/// 沒有可用的選取（沒有選取文字，或選取包含簽名、轉寄標頭、引文）時是整份內文：文件開頭到第一個簽名、轉寄標頭或引文之前。
/// </param>
public sealed record ComposeEditorTextRange(long Revision, string RangeId, int From, int To, string Text, bool IsWholeBody);

/// <summary>讀出選取的結果。</summary>
/// <param name="Status">結果；只有 <see cref="ComposeEditorStatus.Applied"/> 時有範圍。輸入法組字中一直到重試的上限時是 <see cref="ComposeEditorStatus.Composing"/>。</param>
/// <param name="Range">範圍；其他結果為 <see langword="null"/>。</param>
public sealed record ComposeEditorTextRangeResult(ComposeEditorStatus Status, ComposeEditorTextRange? Range);

/// <summary>工具列狀態，選取改變時送出（編輯器節流到每 100 毫秒最多一次）。</summary>
/// <param name="Focused">編輯器擁有鍵盤焦點。</param>
/// <param name="Marks">游標所在的標記名稱（例如 <c>bold</c>、<c>link</c>）。</param>
/// <param name="Color">文字色彩的代號（<c>c1</c> ～ <c>c10</c>）；沒有時為 <see langword="null"/>。</param>
/// <param name="Size">字級（<c>small</c>、<c>large</c>、<c>huge</c>）；標準字級為 <see langword="null"/>。</param>
/// <param name="Align">段落對齊（<c>left</c>、<c>center</c>、<c>right</c>）；不在段落中或純文字格式時為 <see langword="null"/>。</param>
/// <param name="Blocks">游標所在的區塊型別，由內到外。</param>
/// <param name="Link">目前連結的網址；沒有時為 <see langword="null"/>。</param>
/// <param name="CanUndo">可以復原。</param>
/// <param name="CanRedo">可以重做。</param>
/// <param name="InVariable">選取的是範本變數。</param>
public sealed record ComposeEditorSelection(
    bool Focused,
    IReadOnlyList<string> Marks,
    string? Color,
    string? Size,
    string? Align,
    IReadOnlyList<string> Blocks,
    string? Link,
    bool CanUndo,
    bool CanRedo,
    bool InVariable);

/// <summary>貼上或匯入時被攤平或丟棄的內容的數量，介面以短暫通知告知使用者。</summary>
public sealed record ComposeEditorReport(ComposeEditorReportKind Kind, int FlattenedTables, int DroppedImages, int DroppedElements);

/// <summary>貼上或拖入的圖片。呼叫端保存為內嵌附件後以 <see cref="ComposeEditorCommand.InsertImage"/> 插入（純文字草稿中加為一般附件）。</summary>
/// <param name="Name">檔名（編輯器提供，可能只是 <c>image</c>）。</param>
/// <param name="MimeType"><c>image/png</c>、<c>image/jpeg</c>、<c>image/gif</c> 或 <c>image/webp</c>，由編輯器宣告。</param>
/// <param name="Data">圖片的位元組，最多 10 MiB。</param>
public sealed record ComposePastedImage(string Name, string MimeType, ReadOnlyMemory<byte> Data);

/// <summary>拖入編輯器的檔案（圖片以外）。主機只取得路徑，不讀取內容；呼叫端加為附件。</summary>
/// <param name="Paths">檔案的完整路徑，依拖入的順序。</param>
public sealed record ComposeDroppedFiles(IReadOnlyList<string> Paths);

/// <summary>編輯器頁面不在了；所有未完成的要求都已以 <see cref="ComposeEditorStatus.PageLost"/> 結束。</summary>
public sealed record ComposeEditorPageLost(ComposeEditorPageLossReason Reason);
