using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 引文偵測與標記（在消毒後的文件樹上）。只摺疊末端的引文：引文之後還有非空白的非引文內容（行內回覆）、
/// 整封都是引文，或轉寄的內容時不摺疊。可以摺疊的末端引文（連同緊接在前的歸屬行）以帶 <see cref="QuoteClass"/> 類別的
/// <c>div</c> 包起來；受信任頁面依這個類別切換顯示。
/// </summary>
internal static partial class QuoteDetector
{
    /// <summary>可以摺疊的末端引文的外層元素的類別。</summary>
    public const string QuoteClass = "md-quote";

    // 標頭區塊：寄件者那一行之後這麼多行之內，要出現寄件日期、收件者、主旨中的至少兩類
    private const int HeaderWindow = 6;
    private const int HeaderCategoriesRequired = 2;

    // 分隔行與歸屬行都是短的一行；超過這個長度的段落不會被當成標記
    private const int MaxMarkerLength = 400;

    private static readonly Regex[] Attributions =
        [.. QuoteVocabulary.AttributionPatterns.Select(pattern => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))];

    private static readonly Regex OriginalMessageSeparator = new(
        @"^-{2,}\s*(?:" + string.Join('|', QuoteVocabulary.OriginalMessageSeparators.Select(Regex.Escape)) + @")\s*-{2,}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly FrozenSet<string> BlockElements = FrozenSet.Create(
        StringComparer.Ordinal,
        "address", "blockquote", "caption", "center", "dd", "details", "div", "dl", "dt", "figcaption", "figure", "h1", "h2",
        "h3", "h4", "h5", "h6", "hr", "li", "ol", "p", "pre", "summary", "table", "tbody", "td", "tfoot", "th", "thead", "tr", "ul");

    /// <summary>一行文字是否是歸屬行（「On … wrote:」這類）。</summary>
    public static bool IsAttribution(string line)
    {
        string text = Normalize(line);
        return text.Length is > 0 and <= MaxMarkerLength && Attributions.Any(pattern => pattern.IsMatch(text));
    }

    /// <summary>
    /// 偵測並標記 <paramref name="root"/> 之中可以摺疊的末端引文。<paramref name="mayFold"/> 為假時（之後還有其他有內容的內文部分）
    /// 不會有末端引文。傳回是否標記了引文。
    /// </summary>
    public static bool Mark(IElement root, bool mayFold)
    {
        if (!mayFold || !MayHaveQuote(root))
        {
            return false;
        }

        TextModel model = TextModel.Build(root);
        List<Item> items = model.Items;
        if (items.Count == 0)
        {
            return false;
        }

        bool[] quoted = Classify(model, root, out bool forwardMarker, out int markerLine);
        int lastPlain = Array.LastIndexOf(quoted, false);
        if (lastPlain == items.Count - 1 || lastPlain < 0)
        {
            // 沒有末端引文，或整封都是引文
            return false;
        }

        int startLine = items[lastPlain + 1].Line;
        int startItem = lastPlain + 1;
        if (AttributionBefore(model, startLine) is { } attribution)
        {
            startItem = model.Lines[attribution].FirstItem;
            if (startItem == 0)
            {
                // 歸屬行之前沒有任何內容：整封都是引文
                return false;
            }
        }

        bool forwarded = (forwardMarker && startLine >= markerLine) || IsForwarded(model, startLine);
        if (forwarded)
        {
            return false;
        }

        Wrap(root, items[startItem].Node);
        return true;
    }

    /// <summary>
    /// 快速排除沒有任何引文標記可能的內容（例如電子報）：沒有引文元素、Outlook 的回覆區塊，文字中也沒有分隔行的連字號、
    /// 以寄件者標籤開頭的文字或轉寄的說明。成立時才建立逐行的文字模型。
    /// </summary>
    private static bool MayHaveQuote(IElement root)
    {
        foreach (INode node in MailHtml.Descendants(root))
        {
            if (node is IElement element)
            {
                if (element.Is("blockquote") || string.Equals(element.Id, "divRplyFwdMsg", StringComparison.Ordinal)
                    || element.GetAttribute("class") is { } classes
                        && (classes.Contains("gmail_quote", StringComparison.Ordinal) || classes.Contains("yahoo_quoted", StringComparison.Ordinal)))
                {
                    return true;
                }
            }
            else if (node is IText text && MayBeMarker(text.Data))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MayBeMarker(string text)
    {
        if (text.Contains("--", StringComparison.Ordinal))
        {
            return true;
        }

        if (!text.Contains(':', StringComparison.Ordinal) && !text.Contains('\uFF1A', StringComparison.Ordinal))
        {
            return false;
        }

        string start = text.TrimStart();
        return QuoteVocabulary.FromLabels.Any(label => start.StartsWith(label, StringComparison.OrdinalIgnoreCase))
            || QuoteVocabulary.ForwardPhrases.Any(phrase => text.Contains(phrase, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>每個內容項目是否屬於引文：在引文元素之中，或在文字標記（分隔行、標頭區塊、Outlook 的回覆區塊）之後。</summary>
    private static bool[] Classify(TextModel model, IElement root, out bool forwardMarker, out int markerLine)
    {
        Dictionary<IElement, IElement?> containers = QuoteContainers(root);

        // 文件順序的編號，用來判斷內容在第一個內層引文之前或之後（不用逐次比較位置，寬的樹也是線性時間）；
        // 只有外層引文元素需要
        var order = new Dictionary<INode, int>();
        if (containers.Values.Any(first => first is not null))
        {
            foreach (INode node in MailHtml.Descendants(root))
            {
                order[node] = order.Count;
            }
        }

        var quoted = new bool[model.Items.Count];
        if (containers.Count > 0)
        {
            for (int i = 0; i < quoted.Length; i++)
            {
                quoted[i] = InsideContainer(model.Items[i].Node, root, containers, order);
            }
        }

        forwardMarker = false;
        markerLine = model.ReplyBlockLine ?? int.MaxValue;
        for (int line = 0; line < model.Lines.Count && line < markerLine; line++)
        {
            if (quoted[model.Lines[line].FirstItem])
            {
                continue;
            }

            string text = model.Lines[line].Text;
            bool forward = IsForwardSeparator(text);
            if (forward || OriginalMessageSeparator.IsMatch(text) || IsHeaderBlock(model, line))
            {
                markerLine = line;
                forwardMarker = forward;
                break;
            }
        }

        for (int i = 0; i < quoted.Length; i++)
        {
            quoted[i] |= model.Items[i].Line >= markerLine;
        }

        return quoted;
    }

    /// <summary>
    /// 引文元素與它的第一個內層引文元素（沒有內層時為 <see langword="null"/>）。外層引文元素（例如包住幾段引文與行內回覆的
    /// <c>.gmail_quote</c>）中，只有第一個內層引文之前的內容（歸屬行）算引文，之後在內層引文之外的內容是回覆。
    /// </summary>
    private static Dictionary<IElement, IElement?> QuoteContainers(IElement root)
    {
        var containers = new Dictionary<IElement, IElement?>();
        foreach (IElement element in MailHtml.Elements(root))
        {
            if (!IsQuoteElement(element))
            {
                continue;
            }

            containers[element] = null;
            for (INode? parent = element.Parent; parent is not null && parent != root; parent = parent.Parent)
            {
                if (parent is IElement outer && containers.TryGetValue(outer, out IElement? first) && first is null)
                {
                    containers[outer] = element;
                }
            }
        }

        return containers;
    }

    private static bool IsQuoteElement(IElement element)
    {
        if (element.Is("blockquote"))
        {
            if (string.Equals(element.GetAttribute("type"), "cite", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Thunderbird：歸屬行是 .moz-cite-prefix，緊接在後的 blockquote 是引文
            if (element.PreviousElementSibling is { } previous && previous.ClassList.Contains("moz-cite-prefix"))
            {
                return true;
            }
        }

        // 先以字串判斷，不必為每個元素建立類別清單
        return element.GetAttribute("class") is { } classes
            && (classes.Contains("gmail_quote", StringComparison.Ordinal) || classes.Contains("yahoo_quoted", StringComparison.Ordinal))
            && (element.ClassList.Contains("gmail_quote") || element.ClassList.Contains("yahoo_quoted"));
    }

    private static bool InsideContainer(INode node, IElement root, Dictionary<IElement, IElement?> containers, Dictionary<INode, int> order)
    {
        for (INode? parent = node.Parent; parent is not null && parent != root; parent = parent.Parent)
        {
            if (parent is not IElement element || !containers.TryGetValue(element, out IElement? firstInner))
            {
                continue;
            }

            if (firstInner is null || order[node] < order[firstInner])
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>引文開始那一行之前的歸屬行（含被換行成兩行的歸屬行）；傳回歸屬行第一行的索引。</summary>
    private static int? AttributionBefore(TextModel model, int startLine)
    {
        if (startLine >= 1 && IsAttribution(model.Lines[startLine - 1].Text))
        {
            return startLine - 1;
        }

        if (startLine >= 2 && IsAttribution(model.Lines[startLine - 2].Text + " " + model.Lines[startLine - 1].Text))
        {
            return startLine - 2;
        }

        return null;
    }

    /// <summary>轉寄的內容：引文之前或引文開頭是轉寄的分隔行，或引文以主旨帶轉寄前綴的標頭區塊開始。</summary>
    private static bool IsForwarded(TextModel model, int startLine)
    {
        for (int line = Math.Max(0, startLine - 1); line <= startLine + 1 && line < model.Lines.Count; line++)
        {
            if (IsForwardSeparator(model.Lines[line].Text))
            {
                return true;
            }
        }

        for (int line = startLine; line <= startLine + 1 && line < model.Lines.Count; line++)
        {
            if (IsHeaderBlock(model, line) && ForwardedSubject(model, line))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsForwardSeparator(string text) =>
        text.Length <= MaxMarkerLength
        && QuoteVocabulary.ForwardPhrases.Any(phrase => text.Contains(phrase, StringComparison.OrdinalIgnoreCase))
        && (text.Contains("--", StringComparison.Ordinal) || text.EndsWith(':') || text.EndsWith('\uFF1A'));

    private static bool IsHeaderBlock(TextModel model, int line)
    {
        if (LabelValue(model.Lines[line].Text, QuoteVocabulary.FromLabels) is null)
        {
            return false;
        }

        bool date = false, to = false, subject = false;
        for (int next = line + 1; next <= line + HeaderWindow && next < model.Lines.Count; next++)
        {
            string text = model.Lines[next].Text;
            date |= LabelValue(text, QuoteVocabulary.DateLabels) is not null;
            to |= LabelValue(text, QuoteVocabulary.ToLabels) is not null;
            subject |= LabelValue(text, QuoteVocabulary.SubjectLabels) is not null;
        }

        return (date ? 1 : 0) + (to ? 1 : 0) + (subject ? 1 : 0) >= HeaderCategoriesRequired;
    }

    private static bool ForwardedSubject(TextModel model, int headerLine)
    {
        for (int next = headerLine + 1; next <= headerLine + HeaderWindow && next < model.Lines.Count; next++)
        {
            if (LabelValue(model.Lines[next].Text, QuoteVocabulary.SubjectLabels) is { } subject)
            {
                return QuoteVocabulary.ForwardSubjectPrefixes.Any(prefix => LabelValue(subject, [prefix]) is not null);
            }
        }

        return false;
    }

    /// <summary>一行以標籤加冒號（全形或半形）開始時，冒號之後的文字；否則為 <see langword="null"/>。</summary>
    private static string? LabelValue(string text, string[] labels)
    {
        foreach (string label in labels)
        {
            if (text.Length > label.Length && text.StartsWith(label, StringComparison.OrdinalIgnoreCase))
            {
                ReadOnlySpan<char> rest = text.AsSpan(label.Length).TrimStart();
                if (rest.Length > 0 && rest[0] is ':' or '\uFF1A')
                {
                    return rest[1..].Trim().ToString();
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 把 <paramref name="start"/> 起到文件結尾的內容包進一個 <see cref="QuoteClass"/> 的 <c>div</c>，放在 <paramref name="root"/> 的最後。
    /// 起點在巢狀元素之中時，沿途的祖先各複製一個空殼（保留屬性）分成前後兩段，後段移進包裝。
    /// </summary>
    private static void Wrap(IElement root, INode start)
    {
        INode node = Outermost(start, root);
        if (PreviousNonBlank(node) is { } previous && previous.Is("hr"))
        {
            node = previous;
        }

        while (node.Parent is IElement parent && parent != root)
        {
            var copy = (IElement)parent.Clone(deep: false);
            MoveWithFollowing(node, copy);
            parent.Parent!.InsertBefore(copy, parent.NextSibling);
            node = copy;
        }

        IElement wrapper = root.Owner!.CreateElement("div");
        wrapper.ClassList.Add(QuoteClass);
        root.InsertBefore(wrapper, node);
        MoveWithFollowing(node, wrapper);
    }

    /// <summary>從起點往上找到同樣從這個位置開始的最外層元素（之前只有空白的兄弟），讓包裝盡量完整地包住引文元素。</summary>
    private static INode Outermost(INode start, IElement root)
    {
        INode node = start;
        while (node.Parent is IElement parent && parent != root && !HasContentBefore(node))
        {
            node = parent;
        }

        return node;
    }

    private static bool HasContentBefore(INode node)
    {
        for (INode? sibling = node.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
        {
            if (HasContent(sibling))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasContent(INode node) =>
        node is IText text ? !string.IsNullOrWhiteSpace(text.Data)
        : node is IElement element && (element.Is("img") || MailHtml.Descendants(element).Any(child =>
            (child is IText childText && !string.IsNullOrWhiteSpace(childText.Data)) || child.Is("img")));

    private static IElement? PreviousNonBlank(INode node)
    {
        for (INode? sibling = node.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
        {
            if (sibling is IElement element)
            {
                return element;
            }

            if (sibling is IText text && !string.IsNullOrWhiteSpace(text.Data))
            {
                return null;
            }
        }

        return null;
    }

    private static void MoveWithFollowing(INode node, INode target)
    {
        foreach (INode item in DomEdit.DetachWithFollowing(node))
        {
            target.AppendChild(item);
        }
    }

    /// <summary>連續的空白（含不換行空白）合成一個空格並去掉前後的空白。</summary>
    private static string Normalize(string text)
    {
        var normalized = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = normalized.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                normalized.Append(' ');
                pendingSpace = false;
            }

            normalized.Append(c);
        }

        return normalized.ToString();
    }

    /// <summary>內容項目：一個有非空白文字的文字節點或一張圖片，以及它所在的行。</summary>
    private readonly record struct Item(INode Node, int Line);

    /// <summary>一行文字（以區塊元素與換行分開）與它的第一個內容項目。</summary>
    private sealed record Line(string Text, int FirstItem);

    /// <summary>依文件順序把內容分成行；只有含內容項目的行才算一行。</summary>
    private sealed class TextModel
    {
        private readonly StringBuilder _current = new();
        private int _currentFirstItem = -1;

        public List<Line> Lines { get; } = [];

        public List<Item> Items { get; } = [];

        /// <summary>Outlook 的回覆區塊（<c>#divRplyFwdMsg</c>）開始的行；它與之後的內容是引文。</summary>
        public int? ReplyBlockLine { get; private set; }

        public static TextModel Build(IElement root)
        {
            var model = new TextModel();
            var stack = new Stack<(INode Node, bool Exit)>();
            PushChildren(stack, root);
            while (stack.Count > 0)
            {
                (INode node, bool exit) = stack.Pop();
                if (exit)
                {
                    model.BreakLine();
                    continue;
                }

                switch (node)
                {
                    case IText text:
                        model.AddText(text);
                        break;
                    case IElement element when element.Is("br"):
                        model.BreakLine();
                        break;
                    case IElement element when element.Is("img"):
                        model.AddItem(element);
                        break;
                    case IElement element when element.Is("style"):
                        break;
                    case IElement element:
                        bool block = BlockElements.Contains(element.LocalName);
                        if (block)
                        {
                            model.BreakLine();
                            stack.Push((element, true));
                        }

                        if (model.ReplyBlockLine is null && string.Equals(element.Id, "divRplyFwdMsg", StringComparison.Ordinal))
                        {
                            model.BreakLine();
                            model.ReplyBlockLine = model.Lines.Count;
                        }

                        PushChildren(stack, element);
                        break;
                }
            }

            model.BreakLine();
            return model;
        }

        private static void PushChildren(Stack<(INode, bool)> stack, INode node)
        {
            INodeList children = node.ChildNodes;
            for (int i = children.Length - 1; i >= 0; i--)
            {
                stack.Push((children[i], false));
            }
        }

        private void AddText(IText text)
        {
            _current.Append(text.Data);
            if (!string.IsNullOrWhiteSpace(text.Data))
            {
                AddItem(text);
            }
        }

        private void AddItem(INode node)
        {
            if (_currentFirstItem < 0)
            {
                _currentFirstItem = Items.Count;
            }

            Items.Add(new Item(node, Lines.Count));
        }

        private void BreakLine()
        {
            if (_currentFirstItem >= 0)
            {
                Lines.Add(new Line(Normalize(_current.ToString()), _currentFirstItem));
            }

            _current.Clear();
            _currentFirstItem = -1;
        }
    }
}
