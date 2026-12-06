using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MailDesk.DesignSystem.Markdown;

/// <summary>
/// 受限的 Markdown 解析器，給模型的輸出這類不可信的文字使用：只認得段落、粗體與斜體、清單、標題、程式碼、引文、分隔線、
/// 連結與圖片，其他一切（內嵌的 HTML、參照式連結、表格）都是文字。
/// </summary>
/// <remarks>
/// <para>
/// 安全的性質由模型保證，不依賴呈現：連結只留下文字與網址的文字（<see cref="MarkdownLink"/>），圖片只留下替代文字、位址在解析時就丟棄
/// （<see cref="MarkdownImage"/>），HTML 一律是 <see cref="MarkdownTextRun"/>。
/// </para>
/// <para>
/// 與 CommonMark 的差異（刻意的簡化）：段落中的每一個換行都是換行（模型的輸出常以單一換行分行，中日韓文字以空白連接也不自然）；
/// 不支援以四個空白縮排的程式碼、底線式的標題與參照式連結；清單可以直接接在段落之後。
/// </para>
/// <para>
/// 指定 <c>citationPattern</c> 時，文字（不含程式碼與網址）中符合的部分成為 <see cref="MarkdownCitationRun"/>：樣式有名為 <c>token</c> 的群組時，
/// 群組的每一次擷取各是一個引用（例如 <c>[m1, m3]</c> 成為兩個），否則整段符合的文字是一個引用；符合的其餘文字（例如方括號）不顯示。
/// </para>
/// <para>純函式，可以從任何執行緒呼叫。</para>
/// </remarks>
public static partial class RestrictedMarkdown
{
    /// <summary>容器（清單、引文）與行內強調、連結的最大巢狀深度；更深的內容以文字呈現。</summary>
    public const int MaxDepth = 8;

    /// <summary>解析文字；<see langword="null"/> 或空白時沒有任何區塊。</summary>
    /// <param name="markdown">受限 Markdown 的文字。</param>
    /// <param name="citationPattern">來源引用的樣式；<see langword="null"/> 時不辨識引用。</param>
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown, Regex? citationPattern = null)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [];
        }

        string[] lines = markdown.ReplaceLineEndings("\n").Split('\n');
        return new Parser(citationPattern).Blocks(lines, 0);
    }

    /// <summary>行內內容的純文字（強調的標記去掉、連結只取文字、圖片取替代文字、引用取原樣）。</summary>
    public static string PlainText(IEnumerable<MarkdownInline> inlines)
    {
        ArgumentNullException.ThrowIfNull(inlines);
        var text = new StringBuilder();
        AppendPlain(text, inlines);
        return text.ToString();
    }

    private static void AppendPlain(StringBuilder text, IEnumerable<MarkdownInline> inlines)
    {
        foreach (MarkdownInline inline in inlines)
        {
            switch (inline)
            {
                case MarkdownTextRun run:
                    text.Append(run.Text);
                    break;
                case MarkdownCode code:
                    text.Append(code.Text);
                    break;
                case MarkdownStrong strong:
                    AppendPlain(text, strong.Inlines);
                    break;
                case MarkdownEmphasis emphasis:
                    AppendPlain(text, emphasis.Inlines);
                    break;
                case MarkdownLink link:
                    AppendPlain(text, link.Inlines);
                    break;
                case MarkdownImage image:
                    text.Append(image.AltText);
                    break;
                case MarkdownCitationRun citation:
                    text.Append(citation.Token);
                    break;
                case MarkdownLineBreak:
                    text.Append('\n');
                    break;
            }
        }
    }

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:[ \t]+(.*?))?(?:[ \t]+#+)?[ \t]*$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^ {0,3}(?:(?:\*[ \t]*){3,}|(?:-[ \t]*){3,}|(?:_[ \t]*){3,})$", RegexOptions.CultureInvariant)]
    private static partial Regex RuleLine();

    [GeneratedRegex(@"^( {0,3})(`{3,}|~{3,})(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex FenceLine();

    [GeneratedRegex(@"^( {0,3})(?:([-*+])|(\d{1,9})([.)]))(?:([ \t]+)(.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex ListLine();

    [GeneratedRegex(@"^ {0,3}>[ ]?(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex QuoteLine();

    [GeneratedRegex(@"^<([A-Za-z][A-Za-z0-9+.\-]{1,31}:[^<>\x00-\x20]*)>", RegexOptions.CultureInvariant)]
    private static partial Regex AutoLink();

    /// <summary>清單的項目標記。</summary>
    private sealed record ListMarker(int Indent, int ContentIndent, char Bullet, char Delimiter, int Number, string Rest)
    {
        public bool IsOrdered => Delimiter != '\0';

        public bool SameListAs(ListMarker other) => IsOrdered == other.IsOrdered && (IsOrdered ? Delimiter == other.Delimiter : Bullet == other.Bullet);
    }

    private sealed class Parser(Regex? citationPattern)
    {
        public List<MarkdownBlock> Blocks(IReadOnlyList<string> lines, int depth)
        {
            var blocks = new List<MarkdownBlock>();
            var paragraph = new List<string>();
            int index = 0;
            while (index < lines.Count)
            {
                string line = lines[index];
                if (string.IsNullOrWhiteSpace(line))
                {
                    Flush(blocks, paragraph, depth);
                    index++;
                    continue;
                }

                if (FenceLine().Match(line) is { Success: true } fence && !(fence.Groups[2].Value[0] == '`' && fence.Groups[3].Value.Contains('`', StringComparison.Ordinal)))
                {
                    Flush(blocks, paragraph, depth);
                    index = CodeBlock(lines, index, fence, blocks);
                    continue;
                }

                if (HeadingLine().Match(line) is { Success: true } heading)
                {
                    Flush(blocks, paragraph, depth);
                    blocks.Add(new MarkdownHeading(heading.Groups[1].Length, Inlines(heading.Groups[2].Value, depth)));
                    index++;
                    continue;
                }

                if (RuleLine().IsMatch(line))
                {
                    Flush(blocks, paragraph, depth);
                    blocks.Add(new MarkdownRule());
                    index++;
                    continue;
                }

                if (depth < MaxDepth && QuoteLine().IsMatch(line))
                {
                    Flush(blocks, paragraph, depth);
                    var quoted = new List<string>();
                    while (index < lines.Count && QuoteLine().Match(lines[index]) is { Success: true } quote)
                    {
                        quoted.Add(quote.Groups[1].Value);
                        index++;
                    }

                    blocks.Add(new MarkdownQuote(Blocks(quoted, depth + 1)));
                    continue;
                }

                // 段落中以數字開頭的行（例如「2023. 之後」）不是清單：接在段落之後的有編號清單只能從 1 開始，空的項目也不能接在段落之後
                if (depth < MaxDepth && Marker(line) is { } marker
                    && (paragraph.Count == 0 || (marker.Rest.Length > 0 && (!marker.IsOrdered || marker.Number == 1))))
                {
                    Flush(blocks, paragraph, depth);
                    index = List(lines, index, marker, blocks, depth);
                    continue;
                }

                paragraph.Add(line);
                index++;
            }

            Flush(blocks, paragraph, depth);
            return blocks;
        }

        private static int CodeBlock(IReadOnlyList<string> lines, int start, Match fence, List<MarkdownBlock> blocks)
        {
            int indent = fence.Groups[1].Length;
            string marker = fence.Groups[2].Value;
            var code = new List<string>();
            int index = start + 1;
            while (index < lines.Count)
            {
                string line = lines[index];
                string trimmed = line.TrimStart(' ');
                if (line.Length - trimmed.Length <= 3
                    && trimmed.StartsWith(marker, StringComparison.Ordinal)
                    && trimmed.TrimEnd(' ', '\t').All(c => c == marker[0]))
                {
                    index++;
                    break;
                }

                // 開頭的縮排與圍欄相同時去掉
                int remove = 0;
                while (remove < indent && remove < line.Length && line[remove] == ' ')
                {
                    remove++;
                }

                code.Add(line[remove..]);
                index++;
            }

            blocks.Add(new MarkdownCodeBlock(string.Join('\n', code)));
            return index;
        }

        private int List(IReadOnlyList<string> lines, int start, ListMarker first, List<MarkdownBlock> blocks, int depth)
        {
            var items = new List<MarkdownListItem>();
            ListMarker current = first;
            var content = new List<string> { current.Rest };
            int index = start + 1;
            while (index < lines.Count)
            {
                string line = lines[index];
                if (string.IsNullOrWhiteSpace(line))
                {
                    // 空行之後仍屬於清單：下一個非空行縮排到項目的內容，或是同一種清單的下一個項目
                    int next = index + 1;
                    while (next < lines.Count && string.IsNullOrWhiteSpace(lines[next]))
                    {
                        next++;
                    }

                    if (next < lines.Count && (Indent(lines[next]) >= current.ContentIndent || Marker(lines[next]) is { } after && after.SameListAs(first) && after.Indent < current.ContentIndent))
                    {
                        content.Add(string.Empty);
                        index++;
                        continue;
                    }

                    break;
                }

                if (Indent(line) >= current.ContentIndent)
                {
                    content.Add(line[Math.Min(current.ContentIndent, line.Length)..]);
                    index++;
                    continue;
                }

                if (Marker(line) is { } marker)
                {
                    if (!marker.SameListAs(first))
                    {
                        break;
                    }

                    items.Add(new MarkdownListItem(Blocks(content, depth + 1)));
                    current = marker;
                    content = [current.Rest];
                    index++;
                    continue;
                }

                // 接在段落之後、沒有縮排的行仍是同一個段落
                if (content.Count > 0 && !string.IsNullOrWhiteSpace(content[^1]) && IsParagraphContinuation(line))
                {
                    content.Add(line.TrimStart());
                    index++;
                    continue;
                }

                break;
            }

            items.Add(new MarkdownListItem(Blocks(content, depth + 1)));
            blocks.Add(new MarkdownList(first.IsOrdered, first.IsOrdered ? first.Number : 1, items));
            return index;
        }

        private static bool IsParagraphContinuation(string line) =>
            !HeadingLine().IsMatch(line) && !RuleLine().IsMatch(line) && !QuoteLine().IsMatch(line) && !FenceLine().IsMatch(line);

        private static ListMarker? Marker(string line)
        {
            Match match = ListLine().Match(line);
            if (!match.Success)
            {
                return null;
            }

            int indent = match.Groups[1].Length;
            bool ordered = match.Groups[3].Success;
            int markerLength = ordered ? match.Groups[3].Length + 1 : 1;
            string spaces = match.Groups[5].Value;
            string rest = match.Groups[6].Value;

            // 標記之後沒有空白就不是項目（例如「-1」「1.5」）；空白超過四個時只算一個，其餘是內容的縮排
            if (!match.Groups[5].Success && match.Groups[6].Success)
            {
                return null;
            }

            int gap = spaces.Length is 0 or > 4 ? 1 : spaces.Length;
            if (spaces.Length > 4)
            {
                rest = spaces[1..] + rest;
            }

            int number = ordered ? int.Parse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture) : 1;
            return new ListMarker(
                indent,
                indent + markerLength + gap,
                ordered ? '\0' : match.Groups[2].Value[0],
                ordered ? match.Groups[4].Value[0] : '\0',
                number,
                rest);
        }

        private static int Indent(string line)
        {
            int count = 0;
            foreach (char c in line)
            {
                if (c == ' ')
                {
                    count++;
                }
                else if (c == '\t')
                {
                    count += 4 - (count % 4);
                }
                else
                {
                    break;
                }
            }

            return count;
        }

        private void Flush(List<MarkdownBlock> blocks, List<string> paragraph, int depth)
        {
            if (paragraph.Count == 0)
            {
                return;
            }

            // 每一行去掉開頭與結尾的空白；行與行之間是換行
            string text = string.Join('\n', paragraph.Select(line => line.Trim()));
            paragraph.Clear();
            blocks.Add(new MarkdownParagraph(Inlines(text, depth)));
        }

        private List<MarkdownInline> Inlines(string text, int depth) => new InlineParser(this, text, depth, allowLinks: true).Parse();

        /// <summary>文字依引用的樣式切開。</summary>
        public void AppendText(List<MarkdownInline> inlines, string text)
        {
            if (text.Length == 0)
            {
                return;
            }

            if (citationPattern is null)
            {
                inlines.Add(new MarkdownTextRun(text));
                return;
            }

            int position = 0;
            foreach (Match match in citationPattern.Matches(text))
            {
                if (match.Length == 0)
                {
                    continue;
                }

                if (match.Index > position)
                {
                    inlines.Add(new MarkdownTextRun(text[position..match.Index]));
                }

                Group tokens = match.Groups["token"];
                if (tokens.Success)
                {
                    foreach (Capture capture in tokens.Captures)
                    {
                        inlines.Add(new MarkdownCitationRun(capture.Value));
                    }
                }
                else
                {
                    inlines.Add(new MarkdownCitationRun(match.Value));
                }

                position = match.Index + match.Length;
            }

            if (position < text.Length)
            {
                inlines.Add(new MarkdownTextRun(text[position..]));
            }
        }
    }

    private sealed class InlineParser(Parser owner, string text, int depth, bool allowLinks)
    {
        private readonly List<MarkdownInline> _inlines = [];
        private readonly StringBuilder _buffer = new();

        public List<MarkdownInline> Parse()
        {
            int index = 0;
            while (index < text.Length)
            {
                char c = text[index];
                switch (c)
                {
                    case '\\' when index + 1 < text.Length && text[index + 1] == '\n':
                        Break();
                        index += 2;
                        continue;
                    case '\\' when index + 1 < text.Length && IsAsciiPunctuation(text[index + 1]):
                        _buffer.Append(text[index + 1]);
                        index += 2;
                        continue;
                    case '\n':
                        Break();
                        index++;
                        continue;
                    case '`':
                        index = CodeSpan(index);
                        continue;
                    case '!' when index + 1 < text.Length && text[index + 1] == '[' && TryLink(index + 1, out string label, out _, out int afterImage):
                        Flush();
                        _inlines.Add(new MarkdownImage(PlainText(new InlineParser(owner, label, depth + 1, allowLinks: false).Parse()).Trim()));
                        index = afterImage;
                        continue;
                    case '[' when allowLinks && depth < MaxDepth && TryLink(index, out string linkText, out string address, out int afterLink):
                        Flush();
                        _inlines.Add(new MarkdownLink(new InlineParser(owner, linkText, depth + 1, allowLinks: false).Parse(), address));
                        index = afterLink;
                        continue;
                    case '<' when AutoLink().Match(text, index, text.Length - index) is { Success: true } auto && auto.Index == index:
                        Flush();
                        string uri = auto.Groups[1].Value;
                        _inlines.Add(new MarkdownLink([new MarkdownTextRun(uri)], uri));
                        index += auto.Length;
                        continue;
                    case '*' or '_' when depth < MaxDepth:
                        index = Emphasis(index);
                        continue;
                    default:
                        _buffer.Append(c);
                        index++;
                        continue;
                }
            }

            Flush();
            return _inlines;
        }

        private void Flush()
        {
            owner.AppendText(_inlines, _buffer.ToString());
            _buffer.Clear();
        }

        private void Break()
        {
            Flush();
            _inlines.Add(MarkdownLineBreak.Instance);
        }

        private int CodeSpan(int start)
        {
            int length = Run(start, '`');
            int search = start + length;
            while (search < text.Length)
            {
                int found = text.IndexOf('`', search);
                if (found < 0)
                {
                    break;
                }

                int closing = Run(found, '`');
                if (closing == length)
                {
                    string code = text[(start + length)..found].Replace('\n', ' ');
                    if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0)
                    {
                        code = code[1..^1];
                    }

                    Flush();
                    _inlines.Add(new MarkdownCode(code));
                    return found + closing;
                }

                search = found + closing;
            }

            _buffer.Append(text, start, length);
            return start + length;
        }

        private int Emphasis(int start)
        {
            char marker = text[start];
            int length = Run(start, marker);
            int use = Math.Min(length, 3);
            bool leftFlanking = start + length < text.Length && !char.IsWhiteSpace(text[start + length]);

            // 底線在字的中間不是強調（例如 snake_case）
            bool canOpen = leftFlanking && (marker == '*' || start == 0 || !char.IsLetterOrDigit(text[start - 1]));
            if (canOpen)
            {
                for (int size = use; size >= 1; size--)
                {
                    int close = FindCloser(start + length, marker, size);
                    if (close < 0)
                    {
                        continue;
                    }

                    // 多出來的標記是文字
                    _buffer.Append(marker, length - size);
                    string inner = text[(start + length)..close];
                    Flush();
                    List<MarkdownInline> content = new InlineParser(owner, inner, depth + 1, allowLinks).Parse();
                    _inlines.Add(size switch
                    {
                        1 => new MarkdownEmphasis(content),
                        2 => new MarkdownStrong(content),
                        _ => new MarkdownStrong([new MarkdownEmphasis(content)]),
                    });
                    return close + size;
                }
            }

            _buffer.Append(marker, length);
            return start + length;
        }

        /// <summary>找結束的標記：恰好 <paramref name="size"/> 個、前一個字不是空白（底線另外要求之後不是字母或數字）。</summary>
        private int FindCloser(int from, char marker, int size)
        {
            int index = from;
            while (index < text.Length)
            {
                char c = text[index];
                if (c == '\\')
                {
                    index += 2;
                    continue;
                }

                if (c == '`')
                {
                    // 程式碼中的標記不算
                    int length = Run(index, '`');
                    int end = text.IndexOf(new string('`', length), index + length, StringComparison.Ordinal);
                    index = end < 0 ? index + length : end + length;
                    continue;
                }

                if (c != marker)
                {
                    index++;
                    continue;
                }

                int run = Run(index, marker);
                bool rightFlanking = index > from && !char.IsWhiteSpace(text[index - 1]);
                bool canClose = rightFlanking && (marker == '*' || index + run >= text.Length || !char.IsLetterOrDigit(text[index + run]));
                if (canClose && run == size)
                {
                    return index;
                }

                index += run;
            }

            return -1;
        }

        private int Run(int start, char c)
        {
            int end = start;
            while (end < text.Length && text[end] == c)
            {
                end++;
            }

            return end - start;
        }

        /// <summary>
        /// 在 <paramref name="start"/>（左方括號）讀取 <c>[文字](網址 "標題")</c>：方括號可以成對巢狀，網址可以寫在角括號中，
        /// 括號可以成對出現在網址中。不是這個形式時傳回 <see langword="false"/>。
        /// </summary>
        private bool TryLink(int start, out string label, out string address, out int end)
        {
            label = string.Empty;
            address = string.Empty;
            end = start;
            int nesting = 0;
            int close = -1;
            for (int index = start; index < text.Length; index++)
            {
                char c = text[index];
                if (c == '\\')
                {
                    index++;
                    continue;
                }

                if (c == '[')
                {
                    nesting++;
                }
                else if (c == ']' && --nesting == 0)
                {
                    close = index;
                    break;
                }
            }

            if (close < 0 || close + 1 >= text.Length || text[close + 1] != '(')
            {
                return false;
            }

            int position = close + 2;
            position = SkipSpaces(position);
            var destination = new StringBuilder();
            if (position < text.Length && text[position] == '<')
            {
                int closeAngle = text.IndexOf('>', position + 1);
                if (closeAngle < 0 || text.AsSpan(position + 1, closeAngle - position - 1).Contains('\n'))
                {
                    return false;
                }

                destination.Append(text, position + 1, closeAngle - position - 1);
                position = closeAngle + 1;
            }
            else
            {
                int parentheses = 0;
                while (position < text.Length)
                {
                    char c = text[position];
                    if (c == '\\' && position + 1 < text.Length)
                    {
                        destination.Append(text[position + 1]);
                        position += 2;
                        continue;
                    }

                    if (char.IsWhiteSpace(c) || (c == ')' && parentheses == 0))
                    {
                        break;
                    }

                    parentheses += c == '(' ? 1 : c == ')' ? -1 : 0;
                    destination.Append(c);
                    position++;
                }
            }

            position = SkipSpaces(position);
            if (position < text.Length && text[position] is '"' or '\'' or '(')
            {
                char closing = text[position] == '(' ? ')' : text[position];
                int titleEnd = text.IndexOf(closing, position + 1);
                if (titleEnd < 0)
                {
                    return false;
                }

                position = SkipSpaces(titleEnd + 1);
            }

            if (position >= text.Length || text[position] != ')')
            {
                return false;
            }

            label = text[(start + 1)..close];
            address = destination.ToString();
            end = position + 1;
            return true;
        }

        private int SkipSpaces(int position)
        {
            while (position < text.Length && text[position] is ' ' or '\t' or '\n')
            {
                position++;
            }

            return position;
        }

        private static bool IsAsciiPunctuation(char c) => c is (>= '!' and <= '/') or (>= ':' and <= '@') or (>= '[' and <= '`') or (>= '{' and <= '~');
    }
}
