using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Reading;

/// <summary>一段內文的格式：HTML 走消毒的管線，其餘文字以純文字呈現。</summary>
public enum BodyTextFormat
{
    PlainText,
    Html,
}

/// <summary>一個已解碼的內文部分。</summary>
/// <param name="Section">MIME 部分編號。</param>
/// <param name="Format">格式。</param>
/// <param name="Text">依字元集解碼後的文字（原始內容檔案不變）。</param>
public sealed record BodyText(string Section, BodyTextFormat Format, string Text);

/// <summary>郵件的一個內嵌部分（可能被 HTML 以 <c>cid:</c> 參照）。</summary>
/// <param name="Section">MIME 部分編號。</param>
/// <param name="ContentId">Content-ID（可能帶角括號，比對時去掉）；沒有時為 <see langword="null"/>。</param>
/// <param name="ContentType">宣告的型別；只供參考，寫進框架之前一律以內容的開頭判斷格式。</param>
/// <param name="Size">大小；未知時為 <see langword="null"/>。</param>
/// <param name="IsDownloaded">內容是否已在本機。</param>
public sealed record InlinePartInfo(string Section, string? ContentId, string ContentType, long? Size, bool IsDownloaded);

/// <summary>閱讀區目前的配色，決定純文字與沒有自訂背景的郵件以什麼顏色顯示。</summary>
public enum ReaderColorScheme
{
    Light,
    Dark,
    HighContrast,
}

/// <summary>產生框架文件時需要的情境。</summary>
/// <param name="Account">郵件所屬的帳號。</param>
/// <param name="SenderAddress">寄件者位址（小寫）；沒有時為 <see langword="null"/>。</param>
/// <param name="HasJunkPlacement">郵件有副本在垃圾郵件中；成立時一律不取得遠端內容。</param>
/// <param name="RemoteContentAllowed">使用者已對這封郵件或這個寄件者放行遠端內容。</param>
/// <param name="ShowOriginalColors">使用者選擇以原色顯示這封郵件。</param>
/// <param name="ColorScheme">閱讀區目前的配色。</param>
public sealed record MessageRenderContext(
    AccountId Account,
    string? SenderAddress,
    bool HasJunkPlacement,
    bool RemoteContentAllowed,
    bool ShowOriginalColors,
    ReaderColorScheme ColorScheme);

/// <summary>產生一封郵件的框架文件的請求。</summary>
/// <param name="Message">郵件。</param>
/// <param name="Bodies">依結構順序的內文部分；沒有任何內文時是空的。</param>
/// <param name="InlineParts">郵件所有的內嵌部分。</param>
/// <param name="Context">情境。</param>
/// <param name="Untruncated">不套用大小的截斷（「顯示完整內容」）；巢狀深度的上限仍然適用。</param>
public sealed record MessageRenderRequest(
    MessageId Message,
    IReadOnlyList<BodyText> Bodies,
    IReadOnlyList<InlinePartInfo> InlineParts,
    MessageRenderContext Context,
    bool Untruncated = false)
{
    /// <summary>
    /// 帳號與全域設定決定的台灣繁體顯示模式（不含單封的切換）。預設是不轉換：結果與沒有這項功能時完全相同，也不載入轉換引擎。
    /// </summary>
    public ChineseConversionMode Conversion { get; init; }

    /// <summary>
    /// 使用者選擇這封郵件顯示原文（單封的暫時切換）。<see cref="Conversion"/> 不是不轉換時仍然判斷轉換會不會改變文字
    /// （<see cref="RenderedMessage.ConversionAvailable"/>），但顯示原文。
    /// </summary>
    public bool ShowOriginal { get; init; }

    /// <summary>
    /// 以純文字閱讀：所有內文部分轉成純文字（HTML 依區塊分段），以空行分段，每段整體轉換（<see cref="Conversion"/> 不是不轉換、
    /// 而且沒有選擇顯示原文時）。不顯示圖片、不摺疊引文。
    /// </summary>
    public bool PlainTextReading { get; init; }
}

/// <summary>框架的色彩處理方式。</summary>
public enum ColorTreatment
{
    /// <summary>以主題的文字色、連結色與內容表面色顯示（純文字，或沒有自訂背景、文字只有黑色的 HTML）。</summary>
    Theme,

    /// <summary>在白色的紙面上以原色顯示。</summary>
    OriginalOnPaper,

    /// <summary>郵件宣告支援深色，以深色的配色方案顯示，由郵件自己調整。</summary>
    MailAdapts,
}

/// <summary>產生框架文件時遇到的資料問題；一個問題不影響其他部分的顯示。</summary>
public enum RenderProblemKind
{
    /// <summary>一個內文部分無法處理，以「無法顯示這段內容」取代。</summary>
    PartFailed,

    /// <summary>巢狀過深的子樹以它的文字取代。</summary>
    NestingTooDeep,

    /// <summary><c>cid:</c> 參照找不到對應的內嵌部分。</summary>
    InlineImageMissing,

    /// <summary>內嵌部分不是可寫進框架的圖片格式，改列在附件。</summary>
    InlineImageUnsupported,

    /// <summary>圖片超過單張或每封郵件合計的上限，改為佔位。</summary>
    ImageLimitReached,

    /// <summary>郵件自己寫的 <c>data:</c> 網址被移除。</summary>
    MailDataUrlRemoved,
}

/// <summary>一個資料問題。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Section">相關的 MIME 部分編號；與部分無關時為 <see langword="null"/>。</param>
public sealed record RenderProblem(RenderProblemKind Kind, string? Section = null);

/// <summary>一封郵件的框架文件與呈現需要的資訊。</summary>
/// <param name="Message">郵件。</param>
public sealed record RenderedMessage(MessageId Message)
{
    /// <summary>
    /// 框架文件的內容（消毒、改寫、標記之後的 HTML，含郵件的樣式元素）。圖片已以 <c>data:</c> 網址寫入；
    /// 末端可摺疊的引文的外層元素帶有 <c>md-quote</c> 類別。受信任頁面在它之前加上政策、量測與基本樣式的宣告。
    /// </summary>
    public required string FrameContent { get; init; }

    /// <summary>框架文件自己的內容安全政策。</summary>
    public required string FrameCsp { get; init; }

    /// <summary>郵件中遠端資源（圖片與背景）的數量，追蹤像素不算。</summary>
    public int RemoteResourceCount { get; init; }

    /// <summary>遠端資源已依放行取得並寫入（取得失敗的仍是佔位）。</summary>
    public bool RemoteContentShown { get; init; }

    /// <summary>移除的追蹤像素數。</summary>
    public int TrackersRemoved { get; init; }

    /// <summary>文字看起來是網址、主機名稱卻與實際網址不同的連結數。</summary>
    public int DeceptiveLinkCount { get; init; }

    /// <summary>有可以摺疊的末端引文。</summary>
    public bool HasQuote { get; init; }

    /// <summary>引文預設摺疊。</summary>
    public bool QuoteFoldedByDefault { get; init; }

    /// <summary>色彩處理方式。</summary>
    public ColorTreatment Colors { get; init; }

    /// <summary>內容超過大小上限而只處理了前段。</summary>
    public bool Truncated { get; init; }

    /// <summary>被參照但還沒有下載的內嵌部分；下載完成後重新產生。</summary>
    public IReadOnlyList<string> PendingInlineSections { get; init; } = [];

    /// <summary>沒有寫進內文、要列在附件的內嵌部分（沒有被參照、格式不支援或超過上限）。</summary>
    public IReadOnlyList<string> InlineSectionsForAttachments { get; init; } = [];

    /// <summary>資料問題。</summary>
    public IReadOnlyList<RenderProblem> Problems { get; init; } = [];

    /// <summary>
    /// 以請求的模式轉換時，內文中至少有一段文字會被改變（不論這次是否顯示轉換後的文字）。
    /// 不轉換、引擎無法使用或沒有任何文字需要改變時為 <see langword="false"/>；卡片據此顯示「已轉換為台灣繁體」與切換。
    /// </summary>
    public bool ConversionAvailable { get; init; }

    /// <summary>框架顯示的是轉換後的文字（<see cref="ConversionAvailable"/> 而且沒有選擇顯示原文）。</summary>
    public bool ConversionApplied { get; init; }
}

/// <summary>一封郵件的內文文字（複製用）。</summary>
/// <param name="Original">原文：各內文部分的文字（HTML 依區塊分段），以空行相接。</param>
/// <param name="Displayed">畫面上顯示的文字：沒有轉換時與 <paramref name="Original"/> 相同。</param>
public sealed record MessageText(string Original, string Displayed);

/// <summary>取得一封郵件的內文文字，與內容管線使用同一套消毒、保護與轉換的規則。</summary>
public interface IMessageTextSource
{
    /// <summary>
    /// 依 <paramref name="request"/> 的模式、單封的切換與是否以純文字閱讀，取得原文與畫面上顯示的文字。
    /// 不擲出例外到呼叫端（取消除外）：內文部分無法處理時那個部分的文字是空的。
    /// </summary>
    Task<MessageText> GetTextAsync(MessageRenderRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// 單一安全渲染服務：郵件內容唯一的 HTML 產生路徑。主閱讀區、獨立閱讀視窗與之後任何顯示郵件內容的地方都經過它。
/// </summary>
public interface IMessageRenderer
{
    /// <summary>
    /// 產生一封郵件的框架文件。不擲出例外到呼叫端（取消除外）：單一部分失敗時以資料問題表示。
    /// 已放行而且不在垃圾郵件中的郵件，會等待遠端圖片取得完成（或逾時）才傳回。
    /// </summary>
    Task<RenderedMessage> RenderAsync(MessageRenderRequest request, CancellationToken cancellationToken = default);
}
