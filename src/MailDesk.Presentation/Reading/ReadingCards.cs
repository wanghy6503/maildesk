using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;

namespace MailDesk.Presentation.Reading;

/// <summary>行內通知的種類；同一張卡片中每種最多一則，依這裡的順序排列。</summary>
public enum ReadingNoticeKind
{
    /// <summary>可疑郵件。</summary>
    Suspicious,

    /// <summary>遠端內容已阻擋。</summary>
    RemoteContent,

    /// <summary>內容過大，只顯示部分。</summary>
    Truncated,

    /// <summary>內文無法顯示的原因。</summary>
    BodyUnavailable,

    /// <summary>部分內容無法顯示（資料問題）。</summary>
    DataProblem,

    /// <summary>
    /// 內文的文字被轉換為台灣繁體（或可以轉換而正顯示原文）：標示與切換（顯示原文／顯示台灣繁體）、以純文字閱讀、
    /// 複製原文與複製顯示的文字。沒有任何文字會被改變時沒有這則通知。
    /// </summary>
    Converted,
}

/// <summary>行內通知的一個動作。</summary>
/// <param name="Id">動作的識別；使用者按下時原樣送回。</param>
/// <param name="Label">已在地化的文字。</param>
public sealed record ReadingNoticeAction(string Id, string Label);

/// <summary>一則行內通知。文字都已在地化，由頁面以文字節點呈現。</summary>
public sealed record ReadingNotice(
    ReadingNoticeKind Kind,
    string Text,
    IReadOnlyList<string> Details,
    IReadOnlyList<ReadingNoticeAction> Actions);

/// <summary>附件的狀態。</summary>
public enum ReadingAttachmentState
{
    NotDownloaded,
    Downloading,
    Downloaded,
    Failed,
}

/// <summary>附件列上的一個附件。</summary>
/// <param name="Section">MIME 部分編號，也是它在閱讀頁上的識別。</param>
/// <param name="Name">顯示用的檔名（已移除控制字元與雙向格式字元）。</param>
/// <param name="SizeText">已格式化的大小。</param>
/// <param name="State">狀態。</param>
/// <param name="Progress">下載進度（0 ～ 100）；不在下載中或進度未知時為 <see langword="null"/>。</param>
/// <param name="Icon">類型圖示的名稱。</param>
public sealed record ReadingAttachment(
    string Section,
    string Name,
    string SizeText,
    ReadingAttachmentState State,
    double? Progress,
    string Icon);

/// <summary>卡片的內文狀態。</summary>
public enum ReadingBodyKind
{
    /// <summary>摺疊的卡片沒有內文。</summary>
    None,

    /// <summary>骨架；<see cref="ReadingBody.Text"/> 是額外的說明。</summary>
    Loading,

    /// <summary>只有一段說明文字。</summary>
    Message,

    /// <summary>郵件內容，在沙箱框架中顯示。</summary>
    Frame,
}

/// <summary>卡片的內文。</summary>
/// <param name="Kind">種類。</param>
public sealed record ReadingBody(ReadingBodyKind Kind)
{
    public static readonly ReadingBody None = new(ReadingBodyKind.None);

    /// <summary><see cref="ReadingBodyKind.Loading"/> 或 <see cref="ReadingBodyKind.Message"/> 的說明；沒有時為 <see langword="null"/>。</summary>
    public string? Text { get; init; }

    /// <summary>框架文件的內容。</summary>
    public string? FrameContent { get; init; }

    /// <summary>框架文件自己的內容安全政策。</summary>
    public string? FrameCsp { get; init; }

    /// <summary>內容中有可以摺疊的末端引文。</summary>
    public bool HasQuote { get; init; }

    /// <summary>引文預設摺疊。</summary>
    public bool QuoteCollapsed { get; init; }

    /// <summary>色彩處理方式。</summary>
    public ColorTreatment Colors { get; init; }
}

/// <summary>卡片上的動作。</summary>
public enum ReadingCardAction
{
    /// <summary>回覆這封（逐封命令）。</summary>
    Reply,

    /// <summary>全部回覆這封（逐封命令）。</summary>
    ReplyAll,

    /// <summary>轉寄這封（逐封命令）。</summary>
    Forward,

    /// <summary>逐封命令的選單（標為未讀、星號、刪除、以附件轉寄、再次寄送）。</summary>
    More,

    /// <summary>草稿卡片的「繼續編輯」：本機草稿直接開啟，伺服器上其他用戶端的草稿先採用再開啟。</summary>
    ContinueDraft,

    /// <summary>草稿卡片的「捨棄」，之後 10 秒內可以復原。</summary>
    DiscardDraft,

    /// <summary>退訂（郵件有可以使用的退訂方式時才出現）：一鍵退訂、以 <c>mailto:</c> 開成新信或開啟退訂的網頁。</summary>
    Unsubscribe,
}

/// <summary>卡片標頭的警示種類；同一張卡片中每種最多一則，依這裡的順序排列。</summary>
public enum ReadingCardWarningKind
{
    /// <summary>回覆地址的可註冊網域與寄件者不同。</summary>
    ReplyTo,

    /// <summary>郵件含有文字看起來是網址、實際卻前往其他主機的連結。</summary>
    DeceptiveLinks,
}

/// <summary>卡片標頭的一則警示；摺疊與展開時都顯示。文字已在地化，頁面以文字節點呈現。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Text">說明。</param>
public sealed record ReadingCardWarning(ReadingCardWarningKind Kind, string Text);

/// <summary>卡片上的一個動作與它此刻的可用性。</summary>
/// <param name="Action">動作。</param>
/// <param name="UnavailableReason">不可用的原因（已在地化）；可用時為 <see langword="null"/>。</param>
public sealed record ReadingCardActionState(ReadingCardAction Action, string? UnavailableReason);

/// <summary>詳細標頭的一列。</summary>
public sealed record ReadingDetailRow(string Label, string Value);

/// <summary>討論串中的一張郵件卡片。所有文字都已在地化，頁面以文字節點呈現。</summary>
/// <param name="Message">郵件。</param>
public sealed record ReadingCard(MessageId Message)
{
    /// <summary>展開顯示內文。</summary>
    public required bool Expanded { get; init; }

    /// <summary>可以摺疊；最後一封顯示的郵件不能摺疊。</summary>
    public required bool Collapsible { get; init; }

    /// <summary>草稿：頁面以草稿卡片呈現（收件者、摘要與「繼續編輯」「捨棄」），不下載也不顯示內文。</summary>
    public required bool Draft { get; init; }

    /// <summary>衝突副本的標示（「衝突的版本」與它的來源）；不是衝突副本時為 <see langword="null"/>。</summary>
    public string? Conflict { get; init; }

    /// <summary>寄件者的顯示名稱，沒有時是位址。</summary>
    public required string Sender { get; init; }

    /// <summary>展開時顯示在名稱旁的位址；與名稱相同時是空字串。</summary>
    public required string SenderAddress { get; init; }

    /// <summary>頭像的文字（名稱的第一個字）。</summary>
    public required string AvatarText { get; init; }

    /// <summary>頭像的識別色（1 ～ 8），由寄件者位址決定。</summary>
    public required int AvatarColor { get; init; }

    /// <summary>內文摘要的第一行。</summary>
    public required string Snippet { get; init; }

    public required bool HasAttachments { get; init; }

    public required string Time { get; init; }

    public required string FullTime { get; init; }

    /// <summary>收件者摘要，按下時展開詳細標頭。</summary>
    public required string Recipients { get; init; }

    public IReadOnlyList<ReadingDetailRow> Details { get; init; } = [];

    /// <summary>標頭的警示（回覆地址與寄件者不同、含有文字與網址不符的連結），依種類的順序；沒有時是空的。</summary>
    public IReadOnlyList<ReadingCardWarning> Warnings { get; init; } = [];

    public IReadOnlyList<ReadingNotice> Notices { get; init; } = [];

    /// <summary>郵件中的會議邀請，顯示在內文的上方；沒有邀請或卡片摺疊時為 <see langword="null"/>。</summary>
    public ReadingInvite? Invite { get; init; }

    public IReadOnlyList<ReadingAttachment> Attachments { get; init; } = [];

    /// <summary>卡片的動作，依呈現的順序；頁面只在展開時顯示。</summary>
    public IReadOnlyList<ReadingCardActionState> Actions { get; init; } = [];

    public ReadingBody Body { get; init; } = ReadingBody.None;
}

/// <summary>閱讀頁上的一列：一張卡片，或一個摺疊群組。</summary>
public abstract record ReadingItem;

/// <summary>一張郵件卡片。</summary>
public sealed record ReadingCardItem(ReadingCard Card) : ReadingItem;

/// <summary>連續數封摺疊的郵件合成的一列；按下時群組內全部展開。</summary>
/// <param name="GroupId">群組的識別。</param>
/// <param name="Label">「N 封較早的郵件」。</param>
public sealed record ReadingGroupItem(string GroupId, string Label) : ReadingItem;
