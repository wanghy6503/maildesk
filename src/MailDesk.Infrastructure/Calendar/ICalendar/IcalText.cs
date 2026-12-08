using System.Text;
using Ical.Net;
using Ical.Net.CalendarComponents;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Calendar.ICalendar;

/// <summary>
/// 把行事曆資源的原文載入為 Ical.Net 的物件，並去掉 Ical.Net 自動補上的 <c>UID</c> 與 <c>DTSTAMP</c>。
/// </summary>
/// <remarks>
/// Ical.Net 為沒有這兩個屬性的元件填入亂數的 <c>UID</c> 與現在的時間：沒有 <c>UID</c> 的事件會變成一組不存在的事件，
/// 沒有時間戳記的元件會看起來最新，寫回時也會多出原文沒有的內容。所以先從原文找出每個最上層的元件是否真的有這兩個屬性，
/// 沒有的就從載入的物件中去掉。原文與載入的元件對不上（不應該發生）時視為無法解讀。
/// </remarks>
internal static class IcalText
{
    /// <summary>
    /// 載入原文；無法解讀時為 <see langword="null"/>。Ical.Net 對格式錯誤的輸入擲出的例外由呼叫端以
    /// <see cref="Invites.CalendarInviteParser.IsParseFailure"/> 分類。
    /// </summary>
    public static IcalCalendar? Load(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<ComponentFacts> facts = Scan(text);
        if (IcalCalendar.Load(text) is not { } calendar)
        {
            return null;
        }

        List<ICalendarObject> components = [.. calendar.Children];
        if (components.Count != facts.Count)
        {
            return null;
        }

        for (int index = 0; index < components.Count; index++)
        {
            if (!string.Equals(components[index].Name, facts[index].Name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (components[index] is UniqueComponent unique)
            {
                if (!facts[index].HasUid)
                {
                    unique.Properties.Remove("UID");
                }

                if (!facts[index].HasStamp)
                {
                    unique.Properties.Remove("DTSTAMP");
                }
            }
        }

        return calendar;
    }

    /// <summary>
    /// 原文中 <c>VCALENDAR</c> 底下每個元件的名稱，以及它本身（不含子元件）是否有 <c>UID</c> 與 <c>DTSTAMP</c>，依原文的順序。
    /// 屬性名稱在一行的開頭（不分大小寫）；摺行的續行以空白開頭，不會被誤認。
    /// </summary>
    private static List<ComponentFacts> Scan(string text)
    {
        List<ComponentFacts> facts = [];
        int depth = 0;
        foreach (string line in Lines(text))
        {
            if (line.Length == 0 || line[0] is ' ' or '\t')
            {
                continue;
            }

            int end = line.IndexOfAny(';', ':');
            if (end < 0)
            {
                continue;
            }

            ReadOnlySpan<char> name = line.AsSpan(0, end).Trim();
            if (name.Equals("BEGIN", StringComparison.OrdinalIgnoreCase))
            {
                depth++;
                if (depth == 2)
                {
                    int colon = line.IndexOf(':');
                    facts.Add(new ComponentFacts(colon < 0 ? string.Empty : line[(colon + 1)..].Trim()));
                }
            }
            else if (name.Equals("END", StringComparison.OrdinalIgnoreCase))
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 2 && facts.Count > 0)
            {
                facts[^1].HasUid |= name.Equals("UID", StringComparison.OrdinalIgnoreCase);
                facts[^1].HasStamp |= name.Equals("DTSTAMP", StringComparison.OrdinalIgnoreCase);
            }
        }

        return facts;
    }

    /// <summary>
    /// 原文中所有的主辦人與與會者（任何元件中的 <c>ORGANIZER</c> 與 <c>ATTENDEE</c>）的位址都是 <c>mailto:</c>。Ical.Net 只能照原樣寫出這種位址：
    /// 其他的（<c>urn:uuid:</c>、主體的路徑、<c>http:</c>）在載入時被清空，或被加上 <c>mailto:</c> 而改變了意義。
    /// </summary>
    public static bool HasOnlyMailAddresses(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (string line in Unfolded(text))
        {
            int end = line.IndexOfAny([';', ':']);
            if (end < 0)
            {
                continue;
            }

            ReadOnlySpan<char> name = line.AsSpan(0, end).Trim();
            if ((name.Equals("ATTENDEE", StringComparison.OrdinalIgnoreCase) || name.Equals("ORGANIZER", StringComparison.OrdinalIgnoreCase))
                && !ValueOf(line).TrimStart().StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>摺行接回之後的每一行：以空白或定位字元開頭的續行接在前一行之後（去掉那個字元）。</summary>
    private static IEnumerable<string> Unfolded(string text)
    {
        StringBuilder? current = null;
        foreach (string line in Lines(text))
        {
            if (line.Length > 0 && line[0] is ' ' or '\t')
            {
                current?.Append(line, 1, line.Length - 1);
                continue;
            }

            if (current is not null)
            {
                yield return current.ToString();
            }

            current = new StringBuilder(line);
        }

        if (current is not null)
        {
            yield return current.ToString();
        }
    }

    /// <summary>一行的值：第一個不在引號中的冒號之後的文字（參數的值可以用引號括住冒號）。</summary>
    private static string ValueOf(string line)
    {
        bool quoted = false;
        for (int index = 0; index < line.Length; index++)
        {
            if (line[index] == '"')
            {
                quoted = !quoted;
            }
            else if (line[index] == ':' && !quoted)
            {
                return line[(index + 1)..];
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// 以 CR、LF 或 CRLF 分行，與 Ical.Net 讀取原文的方式相同；其他的分行字元（例如 U+2028）可能出現在屬性值中，不能當作行的結尾。
    /// </summary>
    private static IEnumerable<string> Lines(string text)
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

    private sealed class ComponentFacts(string name)
    {
        public string Name { get; } = name;

        public bool HasUid { get; set; }

        public bool HasStamp { get; set; }
    }
}
