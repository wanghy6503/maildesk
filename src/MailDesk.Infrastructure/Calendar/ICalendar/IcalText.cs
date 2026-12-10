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
        if (IcalCalendar.Load(SingleValuedDates(text)) is not { } calendar)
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
    /// 去掉 Ical.Net 為原文中沒有 <c>UID</c> 的事件填入的亂數 <c>UID</c>，給不要求每個元件都對得上的讀法（郵件中的邀請）使用：
    /// 程式庫把同名的元件放在一起（事件、待辦交錯時順序與原文不同），但事件之間維持原文的順序，所以原文中第 n 個事件就是載入的第 n 個事件。
    /// 事件的數量對不上（不應該發生）時不改變。
    /// </summary>
    public static void RemoveInventedEventUids(IcalCalendar calendar, string text)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(text);
        List<ComponentFacts> events = [.. Scan(text).Where(component => component.Name.Equals("VEVENT", StringComparison.OrdinalIgnoreCase))];
        List<CalendarEvent> loaded = [.. calendar.Events];
        if (events.Count != loaded.Count)
        {
            return;
        }

        for (int index = 0; index < loaded.Count; index++)
        {
            if (!events[index].HasUid)
            {
                loaded[index].Properties.Remove("UID");
            }
        }
    }

    /// <summary>
    /// 給 Ical.Net 載入的文字：多值的 <c>EXDATE</c> 與 <c>RDATE</c> 行（任何元件中，包括時區的觀測）拆成每行一個值，其他行照原樣；
    /// 沒有需要拆的行時就是原文。只用於判斷與解析，逐行的編輯寫出的內容仍取自原文。
    /// </summary>
    /// <remarks>
    /// Ical.Net 載入一行時把每個值與同一行已讀到的值逐一比對是否重複，時間是值的數量的平方；原文來自伺服器與郵件，
    /// 一行數千個值就要數秒、接近大小上限時要數分鐘。同名的屬性可以重複出現，拆開之後意義不變。
    /// 名稱與參數照原樣（參數在第一個不在引號中的冒號之前，引號中的逗號與冒號不會被當作分隔）；值以逗號分開，每一段照原樣
    /// （不去掉空白）：日期與期間的值中沒有引號與逗號。程式庫對空的值的處理是：整行都是空的值可以讀取（沒有值），
    /// 空的值與其他值在同一行時無法讀取；拆開時保留這兩種結果。
    /// 拆開的行換行統一為 CRLF、不再摺行。
    /// </remarks>
    public static string SingleValuedDates(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var output = new StringBuilder(text.Length + 64);
        bool split = false;
        List<string> physical = [];
        foreach (string line in Lines(text))
        {
            if (line.Length > 0 && line[0] is ' ' or '\t' && physical.Count > 0)
            {
                physical.Add(line);
                continue;
            }

            split |= Write(physical, output);
            physical.Clear();
            physical.Add(line);
        }

        split |= Write(physical, output);
        return split ? output.ToString() : text;
    }

    /// <summary>寫出一個邏輯行（<paramref name="physical"/> 是它的實體行）；拆成多行時傳回 <see langword="true"/>。</summary>
    private static bool Write(List<string> physical, StringBuilder output)
    {
        if (physical.Count == 0)
        {
            return false;
        }

        string logical = physical.Count == 1 ? physical[0] : physical[0] + string.Concat(physical.Skip(1).Select(line => line[1..]));
        int end = logical.IndexOfAny([';', ':']);
        ReadOnlySpan<char> name = end < 0 ? [] : logical.AsSpan(0, end).Trim();
        int colon = (name.Equals("EXDATE", StringComparison.OrdinalIgnoreCase) || name.Equals("RDATE", StringComparison.OrdinalIgnoreCase)) ? ValueStart(logical) : -1;
        string[]? values = colon < 0 ? null : logical[(colon + 1)..].Split(',');
        if (values is { Length: > 1 } && values.Any(value => value.Length == 0) && values.FirstOrDefault(value => value.Length > 0) is { } first)
        {
            // 同一行有空的值也有其他值時程式庫無法讀取（整份原文無法解讀）：只留下一個同樣形狀的短行，結果相同而不必先讀完整行
            output.Append(logical, 0, colon + 1).Append(first).Append(",\r\n");
            return true;
        }

        if (values is not { Length: > 1 } || values.All(value => value.Length == 0))
        {
            foreach (string line in physical)
            {
                output.Append(line).Append("\r\n");
            }

            return false;
        }

        foreach (string value in values)
        {
            output.Append(logical, 0, colon + 1).Append(value).Append("\r\n");
        }

        return true;
    }

    /// <summary>第一個不在引號中的冒號的位置（參數的值可以用引號括住冒號）；沒有時為 -1。</summary>
    private static int ValueStart(string line)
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
                return index;
            }
        }

        return -1;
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
