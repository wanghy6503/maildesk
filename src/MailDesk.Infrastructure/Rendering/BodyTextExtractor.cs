using System.Collections.Frozen;
using System.Text;
using AngleSharp.Dom;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>一個內文部分的純文字，以及其中不轉換的範圍（程式碼、<c>translate="no"</c>、日文或韓文的元素中的文字）。</summary>
/// <param name="Text">文字；換行一律是 <c>\n</c>，段落之間是一個空行。</param>
/// <param name="Protected">不轉換的範圍（起點、終點），依起點排列、互不重疊。</param>
internal sealed record ExtractedText(string Text, IReadOnlyList<(int Start, int End)> Protected);

/// <summary>
/// 把內文部分轉成可讀的純文字，供純文字閱讀與複製內文文字使用。HTML 從消毒後的文件樹取文字（與畫面上的文字相同，
/// 不含樣式與圖片），區塊元素之間換行、段落類的元素之間空一行、<c>br</c> 換行、表格的儲存格以 tab 分隔，
/// 其餘的空白依 HTML 的規則合併（<c>pre</c> 之中保留）。純文字的內文原樣保留，只統一換行。
/// </summary>
/// <remarks>
/// 這與摘要和全文索引去掉標記的方式不同：那裡區塊元素只是一個空白（摘要與索引不需要段落），這裡要保留段落，
/// 純文字閱讀才能以段落為單位整段轉換與顯示。
/// </remarks>
internal static class BodyTextExtractor
{
    /// <summary>前後換行的元素（消毒後只會出現這些區塊元素）。</summary>
    private static readonly FrozenSet<string> BlockElements = FrozenSet.Create(
        StringComparer.Ordinal,
        "address", "blockquote", "caption", "center", "dd", "details", "div", "dl", "dt", "figcaption", "figure",
        "h1", "h2", "h3", "h4", "h5", "h6", "hr", "li", "ol", "p", "pre", "summary", "table", "tbody", "tfoot", "thead", "tr", "ul");

    /// <summary>前後空一行的元素（段落）。</summary>
    private static readonly FrozenSet<string> ParagraphElements = FrozenSet.Create(
        StringComparer.Ordinal,
        "blockquote", "details", "dl", "figure", "h1", "h2", "h3", "h4", "h5", "h6", "hr", "ol", "p", "pre", "table", "ul");

    /// <summary>內容不是可見文字的元素。</summary>
    private static readonly FrozenSet<string> HiddenElements = FrozenSet.Create(StringComparer.Ordinal, "style", "script", "template");

    /// <summary>純文字的內文：只統一換行，沒有不轉換的範圍。</summary>
    public static ExtractedText FromPlainText(string text) => new(text.ReplaceLineEndings("\n"), []);

    /// <summary>從消毒後的 HTML 取文字。</summary>
    /// <param name="root">消毒後的內容所在的元素。</param>
    /// <param name="noTranslate">消毒之前帶有 <c>translate="no"</c> 的範圍；沒有時為 <see langword="null"/>。</param>
    public static ExtractedText FromHtml(IElement root, IReadOnlySet<INode>? noTranslate)
    {
        var writer = new Writer();
        Walk(root, noTranslate, writer);
        return writer.Finish();
    }

    private static void Walk(INode root, IReadOnlySet<INode>? noTranslate, Writer writer)
    {
        // 進入與離開都是一個步驟：離開時元素以 Exit 標記放回堆疊
        var stack = new Stack<(INode Node, bool Exit)>();
        PushChildren(stack, root);
        while (stack.Count > 0)
        {
            (INode node, bool exit) = stack.Pop();
            if (node is IText text)
            {
                writer.Text(text.Data, DomTextConversion.IsMarked(text, noTranslate));
                continue;
            }

            if (node is not IElement element || element.NamespaceUri != NamespaceNames.HtmlUri)
            {
                continue;
            }

            string name = element.LocalName;
            if (exit)
            {
                writer.ExitElement(name, DomTextConversion.IsSkipped(element, noTranslate));
                continue;
            }

            if (HiddenElements.Contains(name))
            {
                continue;
            }

            if (name == "br")
            {
                writer.LineBreak();
                continue;
            }

            writer.EnterElement(name, DomTextConversion.IsSkipped(element, noTranslate));
            stack.Push((element, true));
            PushChildren(stack, element);
        }
    }

    private static void PushChildren(Stack<(INode, bool)> stack, INode node)
    {
        INodeList children = node.ChildNodes;
        for (int i = children.Length - 1; i >= 0; i--)
        {
            stack.Push((children[i], false));
        }
    }

    /// <summary>逐步寫出文字，記錄不轉換的範圍與待補的換行。</summary>
    private sealed class Writer
    {
        private readonly StringBuilder _text = new();
        private readonly List<(int Start, int End)> _protected = [];
        private int _pendingBreaks;
        private int _preDepth;
        private int _protectedDepth;
        private bool _firstCell = true;

        public void Text(string data, bool marked)
        {
            bool isProtected = marked || _protectedDepth > 0;
            string text = _preDepth > 0 ? data.ReplaceLineEndings("\n") : Collapse(data);
            if (text.Length == 0)
            {
                return;
            }

            // 一般文字的空白不出現在行首
            if (_preDepth == 0 && text[0] == ' ' && AtLineStart())
            {
                text = text[1..];
                if (text.Length == 0)
                {
                    return;
                }
            }

            FlushBreaks();
            int start = _text.Length;
            _text.Append(text);
            if (isProtected)
            {
                AddProtected(start, _text.Length);
            }
        }

        public void LineBreak()
        {
            FlushBreaks();
            TrimLineEnd();
            _text.Append('\n');
        }

        public void EnterElement(string name, bool skipped)
        {
            if (skipped)
            {
                _protectedDepth++;
            }

            if (name == "pre")
            {
                _preDepth++;
            }

            if (name == "tr")
            {
                _firstCell = true;
            }
            else if (name is "td" or "th")
            {
                if (!_firstCell)
                {
                    FlushBreaks();
                    TrimLineEnd();
                    _text.Append('\t');
                }

                _firstCell = false;
            }

            Break(name);
        }

        public void ExitElement(string name, bool skipped)
        {
            if (skipped)
            {
                _protectedDepth--;
            }

            if (name == "pre")
            {
                _preDepth--;
            }

            Break(name);
        }

        public ExtractedText Finish()
        {
            TrimEnd();
            return new ExtractedText(_text.ToString(), _protected);
        }

        /// <summary>HTML 的空白合併：連續的空白、tab 與換行成為一個空白；前一個字已是空白時去掉開頭的空白。</summary>
        private string Collapse(string data)
        {
            var builder = new StringBuilder(data.Length);
            bool space = _text.Length > 0 && _pendingBreaks == 0 && _text[^1] == ' ';
            foreach (char c in data)
            {
                if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    if (!space)
                    {
                        builder.Append(' ');
                        space = true;
                    }
                }
                else
                {
                    builder.Append(c);
                    space = false;
                }
            }

            return builder.ToString();
        }

        private void Break(string name)
        {
            if (ParagraphElements.Contains(name))
            {
                _pendingBreaks = 2;
            }
            else if (BlockElements.Contains(name))
            {
                _pendingBreaks = Math.Max(_pendingBreaks, 1);
            }
        }

        private bool AtLineStart() => _text.Length == 0 || _pendingBreaks > 0 || _text[^1] == '\n';

        private void FlushBreaks()
        {
            if (_pendingBreaks == 0)
            {
                return;
            }

            if (_text.Length > 0)
            {
                TrimLineEnd();
                int existing = 0;
                for (int i = _text.Length - 1; i >= 0 && _text[i] == '\n' && existing < 2; i--)
                {
                    existing++;
                }

                _text.Append('\n', Math.Max(0, _pendingBreaks - existing));
            }

            _pendingBreaks = 0;
        }

        /// <summary>去掉這一行結尾的空白（不在 <c>pre</c> 之中時）。</summary>
        private void TrimLineEnd()
        {
            if (_preDepth > 0)
            {
                return;
            }

            int end = _text.Length;
            while (end > 0 && _text[end - 1] is ' ' or '\t')
            {
                end--;
            }

            Truncate(end);
        }

        private void TrimEnd()
        {
            int end = _text.Length;
            while (end > 0 && char.IsWhiteSpace(_text[end - 1]))
            {
                end--;
            }

            Truncate(end);
        }

        private void Truncate(int length)
        {
            if (length == _text.Length)
            {
                return;
            }

            _text.Length = length;
            for (int i = _protected.Count - 1; i >= 0 && _protected[i].End > length; i--)
            {
                (int start, _) = _protected[i];
                if (start >= length)
                {
                    _protected.RemoveAt(i);
                }
                else
                {
                    _protected[i] = (start, length);
                }
            }
        }

        private void AddProtected(int start, int end)
        {
            if (_protected.Count > 0 && _protected[^1].End == start)
            {
                _protected[^1] = (_protected[^1].Start, end);
            }
            else
            {
                _protected.Add((start, end));
            }
        }
    }
}
