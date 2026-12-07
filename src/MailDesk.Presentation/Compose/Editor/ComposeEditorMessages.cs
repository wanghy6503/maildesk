namespace MailDesk.Presentation.Compose.Editor;

/// <summary>編輯器拒絕主機訊息的原因。</summary>
public enum ComposeEditorRejectReason
{
    UnknownType,
    WrongSession,
    StaleRevision,
    InvalidPayload,
    Composing,
    NotInitialized,
}

/// <summary>主機不接受一則編輯器訊息的原因。</summary>
public enum ComposeEditorMessageProblem
{
    /// <summary>超過大小上限。</summary>
    TooLarge,

    /// <summary>不是 JSON 物件，或沒有字串的 <c>type</c>。</summary>
    Malformed,

    /// <summary>型別不是協定中編輯器會送的。</summary>
    UnknownType,

    /// <summary>沒有工作階段，或不是目前這一次載入的。</summary>
    WrongSession,

    /// <summary>多了或少了欄位。</summary>
    UnexpectedFields,

    /// <summary>欄位的型別或值不合法。</summary>
    InvalidField,
}

/// <summary>一則通過驗證的編輯器訊息。</summary>
public abstract record ComposeEditorMessage;

/// <summary>頁面載入完成，可以接受 <c>init</c>。</summary>
public sealed record ComposeEditorReadyMessage : ComposeEditorMessage;

/// <summary>文件改變。</summary>
public sealed record ComposeEditorChangedMessage(ComposeEditorChange Change) : ComposeEditorMessage;

/// <summary>回覆 <c>requestContent</c>。</summary>
public sealed record ComposeEditorContentMessage(string RequestId, ComposeEditorContent Content) : ComposeEditorMessage;

/// <summary>工具列狀態。</summary>
public sealed record ComposeEditorSelectionMessage(ComposeEditorSelection Selection) : ComposeEditorMessage;

/// <summary>回覆 <c>requestSelection</c>：讀出的選取。</summary>
public sealed record ComposeEditorSelectedTextMessage(ComposeEditorTextRange Range) : ComposeEditorMessage;

/// <summary>輸入法組字開始或結束（只有狀態，沒有文字）。</summary>
public sealed record ComposeEditorCompositionMessage(bool IsComposing) : ComposeEditorMessage;

/// <summary>貼上或匯入的報告。</summary>
public sealed record ComposeEditorReportMessage(ComposeEditorReport Report) : ComposeEditorMessage;

/// <summary>貼上或拖入的圖片。</summary>
public sealed record ComposeEditorImagePastedMessage(ComposePastedImage Image) : ComposeEditorMessage;

/// <summary>檔案被拖入；路徑在訊息的附加物件中，由頁面的承載者取得。</summary>
public sealed record ComposeEditorFilesDroppedMessage : ComposeEditorMessage;

/// <summary>使用者以 Tab 或 Shift+Tab 離開編輯器。</summary>
public sealed record ComposeEditorFocusLeaveMessage(ComposeEditorFocusDirection Direction) : ComposeEditorMessage;

/// <summary>需要主機確認的動作。</summary>
public sealed record ComposeEditorConfirmMessage(ComposeEditorConfirmation Action) : ComposeEditorMessage;

/// <summary>編輯器拒絕了一則主機訊息。</summary>
/// <param name="Reason">原因。</param>
/// <param name="RejectedType">被拒絕的訊息型別（最多 64 個字元）；不是物件的訊息為 <see langword="null"/>。</param>
public sealed record ComposeEditorRejectedMessage(ComposeEditorRejectReason Reason, string? RejectedType) : ComposeEditorMessage;
