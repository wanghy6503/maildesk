namespace MailDesk.Core.Compose;

/// <summary>草稿的種類，決定建立時如何推導收件者、主旨、身分與內文。</summary>
public enum DraftKind
{
    /// <summary>新信。</summary>
    New,

    /// <summary>回覆寄件者（或回覆地址）。</summary>
    Reply,

    /// <summary>回覆寄件者與其他所有收件者。</summary>
    ReplyAll,

    /// <summary>轉寄：轉寄標頭、引文與來源的附件。</summary>
    Forward,

    /// <summary>以附件轉寄：來源的完整原始內容成為一個郵件附件。</summary>
    ForwardAsAttachment,

    /// <summary>再次寄送自己寄出的郵件：沿用來源的收件者、主旨與內文，成為新的討論串。</summary>
    Resend,
}

/// <summary>草稿內文的格式。</summary>
public enum DraftFormat
{
    /// <summary>HTML：編輯器有格式工具列，文件可以有標記與具型別的節點。</summary>
    Html,

    /// <summary>純文字：文件只有段落、文字與換行。</summary>
    Plain,
}

/// <summary>引文節點的種類；轉寄的引文預設展開、沒有左框線。</summary>
public enum QuoteKind
{
    /// <summary>回覆與全部回覆的引文。</summary>
    Reply,

    /// <summary>轉寄的引文。</summary>
    Forward,
}

/// <summary>撰寫檢視開啟一份新草稿時，鍵盤焦點的初始位置。</summary>
public enum ComposeFocus
{
    /// <summary>收件者欄位（收件者是空的）。</summary>
    Recipients,

    /// <summary>主旨欄位（已有收件者而主旨是空的）。</summary>
    Subject,

    /// <summary>內文的開頭。</summary>
    Body,
}
