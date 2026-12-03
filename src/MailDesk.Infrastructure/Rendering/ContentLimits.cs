using System.Buffers;
using System.Text;
using AngleSharp.Dom;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 內文的大小與深度上限：超大或深層巢狀的郵件不能讓解析、走訪或閱讀頁失去回應。
/// 字元數與元素數的截斷在「顯示完整內容」時不套用；深度的上限一律套用。
/// </summary>
internal static class ContentLimits
{
    /// <summary>一個內文部分處理的最多字元數。</summary>
    public const int MaxCharacters = 1_000_000;

    /// <summary>元素的最大巢狀層數，根元素算第 1 層。</summary>
    public const int MaxDepth = 256;

    /// <summary>一個內文部分保留的最多元素數。</summary>
    public const int MaxElements = 50_000;

    /// <summary>
    /// 解析一個內文部分的時間上限。一般郵件（含 1 MB 的電子報與五千層的巢狀）遠低於這個時間；
    /// 只有讓解析器做不成比例工作的惡意結構會超過，這時這個部分以「無法顯示這段內容」取代。
    /// </summary>
    public static readonly TimeSpan ParseTimeLimit = TimeSpan.FromSeconds(3);

    // 截斷點之前這麼近的距離內若有未結束的字元參照，就切在它之前
    private const int CharacterReferenceWindow = 40;

    private static readonly SearchValues<char> CharacterReferenceEnd = SearchValues.Create(";<> \t\r\n");

    /// <summary>
    /// 把 HTML 截斷到上限之內：不切在標籤或字元參照的中間，也不切開代理字組。未超過上限時傳回原字串。
    /// </summary>
    public static string TruncateHtml(string html, out bool truncated)
    {
        truncated = html.Length > MaxCharacters;
        if (!truncated)
        {
            return html;
        }

        int cut = SafeCut(html, MaxCharacters);

        // 最後一個「<」之後沒有「>」表示切在標籤之中：連同這個不完整的標籤一起捨去
        int tagStart = html.LastIndexOf('<', cut - 1);
        if (tagStart >= 0 && html.IndexOf('>', tagStart, cut - tagStart) < 0)
        {
            cut = tagStart;
        }

        int window = Math.Min(cut, CharacterReferenceWindow);
        int ampersand = html.LastIndexOf('&', cut - 1, window);
        if (ampersand >= 0 && html.AsSpan(ampersand, cut - ampersand).IndexOfAny(CharacterReferenceEnd) < 0)
        {
            cut = ampersand;
        }

        return html[..cut];
    }

    /// <summary>把純文字截斷到上限之內，不切開代理字組。</summary>
    public static string TruncateText(string text, out bool truncated)
    {
        truncated = text.Length > MaxCharacters;
        return truncated ? text[..SafeCut(text, MaxCharacters)] : text;
    }

    /// <summary>
    /// 超過最大層數的子樹以它的文字取代（指令碼、樣式這類不顯示的內容不算文字）。有任何子樹被取代時傳回 <see langword="true"/>。
    /// </summary>
    public static bool LimitDepth(IDocument document)
    {
        if (document.DocumentElement is not { } root)
        {
            return false;
        }

        var tooDeep = new List<IElement>();
        var stack = new Stack<(IElement Element, int Depth)>();
        stack.Push((root, 1));
        while (stack.Count > 0)
        {
            (IElement element, int depth) = stack.Pop();
            if (depth > MaxDepth)
            {
                tooDeep.Add(element);
                continue;
            }

            foreach (IElement child in element.Children)
            {
                stack.Push((child, depth + 1));
            }
        }

        DomEdit.Replace([.. tooDeep.Select(element => VisibleText(element) is { Length: > 0 } text
            ? ((INode)element, new INode[] { document.CreateTextNode(text) })
            : ((INode)element, Array.Empty<INode>()))]);
        return tooDeep.Count > 0;
    }

    /// <summary>
    /// 元素超過上限時，從第一個超過的元素起（依文件順序）之後的內容全部移除。有移除時傳回 <see langword="true"/>。
    /// </summary>
    public static bool LimitElements(IDocument document)
    {
        IElement? first = null;
        int count = 0;
        foreach (IElement element in MailHtml.Elements(document))
        {
            if (++count > MaxElements)
            {
                first = element;
                break;
            }
        }

        if (first is null)
        {
            return false;
        }

        // 這個元素與它之後的兄弟，以及每一層祖先之後的兄弟，就是文件順序中它之後的全部內容
        var removing = new List<INode>();
        for (INode? node = first; node is not null && node is not IDocument; node = node.Parent)
        {
            for (INode? sibling = node == first ? node : node.NextSibling; sibling is not null; sibling = sibling.NextSibling)
            {
                removing.Add(sibling);
            }
        }

        DomEdit.Remove(removing);
        return true;
    }

    /// <summary>子樹中會顯示為文字的部分：略過連同內容移除的元素（指令碼、樣式、範本等）之中的文字。</summary>
    private static string VisibleText(IElement root)
    {
        var text = new StringBuilder();
        var stack = new Stack<INode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            INode node = stack.Pop();
            if (node is IText textNode)
            {
                text.Append(textNode.Data);
                continue;
            }

            if (node is IElement element && MailSanitizer.IsRemovedWithContent(element))
            {
                continue;
            }

            INodeList children = node.ChildNodes;
            for (int i = children.Length - 1; i >= 0; i--)
            {
                stack.Push(children[i]);
            }
        }

        return text.ToString();
    }

    private static int SafeCut(string text, int length) =>
        length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length;
}
