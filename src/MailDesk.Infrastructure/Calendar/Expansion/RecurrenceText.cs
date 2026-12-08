using System.Text;

namespace MailDesk.Infrastructure.Calendar.Expansion;

/// <summary>
/// 展開之前把原文整理成兩份：給解析的一份（去掉事件的重複規則與日期清單），以及只含展開需要的內容的一份
/// （所有的時區，與每個系列的 <c>UID</c>、開始、結束、長度、規則與日期清單）。
/// </summary>
/// <remarks>
/// 原文是不可信的輸入，而 Ical.Net 載入時把同一行的每個日期與已讀到的逐一比對是否重複（數量的平方），檔內時區的日期清單也一樣，
/// 所以一份接近上限的原文可以讓載入花上數分鐘。這裡把多值的行拆成單值的行（同名的屬性可以重複，意義不變），並限制數量：
/// 系列的日期清單與規則超過上限時不採用多出的部分，展開標示為只有一部分；時區只保留時區層會採用的觀測與日期（前 100 個觀測、
/// 每個觀測前 1,000 個日期與第一個規則），結果與採用整份相同。解析只需要事件的欄位，用不到規則與日期清單，給它的那一份直接去掉，
/// 例外（有 <c>RECURRENCE-ID</c> 的事件）的展開也只需要解析的結果，不放進第二份。
/// <para>
/// 行以 CR、LF 或 CRLF 分開（與 Ical.Net 相同，值中的其他分行字元不算）；以空白或定位字元開頭的是前一行的續行。
/// 保留的行照原樣輸出（換行統一為 CRLF），拆開的行不再摺行。
/// </para>
/// </remarks>
internal static class RecurrenceText
{
    /// <summary>一個系列採用的 <c>RDATE</c> 與 <c>EXDATE</c> 的值的總數上限。</summary>
    public const int MaxDatesPerSeries = 2_000;

    /// <summary>一個系列採用的 <c>RRULE</c> 的數量上限（多個規則是舊規範的寫法）。</summary>
    public const int MaxRulesPerSeries = 16;

    /// <summary>時區層採用的觀測數量；之後的觀測不影響結果。</summary>
    private const int MaxObservancesPerZone = 100;

    /// <summary>時區層採用的每個觀測的日期數量；之後的日期不影響結果。</summary>
    private const int MaxDatesPerObservance = 1_000;

    /// <summary>標在第二份的系列上，表示規則或日期清單超過上限而有一部分沒有採用。不是 iCalendar 的屬性，只在這個行程中使用。</summary>
    public const string TruncatedMarker = "X-MAILDESK-TRUNCATED";

    /// <summary>把原文整理成給解析的一份與給展開的一份。</summary>
    public static (string Parsing, string Recurrence) Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parsing = new StringBuilder(text.Length);
        var recurrence = new StringBuilder();
        var reader = new Reader(parsing, recurrence);
        foreach (ContentLine line in Lines(text))
        {
            reader.Read(line);
        }

        reader.Finish();
        return (parsing.ToString(), recurrence.ToString());
    }

    /// <summary>一行的名稱（到第一個分號或冒號為止），去掉前後的空白；不是屬性的行為空字串。</summary>
    private static ReadOnlySpan<char> NameOf(string line)
    {
        int end = line.IndexOfAny(';', ':');
        return end < 0 ? [] : line.AsSpan(0, end).Trim();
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

    /// <summary>多值的日期清單拆成每行一個值，名稱與參數照原樣；最多 <paramref name="limit"/> 個，超過時 <paramref name="truncated"/> 為真。</summary>
    private static List<string> SingleValues(string line, int limit, out bool truncated)
    {
        truncated = false;
        List<string> lines = [];
        int colon = ValueStart(line);
        if (colon < 0)
        {
            return lines;
        }

        string prefix = line[..colon];
        foreach (string value in line[(colon + 1)..].Split(','))
        {
            string trimmed = value.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (lines.Count >= limit)
            {
                truncated = true;
                break;
            }

            lines.Add(prefix + ":" + trimmed);
        }

        return lines;
    }

    private static bool Is(ReadOnlySpan<char> name, string expected) => name.Equals(expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>邏輯行（續行已接回）與它在原文中的實體行（以 CRLF 連接）。</summary>
    private readonly record struct ContentLine(string Logical, string Physical);

    private static IEnumerable<ContentLine> Lines(string text)
    {
        StringBuilder? logical = null;
        StringBuilder? physical = null;
        foreach (string line in PhysicalLines(text))
        {
            if (line.Length > 0 && line[0] is ' ' or '\t' && logical is not null)
            {
                logical.Append(line, 1, line.Length - 1);
                physical!.Append("\r\n").Append(line);
                continue;
            }

            if (logical is not null)
            {
                yield return new ContentLine(logical.ToString(), physical!.ToString());
            }

            logical = new StringBuilder(line);
            physical = new StringBuilder(line);
        }

        if (logical is not null)
        {
            yield return new ContentLine(logical.ToString(), physical!.ToString());
        }
    }

    private static IEnumerable<string> PhysicalLines(string text)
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

    /// <summary>逐行讀取，依所在的元件決定每一行寫到哪一份。</summary>
    private sealed class Reader(StringBuilder parsing, StringBuilder recurrence)
    {
        /// <summary>目前所在的元件，最外層在最前面。</summary>
        private readonly List<string> _components = [];

        /// <summary>目前讀到一半的 <c>VEVENT</c>（最上層的事件）的行；不在事件中時為 <see langword="null"/>。</summary>
        private List<ContentLine>? _event;

        /// <summary>目前時區中讀過的觀測數量。</summary>
        private int _observances;

        /// <summary>略過的元件的深度（超過上限的觀測與它的子元件）；沒有略過時為 0。</summary>
        private int _skipping;

        private int _observanceDates;
        private bool _observanceRule;

        public void Read(ContentLine line)
        {
            ReadOnlySpan<char> name = NameOf(line.Logical);
            bool begins = Is(name, "BEGIN");
            bool ends = Is(name, "END");
            if (_skipping > 0)
            {
                _skipping += begins ? 1 : ends ? -1 : 0;
                return;
            }

            if (_event is not null)
            {
                ReadEvent(line, begins, ends);
                return;
            }

            if (begins)
            {
                string component = ComponentName(line.Logical);
                if (_components.Count == 1 && component == "VEVENT")
                {
                    _components.Add(component);
                    _event = [line];
                    return;
                }

                if (InZone && _components.Count == 2 && component is "STANDARD" or "DAYLIGHT" && ++_observances > MaxObservancesPerZone)
                {
                    _skipping = 1;
                    return;
                }

                _components.Add(component);
                if (_components.Count == 2 && component == "VTIMEZONE")
                {
                    _observances = 0;
                }

                if (_components.Count == 3 && InZone)
                {
                    _observanceDates = 0;
                    _observanceRule = false;
                }

                Write(line.Physical, ToRecurrence(component));
                return;
            }

            if (ends)
            {
                Write(line.Physical, _components.Count > 0 && ToRecurrence(_components[^1]));
                if (_components.Count > 0)
                {
                    _components.RemoveAt(_components.Count - 1);
                }

                return;
            }

            if (InZone && _components.Count == 3)
            {
                ReadObservance(line, name);
                return;
            }

            Write(line.Physical, InZone);
        }

        /// <summary>原文結束時仍未結束的事件照原樣交給解析（解析會判斷它無法解讀）。</summary>
        public void Finish()
        {
            if (_event is not null)
            {
                foreach (ContentLine line in _event)
                {
                    parsing.Append(line.Physical).Append("\r\n");
                }

                _event = null;
            }
        }

        private bool InZone => _components.Count >= 2 && _components[1] == "VTIMEZONE";

        /// <summary>第二份只需要外框與時區；其他元件（事件以外的待辦等）不放進去。</summary>
        private bool ToRecurrence(string component) => _components.Count <= 1 || InZone || (_components.Count == 2 && component == "VTIMEZONE");

        private static string ComponentName(string line)
        {
            int colon = ValueStart(line);
            return colon < 0 ? string.Empty : line[(colon + 1)..].Trim().ToUpperInvariant();
        }

        private void Write(string physical, bool alsoRecurrence)
        {
            parsing.Append(physical).Append("\r\n");
            if (alsoRecurrence)
            {
                recurrence.Append(physical).Append("\r\n");
            }
        }

        private void ReadObservance(ContentLine line, ReadOnlySpan<char> name)
        {
            if (Is(name, "RRULE"))
            {
                // 時區層只採用第一個規則
                if (!_observanceRule)
                {
                    _observanceRule = true;
                    Write(line.Physical, true);
                }

                return;
            }

            if (Is(name, "RDATE"))
            {
                foreach (string single in SingleValues(line.Logical, MaxDatesPerObservance - _observanceDates, out _))
                {
                    _observanceDates++;
                    Write(single, true);
                }

                return;
            }

            Write(line.Physical, true);
        }

        private void ReadEvent(ContentLine line, bool begins, bool ends)
        {
            _event!.Add(line);
            if (begins)
            {
                _components.Add(ComponentName(line.Logical));
            }
            else if (ends)
            {
                _components.RemoveAt(_components.Count - 1);
                if (_components.Count == 1)
                {
                    WriteEvent(_event);
                    _event = null;
                }
            }
        }

        private void WriteEvent(List<ContentLine> lines)
        {
            // 事件本身的屬性在第一層；提醒等子元件的行照原樣交給解析，不放進第二份
            int depth = 0;
            bool isException = false;
            List<string> series = [];
            int dates = 0;
            int rules = 0;
            bool truncated = false;
            foreach (ContentLine line in lines)
            {
                ReadOnlySpan<char> name = NameOf(line.Logical);
                bool own = depth == 1;
                if (Is(name, "BEGIN"))
                {
                    depth++;
                }
                else if (Is(name, "END"))
                {
                    depth--;
                }

                bool recurrenceProperty = own && (Is(name, "RRULE") || Is(name, "RDATE") || Is(name, "EXDATE") || Is(name, "EXRULE"));
                if (!recurrenceProperty)
                {
                    parsing.Append(line.Physical).Append("\r\n");
                }

                if (!own)
                {
                    continue;
                }

                if (Is(name, "RECURRENCE-ID"))
                {
                    isException = true;
                }
                else if (Is(name, "UID") || Is(name, "DTSTART") || Is(name, "DTEND") || Is(name, "DURATION"))
                {
                    series.Add(line.Physical);
                }
                else if (Is(name, "RRULE"))
                {
                    if (++rules <= MaxRulesPerSeries)
                    {
                        series.Add(line.Physical);
                    }
                    else
                    {
                        truncated = true;
                    }
                }
                else if (Is(name, "RDATE") || Is(name, "EXDATE"))
                {
                    List<string> singles = SingleValues(line.Logical, MaxDatesPerSeries - dates, out bool cut);
                    dates += singles.Count;
                    truncated |= cut;
                    series.AddRange(singles);
                }
            }

            if (isException)
            {
                return;
            }

            recurrence.Append("BEGIN:VEVENT\r\n");
            foreach (string line in series)
            {
                recurrence.Append(line).Append("\r\n");
            }

            if (truncated)
            {
                recurrence.Append(TruncatedMarker).Append(":TRUE\r\n");
            }

            recurrence.Append("END:VEVENT\r\n");
        }
    }
}
