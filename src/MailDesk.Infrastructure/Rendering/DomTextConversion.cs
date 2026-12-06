using System.Collections.Frozen;
using AngleSharp.Dom;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 在消毒後的文件樹上轉換顯示的文字：逐一處理允許的文字節點與 <c>alt</c>、<c>title</c> 屬性，不對 HTML 字串整體轉換，
/// 所以標記、樣式、網址、資源與其他屬性都不變。每段文字再由文字層的保護規則保護網址、位址、路徑、日文與保護詞。
/// </summary>
/// <remarks>
/// <para>
/// 不轉換的元素（連同其中的一切，包括屬性）：<c>code</c>、<c>pre</c>、<c>kbd</c>、<c>samp</c>、<c>tt</c>（程式碼與輸出），
/// <c>style</c> 與 <c>script</c>（不是可見的文字），<c>translate="no"</c> 的元素，以及 <c>lang</c> 宣告為日文或韓文的元素。
/// </para>
/// <para>
/// 一個文字節點是一個單位：被行內標籤分開的詞彙（例如 <c>软&lt;b&gt;件&lt;/b&gt;</c>）分在兩個文字節點，各自轉換，
/// 結果可能只有字形而沒有詞彙的轉換。需要完整的詞彙轉換時使用純文字閱讀，它以整段轉換。
/// </para>
/// </remarks>
internal static class DomTextConversion
{
    /// <summary>其中的文字不轉換的元素。</summary>
    private static readonly FrozenSet<string> SkippedElements = FrozenSet.Create(StringComparer.Ordinal, "code", "pre", "kbd", "samp", "tt", "style", "script");

    /// <summary>值是可見文字、可以轉換的屬性。</summary>
    private static readonly string[] TextAttributes = ["alt", "title"];

    /// <summary>
    /// 轉換 <paramref name="root"/> 之下所有允許的文字。<paramref name="apply"/> 為 <see langword="false"/> 時只判斷會不會改變
    /// （結果記在 <paramref name="session"/>），不修改文件。
    /// </summary>
    /// <param name="root">根節點；它自己的屬性不處理。</param>
    /// <param name="session">這封郵件的轉換。</param>
    /// <param name="apply">把轉換後的文字寫回文件。</param>
    /// <param name="noTranslate">消毒之前帶有 <c>translate="no"</c> 的元素（消毒器不保留這個屬性，所以先記下）；沒有時為 <see langword="null"/>。</param>
    public static void Apply(INode root, TextConversionSession session, bool apply, IReadOnlySet<INode>? noTranslate)
    {
        var stack = new Stack<INode>();
        PushChildren(stack, root);
        while (stack.Count > 0)
        {
            INode node = stack.Pop();
            switch (node)
            {
                case IText text when !IsMarked(text, noTranslate):
                    string converted = session.Convert(text.Data);
                    if (apply && !string.Equals(converted, text.Data, StringComparison.Ordinal))
                    {
                        text.Data = converted;
                    }

                    break;

                case IElement element when !IsSkipped(element, noTranslate):
                    foreach (string name in TextAttributes)
                    {
                        if (element.GetAttribute(name) is { Length: > 0 } value)
                        {
                            string result = session.Convert(value);
                            if (apply && !string.Equals(result, value, StringComparison.Ordinal))
                            {
                                element.SetAttribute(name, result);
                            }
                        }
                    }

                    PushChildren(stack, element);
                    break;

                default:
                    break;
            }
        }
    }

    /// <summary>
    /// 消毒之前記下帶有 <c>translate="no"</c> 的元素與它們之中的所有節點：消毒器移除這個屬性，有些元素本身也會被移除而只保留內容，
    /// 所以把子孫節點也記下，被移除的元素中的文字仍然不轉換。沒有這樣的元素時傳回 <see langword="null"/>。
    /// </summary>
    public static HashSet<INode>? CollectNoTranslate(INode root)
    {
        HashSet<INode>? marked = null;
        foreach (IElement element in MailHtml.Elements(root))
        {
            if (marked is not null && marked.Contains(element))
            {
                continue;
            }

            if (string.Equals(element.GetAttribute("translate")?.Trim(), "no", StringComparison.OrdinalIgnoreCase))
            {
                marked ??= [];
                marked.Add(element);
                foreach (INode descendant in MailHtml.Descendants(element))
                {
                    marked.Add(descendant);
                }
            }
        }

        return marked;
    }

    /// <summary>元素連同其中的一切都不轉換。</summary>
    public static bool IsSkipped(IElement element, IReadOnlySet<INode>? noTranslate) =>
        (element.NamespaceUri == NamespaceNames.HtmlUri && SkippedElements.Contains(element.LocalName))
        || (noTranslate is not null && noTranslate.Contains(element))
        || string.Equals(element.GetAttribute("translate")?.Trim(), "no", StringComparison.OrdinalIgnoreCase)
        || IsJapaneseOrKorean(element.GetAttribute("lang"));

    /// <summary>文字節點本身在記下的 <c>translate="no"</c> 範圍中（它的元素在消毒時被移除而只保留內容的情形）。</summary>
    public static bool IsMarked(INode node, IReadOnlySet<INode>? noTranslate) => noTranslate is not null && noTranslate.Contains(node);

    /// <summary>語言標籤的主要子標籤是日文（<c>ja</c>）或韓文（<c>ko</c>），不分大小寫。</summary>
    private static bool IsJapaneseOrKorean(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang))
        {
            return false;
        }

        ReadOnlySpan<char> tag = lang.AsSpan().Trim();
        int dash = tag.IndexOfAny('-', '_');
        ReadOnlySpan<char> primary = dash < 0 ? tag : tag[..dash];
        return primary.Equals("ja", StringComparison.OrdinalIgnoreCase) || primary.Equals("ko", StringComparison.OrdinalIgnoreCase);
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
