using AngleSharp;
using AngleSharp.Css.Parser;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>內容管線共用的解析、走訪與序列化設定。</summary>
internal static class MailHtml
{
    /// <summary>
    /// CSS 解析的選項：不認得的宣告與規則也保留在物件模型中，才能逐一檢查後決定去留，而不是在解析時悄悄消失或原樣留下。
    /// </summary>
    public static readonly CssParserOptions CssOptions = new()
    {
        IsIncludingUnknownDeclarations = true,
        IsIncludingUnknownRules = true,
        IsToleratingInvalidSelectors = true,
    };

    /// <summary>
    /// 郵件 HTML 的解析器。不執行指令碼，所以 <c>noscript</c> 的內容依一般標記解析，與不允許指令碼的沙箱框架中瀏覽器的解析方式相同。
    /// 巢狀深度只比上限多一層：更深的元素由解析器接成同一層的兄弟，之後連同那一層以文字取代，任何走訪都不會遇到極深的樹。
    /// 不啟用 CSS：啟用時解析器會在建立元素時就解析每個 <c>style</c> 屬性，電子報的解析時間因此多出數倍；
    /// CSS 只在需要的地方以 <see cref="CssParser"/> 解析。解析器可以由多個執行緒同時使用。
    /// </summary>
    public static readonly HtmlParser Parser = new(new HtmlParserOptions { IsScripting = false, MaximumDepth = ContentLimits.MaxDepth + 1 });

    /// <summary>啟用 CSS 的解析器，只給消毒器處理樣式時使用（重新解析樣式元素、消毒一段行內樣式）。</summary>
    public static readonly HtmlParser CssDocumentParser = new(
        new HtmlParserOptions { IsScripting = false, MaximumDepth = ContentLimits.MaxDepth + 1 },
        BrowsingContext.New(Configuration.Default.WithCss(CssOptions)));

    /// <summary>CSS 的解析器：行內樣式的宣告、樣式元素的樣式表與舊式的色彩屬性。</summary>
    public static readonly CssParser CssParser = new(CssOptions);

    /// <summary>序列化的格式：屬性值中的 <c>&lt;</c> 與 <c>&gt;</c> 也編碼，重新解析時不可能被誤認為標記。</summary>
    public static IMarkupFormatter Formatter => MailMarkupFormatter.Instance;

    /// <summary>依文件順序列出 <paramref name="root"/> 的所有子孫節點（不含它自己）。以堆疊走訪而不遞迴；走訪期間不可修改樹。</summary>
    public static IEnumerable<INode> Descendants(INode root)
    {
        var stack = new Stack<INode>();
        PushChildren(stack, root);
        while (stack.Count > 0)
        {
            INode node = stack.Pop();
            yield return node;
            PushChildren(stack, node);
        }
    }

    /// <summary>依文件順序列出 <paramref name="root"/> 之下的所有元素（不含它自己）。</summary>
    public static IEnumerable<IElement> Elements(INode root) => Descendants(root).OfType<IElement>();

    /// <summary>HTML 命名空間中名稱為 <paramref name="localName"/> 的元素。</summary>
    public static bool Is(this INode node, string localName) =>
        node is IElement element
        && element.NamespaceUri == NamespaceNames.HtmlUri
        && string.Equals(element.LocalName, localName, StringComparison.Ordinal);

    /// <summary><paramref name="node"/> 是否位於名稱為 <paramref name="localName"/> 的元素之中（在 <paramref name="root"/> 之下）。</summary>
    public static bool IsInside(INode node, string localName, INode root)
    {
        for (INode? parent = node.Parent; parent is not null && parent != root; parent = parent.Parent)
        {
            if (parent.Is(localName))
            {
                return true;
            }
        }

        return false;
    }

    private static void PushChildren(Stack<INode> stack, INode node)
    {
        INodeList children = node.ChildNodes;
        for (int i = children.Length - 1; i >= 0; i--)
        {
            stack.Push(children[i]);
        }
    }
}
