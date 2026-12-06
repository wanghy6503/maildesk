namespace MailDesk.DesignSystem.Markdown;

/// <summary>受限 Markdown 的一個區塊。由 <see cref="RestrictedMarkdown.Parse"/> 產生，只有這裡列出的種類。</summary>
public abstract record MarkdownBlock;

/// <summary>段落。段落中的換行一律是行內的 <see cref="MarkdownLineBreak"/>。</summary>
/// <param name="Inlines">內容。</param>
public sealed record MarkdownParagraph(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

/// <summary>標題；呈現時與段落相同的大小、以粗體顯示。</summary>
/// <param name="Level">層級（1 ～ 6）。</param>
/// <param name="Inlines">內容。</param>
public sealed record MarkdownHeading(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

/// <summary>清單。</summary>
/// <param name="IsOrdered">有編號的清單。</param>
/// <param name="Start">第一項的編號（沒有編號的清單是 1）。</param>
/// <param name="Items">項目，依序。</param>
public sealed record MarkdownList(bool IsOrdered, int Start, IReadOnlyList<MarkdownListItem> Items) : MarkdownBlock;

/// <summary>清單的一個項目，內容是區塊（可以有巢狀的清單）。</summary>
/// <param name="Blocks">內容。</param>
public sealed record MarkdownListItem(IReadOnlyList<MarkdownBlock> Blocks);

/// <summary>程式碼區塊：原樣保留的文字。</summary>
/// <param name="Code">文字。</param>
public sealed record MarkdownCodeBlock(string Code) : MarkdownBlock;

/// <summary>引文。</summary>
/// <param name="Blocks">內容。</param>
public sealed record MarkdownQuote(IReadOnlyList<MarkdownBlock> Blocks) : MarkdownBlock;

/// <summary>分隔線。</summary>
public sealed record MarkdownRule : MarkdownBlock;

/// <summary>受限 Markdown 的一段行內內容。</summary>
public abstract record MarkdownInline;

/// <summary>文字。內嵌的 HTML 也是文字，不解讀任何標記。</summary>
/// <param name="Text">文字。</param>
public sealed record MarkdownTextRun(string Text) : MarkdownInline;

/// <summary>粗體。</summary>
/// <param name="Inlines">內容。</param>
public sealed record MarkdownStrong(IReadOnlyList<MarkdownInline> Inlines) : MarkdownInline;

/// <summary>斜體。</summary>
/// <param name="Inlines">內容。</param>
public sealed record MarkdownEmphasis(IReadOnlyList<MarkdownInline> Inlines) : MarkdownInline;

/// <summary>行內程式碼。</summary>
/// <param name="Text">文字。</param>
public sealed record MarkdownCode(string Text) : MarkdownInline;

/// <summary>
/// 連結：呈現為連結的文字與它的網址，<b>不是</b>可以點擊開啟的超連結；網址只能經由右鍵選單複製。
/// </summary>
/// <param name="Inlines">連結的文字（不含其他連結）。</param>
/// <param name="Address">網址的文字（原樣，不驗證、不正規化）；空的連結只顯示文字。</param>
public sealed record MarkdownLink(IReadOnlyList<MarkdownInline> Inlines, string Address) : MarkdownInline;

/// <summary>圖片：只保留替代文字，圖片的位址在解析時就丟棄，所以呈現時不可能載入任何東西。</summary>
/// <param name="AltText">替代文字（純文字）；沒有時是空字串。</param>
public sealed record MarkdownImage(string AltText) : MarkdownInline;

/// <summary>來源的引用（例如 <c>m1</c>）：呈現時交給呼叫端解析成可以點擊的標籤。</summary>
/// <param name="Token">引用的文字，以引用的樣式比對出的原樣。</param>
public sealed record MarkdownCitationRun(string Token) : MarkdownInline;

/// <summary>換行（段落中的每一個換行，包含沒有以兩個空白結尾的行）。</summary>
public sealed record MarkdownLineBreak : MarkdownInline
{
    public static MarkdownLineBreak Instance { get; } = new();
}
