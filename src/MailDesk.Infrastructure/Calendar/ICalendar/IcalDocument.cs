using System.Text;

namespace MailDesk.Infrastructure.Calendar.ICalendar;

/// <summary>
/// 行事曆原文的逐行模型：只改動需要的屬性行與元件區塊，其他行寫出時與原文逐字相同（包括原來的摺行方式）。
/// </summary>
/// <remarks>
/// 以 CR、LF 或 CRLF 分行，與 Ical.Net 讀取原文的方式相同；其他的分行字元（例如 U+2028）可能出現在屬性值中，不能當作行的結尾。
/// 以空白或定位字元開頭的實體行是前一行的續行。<c>BEGIN</c> 與 <c>END</c> 建立元件的巢狀結構；
/// 結構錯誤（<c>BEGIN</c> 與 <c>END</c> 不成對、名稱不符、最上層不是單一的 <c>VCALENDAR</c>、最上層有空白行以外的內容）時無法以這種方式修改。
/// 寫出時一律以 CRLF 分行，結尾有 CRLF。
/// </remarks>
internal sealed class IcalDocument
{
    private readonly List<IcalNode> _nodes;

    private IcalDocument(List<IcalNode> nodes, IcalBlock root)
    {
        _nodes = nodes;
        Root = root;
    }

    /// <summary>最上層的 <c>VCALENDAR</c>。</summary>
    public IcalBlock Root { get; }

    /// <summary>解析原文；結構錯誤時為 <see langword="null"/>。</summary>
    public static IcalDocument? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<IcalNode> top = [];
        Stack<IcalBlock> open = [];
        foreach (IcalLine? line in Logical(text))
        {
            if (line is null)
            {
                return null;
            }

            List<IcalNode> parent = open.TryPeek(out IcalBlock? current) ? current.Items : top;
            if (line.Is("BEGIN"))
            {
                if (line.Value?.Trim() is not { Length: > 0 } name)
                {
                    return null;
                }

                var block = new IcalBlock(name, line);
                parent.Add(block);
                open.Push(block);
            }
            else if (line.Is("END"))
            {
                if (current is null || !string.Equals(line.Value?.Trim(), current.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                current.End = line;
                open.Pop();
            }
            else if (current is null && !string.IsNullOrWhiteSpace(line.Text))
            {
                return null;
            }
            else
            {
                parent.Add(line);
            }
        }

        List<IcalBlock> blocks = [.. top.OfType<IcalBlock>()];
        return open.Count == 0 && blocks is [{ } root] && root.Is("VCALENDAR") ? new IcalDocument(top, root) : null;
    }

    /// <summary>整份原文：CRLF 分行，結尾有 CRLF。</summary>
    public string ToText()
    {
        var output = new StringBuilder();
        foreach (IcalNode node in _nodes)
        {
            node.WriteTo(output);
        }

        return output.ToString();
    }

    /// <summary>接回摺行之後的每一個邏輯行；續行出現在第一行之前（結構錯誤）時傳回 <see langword="null"/> 並結束。</summary>
    private static IEnumerable<IcalLine?> Logical(string text)
    {
        List<string>? current = null;
        foreach (string physical in Physical(text))
        {
            if (physical.Length > 0 && physical[0] is ' ' or '\t')
            {
                if (current is null)
                {
                    yield return null;
                    yield break;
                }

                current.Add(physical);
                continue;
            }

            if (current is not null)
            {
                yield return IcalLine.FromPhysical(current);
            }

            current = [physical];
        }

        if (current is not null)
        {
            yield return IcalLine.FromPhysical(current);
        }
    }

    private static IEnumerable<string> Physical(string text)
    {
        int start = 0;
        while (start < text.Length)
        {
            int end = text.AsSpan(start).IndexOfAny('\r', '\n');
            if (end < 0)
            {
                yield return text[start..];
                yield break;
            }

            end += start;
            yield return text[start..end];
            start = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
        }
    }
}

/// <summary>原文中的一個節點：一個邏輯行，或一個元件區塊。</summary>
internal abstract class IcalNode
{
    /// <summary>以 CRLF 分行寫出這個節點的每一個實體行。</summary>
    public abstract void WriteTo(StringBuilder output);
}

/// <summary>
/// 一個邏輯行：原文中的實體行（未改動時原樣寫出）與接回摺行之後的文字。不可變；修改時以 <see cref="WithText"/> 產生新的一行。
/// </summary>
/// <remarks>
/// 屬性名稱與參數名稱不分大小寫。參數的值可以用雙引號括住 <c>:</c>、<c>;</c>、<c>,</c>，所以分隔參數與值時略過引號中的字元。
/// </remarks>
internal sealed class IcalLine : IcalNode
{
    /// <summary>重新產生的行每一個實體行的位元組上限（UTF-8，不含行尾）。</summary>
    private const int FoldLimit = 75;

    private readonly IReadOnlyList<string> _physical;

    private IcalLine(IReadOnlyList<string> physical, string text)
    {
        _physical = physical;
        Text = text;
        Segments = Split(text, out string? value);
        Value = value;
        Name = Segments[0].Trim();
    }

    /// <summary>接回摺行之後的文字。</summary>
    public string Text { get; }

    /// <summary>屬性名稱（去掉前後空白）。</summary>
    public string Name { get; }

    /// <summary>屬性的值：第一個不在引號中的冒號之後的文字；沒有冒號時為 <see langword="null"/>。</summary>
    public string? Value { get; }

    /// <summary>冒號之前以不在引號中的分號分隔的各段：第一段是屬性名稱，其他是原樣的參數（例如 <c>CN="Doe, Jane"</c>）。</summary>
    public IReadOnlyList<string> Segments { get; }

    /// <summary>原文中的實體行接成一個邏輯行：續行去掉開頭的一個空白或定位字元。</summary>
    public static IcalLine FromPhysical(IReadOnlyList<string> physical)
    {
        ArgumentNullException.ThrowIfNull(physical);
        var text = new StringBuilder(physical[0]);
        foreach (string continuation in physical.Skip(1))
        {
            text.Append(continuation, 1, continuation.Length - 1);
        }

        return new IcalLine(physical, text.ToString());
    }

    /// <summary>以參數與值組成一行並摺行。</summary>
    public static IcalLine Compose(IEnumerable<string> segments, string value) =>
        FromText(string.Join(';', segments) + ":" + value);

    /// <summary>
    /// 參數名稱（等號之前的文字，去掉前後空白）。
    /// </summary>
    public static string ParameterName(string segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        int equals = segment.IndexOf('=', StringComparison.Ordinal);
        return (equals < 0 ? segment : segment[..equals]).Trim();
    }

    /// <summary>參數的值（等號之後的文字），去掉括住它的雙引號；沒有等號時是空字串。</summary>
    public static string ParameterValue(string segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        int equals = segment.IndexOf('=', StringComparison.Ordinal);
        string value = equals < 0 ? string.Empty : segment[(equals + 1)..].Trim();
        return value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
    }

    /// <summary>參數值需要引號時（含有 <c>:</c>、<c>;</c>、<c>,</c>）加上引號。</summary>
    public static string QuotedIfNeeded(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.AsSpan().IndexOfAny(':', ';', ',') >= 0 ? "\"" + value + "\"" : value;
    }

    /// <summary>這一行的屬性名稱是 <paramref name="name"/>（不分大小寫）。</summary>
    public bool Is(string name) => string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>名稱是 <paramref name="name"/>（不分大小寫）的參數的值，依出現的順序，去掉括住的引號。</summary>
    public IEnumerable<string> ParameterValues(string name) =>
        Segments.Skip(1).Where(segment => string.Equals(ParameterName(segment), name, StringComparison.OrdinalIgnoreCase)).Select(ParameterValue);

    /// <summary>
    /// 文字改成 <paramref name="text"/> 的一行；文字相同時就是這一行（保留原來的摺行，讓沒有實際改變的編輯不產生差異）。
    /// </summary>
    public IcalLine WithText(string text) => text == Text ? this : FromText(text);

    public override void WriteTo(StringBuilder output)
    {
        ArgumentNullException.ThrowIfNull(output);
        foreach (string physical in _physical)
        {
            output.Append(physical).Append("\r\n");
        }
    }

    /// <summary>
    /// 重新產生的一行：每一個實體行最多 75 個位元組（以 UTF-8 計算），續行以一個空白開頭（空白也算在內）。
    /// 不切開多位元組的字元，也不切開代理字組。
    /// </summary>
    private static IcalLine FromText(string text)
    {
        List<string> physical = [];
        var current = new StringBuilder();
        int bytes = 0;
        int index = 0;
        while (index < text.Length)
        {
            int length = char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]) ? 2 : 1;
            int size = length == 2 ? 4 : text[index] switch
            {
                < '\u0080' => 1,
                < 'ࠀ' => 2,
                _ => 3,
            };
            if (bytes + size > FoldLimit)
            {
                physical.Add(current.ToString());
                current.Clear().Append(' ');
                bytes = 1;
            }

            current.Append(text, index, length);
            bytes += size;
            index += length;
        }

        physical.Add(current.ToString());
        return new IcalLine(physical, text);
    }

    private static List<string> Split(string text, out string? value)
    {
        List<string> segments = [];
        bool quoted = false;
        int start = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && character is ';' or ':')
            {
                segments.Add(text[start..index]);
                start = index + 1;
                if (character == ':')
                {
                    value = text[start..];
                    return segments;
                }
            }
        }

        segments.Add(text[start..]);
        value = null;
        return segments;
    }
}

/// <summary>一個元件區塊：<c>BEGIN</c> 行、依原文順序的屬性行與子元件、<c>END</c> 行。</summary>
internal sealed class IcalBlock : IcalNode
{
    public IcalBlock(string name, IcalLine begin)
    {
        Name = name;
        Begin = begin;
    }

    /// <summary>元件名稱（<c>BEGIN</c> 的值）。</summary>
    public string Name { get; }

    public IcalLine Begin { get; }

    /// <summary>結束的行；解析完成後一定有值。</summary>
    public IcalLine? End { get; set; }

    /// <summary>依原文順序的屬性行與子元件。</summary>
    public List<IcalNode> Items { get; } = [];

    /// <summary>元件本身的屬性行（不含子元件的）。</summary>
    public IEnumerable<IcalLine> Lines => Items.OfType<IcalLine>();

    /// <summary>元件本身的子元件。</summary>
    public IEnumerable<IcalBlock> Blocks => Items.OfType<IcalBlock>();

    /// <summary>這個元件與所有子元件的屬性行。</summary>
    public IEnumerable<IcalLine> AllLines => Items.SelectMany(item => item is IcalBlock block ? block.AllLines : [(IcalLine)item]);

    /// <summary>元件名稱是 <paramref name="name"/>（不分大小寫）。</summary>
    public bool Is(string name) => string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>以 <paramref name="map"/> 改寫這個元件與所有子元件的每一個屬性行。</summary>
    public void Rewrite(Func<IcalLine, IcalLine> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        for (int index = 0; index < Items.Count; index++)
        {
            if (Items[index] is IcalBlock block)
            {
                block.Rewrite(map);
            }
            else
            {
                Items[index] = map((IcalLine)Items[index]);
            }
        }
    }

    /// <summary>深層的複本（行不可變，所以共用）。</summary>
    public IcalBlock Copy()
    {
        var copy = new IcalBlock(Name, Begin) { End = End };
        copy.Items.AddRange(Items.Select(item => item is IcalBlock block ? block.Copy() : item));
        return copy;
    }

    public override void WriteTo(StringBuilder output)
    {
        Begin.WriteTo(output);
        foreach (IcalNode item in Items)
        {
            item.WriteTo(output);
        }

        End?.WriteTo(output);
    }
}
