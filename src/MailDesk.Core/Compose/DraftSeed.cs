using System.Globalization;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>
/// 建立草稿時推導出的所有內容；草稿的保存把它寫成第一個修訂，撰寫檢視以它產生編輯器的初始文件。
/// </summary>
/// <param name="Kind">種類。</param>
/// <param name="Format">內文的格式。</param>
/// <param name="Account">
/// 草稿所屬的帳號：回覆、轉寄與再次寄送是來源的帳號，新信是身分的帳號；
/// 新信在多帳號而且沒有可用的身分時為 <see langword="null"/>，由呼叫端決定暫時歸屬的帳號。
/// </param>
/// <param name="Identity">寄件身分；新信在多帳號時可以為 <see langword="null"/>，寄送前必須選擇。</param>
/// <param name="Addresses">收件者、副本與密件副本。</param>
/// <param name="Subject">主旨。</param>
/// <param name="ShowSubject">撰寫檢視預設顯示主旨欄（回覆與全部回覆預設收起）。</param>
/// <param name="References">In-Reply-To 與 References。</param>
/// <param name="Source">來源郵件的識別碼；新信為 <see langword="null"/>。</param>
/// <param name="Thread">本機草稿郵件所屬的討論串；<see langword="null"/> 表示建立新的討論串（新信與再次寄送）。</param>
/// <param name="Quote">引文；只有回覆、全部回覆與轉寄有。</param>
/// <param name="ForwardHeader">轉寄標頭；只有轉寄有。</param>
/// <param name="BodyLines">內文開頭的文字行（來自 <c>mailto:</c> 的 <c>body</c>），每行一個段落；沒有時是空的。</param>
/// <param name="ImportHtml">
/// 再次寄送時來源的內文（消毒後的 HTML），撰寫檢視開啟時交給編輯器轉為文件；其他種類為 <see langword="null"/>。
/// </param>
/// <param name="PartsToCopy">要從來源郵件複製成草稿附件的部分，依附件清單的順序。</param>
/// <param name="InitialFocus">撰寫檢視開啟時的焦點。</param>
public sealed record DraftSeed(
    DraftKind Kind,
    DraftFormat Format,
    AccountId? Account,
    SendingIdentity? Identity,
    DraftAddresses Addresses,
    string Subject,
    bool ShowSubject,
    DraftReferences References,
    MessageId? Source,
    ThreadId? Thread,
    DraftQuote? Quote,
    ForwardHeader? ForwardHeader,
    IReadOnlyList<string> BodyLines,
    string? ImportHtml,
    IReadOnlyList<SourcePartCopy> PartsToCopy,
    ComposeFocus InitialFocus);

/// <summary>引文節點的內容。</summary>
/// <param name="SourceMessageId">來源的 Message-ID 標頭（含角括號）；來源沒有時是空字串。</param>
/// <param name="Kind">回覆或轉寄的引文。</param>
/// <param name="Attribution">引言（已在地化）；轉寄的引文沒有引言（轉寄標頭已說明來源），是空字串。</param>
/// <param name="Html">來源內文消毒後的 HTML，內嵌圖片以 <c>cid:</c> 參照；尚未取得時是空字串。</param>
/// <param name="Text">來源內文的純文字；尚未取得時是空字串。</param>
/// <param name="Collapsed">預設摺疊（回覆的引文摺疊，轉寄的展開）。</param>
public sealed record DraftQuote(string SourceMessageId, QuoteKind Kind, string Attribution, string Html, string Text, bool Collapsed)
{
    /// <summary>已取得來源內文；否則撰寫檢視顯示「無法取得原始內容」，可以之後重試加入。</summary>
    public bool IsContentAvailable => Html.Length > 0 || Text.Length > 0;
}

/// <summary>轉寄標頭的內容（已在地化，空的列已省略）。</summary>
/// <param name="Title">標題列。</param>
/// <param name="Rows">寄件者、日期、主旨、收件者、副本等列。</param>
public sealed record ForwardHeader(string Title, IReadOnlyList<ForwardHeaderRow> Rows);

/// <summary>轉寄標頭的一列。</summary>
/// <param name="Label">標籤。</param>
/// <param name="Value">值。</param>
public sealed record ForwardHeaderRow(string Label, string Value);

/// <summary>要從來源郵件複製成草稿附件的部分屬於哪一種。</summary>
public enum SourcePartKind
{
    /// <summary>一般附件；複製成草稿的一般附件。</summary>
    Attachment,

    /// <summary>被引文參照的內嵌資源；複製成草稿的內嵌附件並保留原本的 Content-ID。</summary>
    InlineResource,

    /// <summary>來源的完整原始內容（以附件轉寄），複製成一個 <c>message/rfc822</c> 附件。</summary>
    OriginalMessage,
}

/// <summary>要從來源郵件複製的一個部分。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Section">MIME 部分編號；<see cref="SourcePartKind.OriginalMessage"/> 是空字串（整封郵件）。</param>
/// <param name="ContentId">內嵌資源的 Content-ID（不含角括號）；其他種類為 <see langword="null"/>。</param>
/// <param name="FileName">附件的檔名。</param>
/// <param name="ContentType">MIME 類型。</param>
/// <param name="Size">位元組數；未知時為 <see langword="null"/>。</param>
public sealed record SourcePartCopy(SourcePartKind Kind, string Section, string? ContentId, string FileName, string ContentType, long? Size);

/// <summary>引文的來源內容，由呼叫端經內容管線取得。</summary>
/// <param name="Html">消毒後的 HTML（內嵌圖片保留 <c>cid:</c> 參照）；來源只有純文字時是空字串。</param>
/// <param name="Text">純文字（來源只有 HTML 時由內容管線轉為文字）。</param>
public sealed record QuoteSource(string Html, string Text);

/// <summary>
/// 推導時需要的在地化文字與格式；Core 不含介面文字，由呼叫端依建立草稿當時的介面語言提供。
/// </summary>
/// <param name="AttributionFormat">引言的複合格式字串：<c>{0}</c> 是日期時間，<c>{1}</c> 是寄件者（名稱加角括號位址，沒有名稱時只有位址）。</param>
/// <param name="ForwardTitle">轉寄標頭的標題列。</param>
/// <param name="FromLabel">轉寄標頭「寄件者」的標籤。</param>
/// <param name="DateLabel">轉寄標頭「日期」的標籤。</param>
/// <param name="SubjectLabel">轉寄標頭「主旨」的標籤。</param>
/// <param name="ToLabel">轉寄標頭「收件者」的標籤。</param>
/// <param name="CcLabel">轉寄標頭「副本」的標籤。</param>
/// <param name="DateTimeFormat">引言與轉寄標頭中日期時間的格式字串。</param>
/// <param name="Culture">格式化日期時間與引言使用的文化特性。</param>
/// <param name="TimeZone">顯示日期時間的時區。</param>
/// <param name="UntitledMessageFileName">以附件轉寄時來源沒有主旨所用的檔名主體（不含 <c>.eml</c>）。</param>
public sealed record ComposeFormatting(
    string AttributionFormat,
    string ForwardTitle,
    string FromLabel,
    string DateLabel,
    string SubjectLabel,
    string ToLabel,
    string CcLabel,
    string DateTimeFormat,
    CultureInfo Culture,
    TimeZoneInfo TimeZone,
    string UntitledMessageFileName);

/// <summary>建立一份草稿的輸入。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Format">內文的格式（撰寫格式的設定）。</param>
/// <param name="Identities">所有可用帳號的所有身分。</param>
/// <param name="Formatting">在地化的文字與格式。</param>
public sealed record DraftRequest(
    DraftKind Kind,
    DraftFormat Format,
    IReadOnlyList<SendingIdentity> Identities,
    ComposeFormatting Formatting)
{
    /// <summary>來源郵件；新信以外的種類必須提供。</summary>
    public SourceMessage? Source { get; init; }

    /// <summary>
    /// 來源的內文（回覆、轉寄的引文與再次寄送的匯入）；尚未取得（例如離線）時為 <see langword="null"/>，
    /// 引文只有引言，之後可以重試加入。
    /// </summary>
    public QuoteSource? Content { get; init; }

    /// <summary>新信：目前的檢視只屬於一個帳號時是那個帳號，否則為 <see langword="null"/>。</summary>
    public AccountId? ViewAccount { get; init; }

    /// <summary>新信：設定的預設寄件身分；沒有設定時為 <see langword="null"/>。</summary>
    public IdentityId? DefaultIdentity { get; init; }

    /// <summary>新信：由 <c>mailto:</c> 網址解析的收件者、主旨與內文；沒有時為 <see langword="null"/>。</summary>
    public MailtoMessage? Mailto { get; init; }
}
