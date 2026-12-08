using System.Globalization;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Infrastructure.Invites;
using NodaTime;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Calendar.ICalendar;

/// <summary>編輯原文的結果。</summary>
public enum CalendarEditStatus
{
    /// <summary>完成；<see cref="CalendarEditResult.Text"/> 是新的原文。</summary>
    Edited,

    /// <summary>原文或邀請無法解讀（格式錯誤，包括元件的結構錯誤、太大、沒有 <c>UID</c> 或沒有事件）。</summary>
    Unreadable,

    /// <summary>原文中沒有邀請的 <c>UID</c>。</summary>
    DifferentEvent,

    /// <summary>要設定回覆狀態的元件中，帳號的身分都不是與會者。</summary>
    NotAnAttendee,

    /// <summary>
    /// 原文或邀請有無法在其他內容逐字保留的前提下修改的部分：寫回等於刪掉或改寫伺服器上別人的資料，所以不編輯。
    /// 呼叫端與 <see cref="Unreadable"/> 一樣不寫入並列入需要處理。逐行修改原文之後，目前沒有會傳回這個值的內容
    /// （結構錯誤歸為 <see cref="Unreadable"/>）；保留這個值，讓之後發現的這類內容有明確的結果。
    /// </summary>
    Unsupported,
}

/// <summary>編輯原文的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Text">完成時是新的原文（CRLF 換行）；否則為 <see langword="null"/>。</param>
public sealed record CalendarEditResult(CalendarEditStatus Status, string? Text);

/// <summary>
/// 行事曆資源原文的編輯：加入行事曆的新資源、設定我的回覆狀態、以邀請的版本取代副本中的元件。
/// </summary>
/// <remarks>
/// 逐行修改原文：只改動需要的屬性行（我的 <c>ATTENDEE</c>、<c>METHOD</c>、新增的例外的 <c>RECURRENCE-ID</c>、改名的時區）與整個元件區塊
/// （去掉、新增或取代的事件與 <c>VTIMEZONE</c>，內容取自邀請的原文），其他行與原文逐字相同（包括摺行、屬性的順序與大小寫）。
/// 不以 Ical.Net 的物件模型序列化：它會丟掉不是 <c>mailto:</c> 的主辦人與與會者（<c>urn:x-uid:</c>、主體的網址）、在網址前加上 <c>mailto:</c>、
/// 丟掉讀不懂的屬性值。Ical.Net 與時區層只用來判斷哪些是代表的 <c>UID</c> 的事件、<c>RECURRENCE-ID</c> 指的是哪一次、時區的定義是否相同；
/// 物件模型與原文的區塊以出現的順序對應。
/// 只改動每個操作說明的內容：不遞增 <c>SEQUENCE</c>（來賓的回覆不是主辦人的修訂），也不改 <c>DTSTAMP</c>；
/// 原文沒有寫的 <c>UID</c> 與 <c>DTSTAMP</c> 不會被補上。每個操作只處理邀請的那一個 <c>UID</c>，其他 <c>UID</c> 的元件不變。
/// 「邀請」是邀請郵件的行事曆檔：代表的 <c>UID</c> 有整個系列（沒有 <c>RECURRENCE-ID</c> 的事件）時針對整個系列，
/// 只有個別的發生時只針對那幾次。輸出一律以 CRLF 分行。
/// </remarks>
public static class CalendarResourceEditor
{
    /// <summary>
    /// 加入行事曆的新資源的內容：以邀請的行事曆檔為基礎，去掉 <c>METHOD</c>，保留 <c>VTIMEZONE</c> 與所有屬性；
    /// 只留下代表的 <c>UID</c> 的事件（一個資源只能有一個 <c>UID</c>），其他元件去掉。我的回覆狀態另以 <see cref="SetMyAnswer"/> 設定。
    /// </summary>
    public static CalendarEditResult ForNewResource(string invitation)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        return Edit(() =>
        {
            if (Source.Read(invitation) is not { } invite || CalendarInviteParser.EventsOf(invite.Calendar) is not (not null, var events))
            {
                return Failed(CalendarEditStatus.Unreadable);
            }

            HashSet<IcalBlock> kept = new(events.Select(invite.BlockOf), ReferenceEqualityComparer.Instance);
            invite.Root.Items.RemoveAll(item => item switch
            {
                IcalLine line => line.Is("METHOD"),
                IcalBlock block => !block.Is("VTIMEZONE") && !kept.Contains(block),
                _ => false,
            });
            return Done(invite);
        });
    }

    /// <summary>
    /// 在 <paramref name="resource"/>（我的副本，或 <see cref="ForNewResource"/> 的結果）上設定我的 <c>ATTENDEE</c> 的 <c>PARTSTAT</c> 並去掉 <c>RSVP</c>。
    /// 「我」是 <paramref name="myAddresses"/> 中第一個出現在那個元件的與會者裡的身分。
    /// </summary>
    /// <remarks>
    /// 邀請針對整個系列時改系列與每個例外：使用者回覆的是整個系列，所以例外原有的回覆也一併改成這個答案。
    /// 邀請只針對某一次時只改那一次的例外（以 <c>RECURRENCE-ID</c> 代表的時刻或日期比對）；副本中沒有那一次的例外時，
    /// 以邀請的那個事件新增為例外，<c>RECURRENCE-ID</c> 改寫成與系列的 <c>DTSTART</c> 相同的值型別與時區，
    /// 並帶上它使用的 <c>VTIMEZONE</c>。系列與其他例外不變。
    /// 改動的 <c>ATTENDEE</c> 行只改 <c>PARTSTAT</c>（沒有時加上）並去掉 <c>RSVP</c>，其他參數的順序、大小寫與引號不變。
    /// </remarks>
    public static CalendarEditResult SetMyAnswer(string resource, string invitation, IReadOnlyList<string> myAddresses, InviteAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(invitation);
        ArgumentNullException.ThrowIfNull(myAddresses);
        return Edit(() =>
        {
            if (Source.Read(resource) is not { } copy || Source.Read(invitation) is not { } invite || CalendarInviteParser.EventsOf(invite.Calendar) is not ({ } uid, var invited))
            {
                return Failed(CalendarEditStatus.Unreadable);
            }

            List<CalendarEvent> mine = [.. copy.Calendar.Events.Where(item => item.Uid == uid)];
            if (mine.Count == 0)
            {
                return Failed(CalendarEditStatus.DifferentEvent);
            }

            var editing = new Editing(copy, invite, mine);
            List<IcalBlock> targets = invited.Any(item => item.RecurrenceIdentifier is null)
                ? [.. mine.Select(copy.BlockOf)]
                : [.. invited.Select(occurrence => editing.Matching(occurrence) ?? editing.AddException(occurrence, null))];
            bool answered = false;
            foreach (IcalBlock target in targets)
            {
                answered |= SetAnswer(target, myAddresses, answer);
            }

            return answered ? Done(copy) : Failed(CalendarEditStatus.NotAnAttendee);
        });
    }

    /// <summary>
    /// 以邀請的版本取代副本中對應的元件：邀請針對整個系列時，副本中這個 <c>UID</c> 的系列與所有例外換成邀請中這個 <c>UID</c> 的所有事件；
    /// 只針對某一次時，換掉（或新增）那一次的例外，<c>RECURRENCE-ID</c> 改寫成與系列的 <c>DTSTART</c> 一致。
    /// 邀請的事件使用的 <c>VTIMEZONE</c> 一併帶入：副本已有同名而內容不同的定義、而且仍有其他元件使用時，
    /// 帶入的定義與它的值改用不衝突的名稱。我的回覆狀態另以 <see cref="SetMyAnswer"/> 設定。
    /// </summary>
    public static CalendarEditResult ReplaceWithInvitation(string copy, string invitation)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(invitation);
        return Edit(() =>
        {
            if (Source.Read(copy) is not { } current || Source.Read(invitation) is not { } invite || CalendarInviteParser.EventsOf(invite.Calendar) is not ({ } uid, var invited))
            {
                return Failed(CalendarEditStatus.Unreadable);
            }

            List<CalendarEvent> mine = [.. current.Calendar.Events.Where(item => item.Uid == uid)];
            if (mine.Count == 0)
            {
                return Failed(CalendarEditStatus.DifferentEvent);
            }

            var editing = new Editing(current, invite, mine);
            if (invited.Any(item => item.RecurrenceIdentifier is null))
            {
                editing.ReplaceSeries(invited);
            }
            else
            {
                foreach (CalendarEvent occurrence in invited)
                {
                    int? at = null;
                    if (editing.Matching(occurrence) is { } existing)
                    {
                        at = current.Root.Items.IndexOf(existing);
                        current.Root.Items.Remove(existing);
                    }

                    editing.AddException(occurrence, at);
                }
            }

            return Done(current);
        });
    }

    private static CalendarEditResult Failed(CalendarEditStatus status) => new(status, null);

    private static CalendarEditResult Done(Source source) => new(CalendarEditStatus.Edited, source.Document.ToText());

    private static CalendarEditResult Edit(Func<CalendarEditResult> edit)
    {
        try
        {
            return edit();
        }
        catch (Exception exception) when (CalendarInviteParser.IsParseFailure(exception))
        {
            return Failed(CalendarEditStatus.Unreadable);
        }
    }

    /// <summary>設定事件中我的回覆狀態並去掉 <c>RSVP</c>；我不是這個事件的與會者時傳回 <see langword="false"/>。</summary>
    /// <remarks>只看事件本身的 <c>ATTENDEE</c>：提醒（<c>VALARM</c>）中的 <c>ATTENDEE</c> 是提醒郵件的收件人，不是與會者。</remarks>
    private static bool SetAnswer(IcalBlock item, IReadOnlyList<string> myAddresses, InviteAnswer answer)
    {
        foreach (string address in myAddresses)
        {
            int index = item.Items.FindIndex(node =>
                node is IcalLine line && line.Is("ATTENDEE") && AddressOf(line) is { Length: > 0 } value && AddressEquivalence.AreEquivalent(value, address));
            if (index >= 0)
            {
                item.Items[index] = Answered((IcalLine)item.Items[index], answer);
                return true;
            }
        }

        return false;
    }

    /// <summary>與會者的 <c>mailto:</c> 位址，比對方式與邀請的解析相同；不是 <c>mailto:</c> 時是空字串。</summary>
    private static string AddressOf(IcalLine line) =>
        line.Value is { } value && Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out Uri? uri) ? CalendarInviteParser.AddressOf(uri) : string.Empty;

    /// <summary>
    /// 我的 <c>ATTENDEE</c> 行設定答案：<c>PARTSTAT</c> 換值（沒有時加在參數的最後），去掉所有的 <c>RSVP</c>；
    /// 重複的 <c>PARTSTAT</c> 只留第一個（留下其他的，讀取端無法確定哪一個是答案）。屬性名稱、其他參數與值不變。
    /// </summary>
    private static IcalLine Answered(IcalLine line, InviteAnswer answer)
    {
        string status = answer switch
        {
            InviteAnswer.Accepted => "ACCEPTED",
            InviteAnswer.Tentative => "TENTATIVE",
            _ => "DECLINED",
        };
        List<string> segments = [line.Segments[0]];
        bool set = false;
        foreach (string segment in line.Segments.Skip(1))
        {
            string name = IcalLine.ParameterName(segment);
            if (name.Equals("RSVP", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (name.Equals("PARTSTAT", StringComparison.OrdinalIgnoreCase))
            {
                if (!set)
                {
                    segments.Add(name + "=" + status);
                    set = true;
                }

                continue;
            }

            segments.Add(segment);
        }

        if (!set)
        {
            segments.Add("PARTSTAT=" + status);
        }

        return line.WithText(string.Join(';', segments) + ":" + line.Value);
    }

    /// <summary>同一次發生：都是時刻時比較時刻；有一邊是日期時比較日期；其他比較牆上時間。</summary>
    private static bool Same(CalendarTime first, CalendarTime second)
    {
        if (first.Instant is { } one && second.Instant is { } two)
        {
            return one == two;
        }

        if (first.Date is not null || second.Date is not null)
        {
            return DayOf(first) == DayOf(second);
        }

        return WallOf(first, TimeOnly.MinValue) == WallOf(second, TimeOnly.MinValue);
    }

    private static DateOnly DayOf(CalendarTime time) => time.Date ?? DateOnly.FromDateTime(WallOf(time, TimeOnly.MinValue));

    /// <summary>牆上時間：時刻是它原時區的牆上時間，日期是那一天的 <paramref name="timeOfDay"/>。</summary>
    private static DateTime WallOf(CalendarTime time, TimeOnly timeOfDay) =>
        time.Instant?.DateTime ?? time.Floating ?? time.Date!.Value.ToDateTime(timeOfDay);

    /// <summary>名稱正規化之後是 <paramref name="name"/> 的第一個 <c>VTIMEZONE</c>（與時區層找檔內定義的方式相同）。</summary>
    private static IcalBlock? Definition(IcalBlock root, string name) =>
        root.Blocks.FirstOrDefault(block => block.Is("VTIMEZONE") && block.Lines.FirstOrDefault(line => line.Is("TZID"))?.Value is { } id && TimeZoneNames.Normalize(id) == name);

    /// <summary>這一行帶的 <c>TZID</c> 參數中正規化之後是 <paramref name="name"/> 的，改成 <paramref name="renamed"/>；其他參數不變。</summary>
    private static IcalLine Renamed(IcalLine line, string name, string renamed)
    {
        if (!line.ParameterValues("TZID").Any(value => TimeZoneNames.Normalize(value) == name))
        {
            return line;
        }

        IEnumerable<string> parameters = line.Segments.Skip(1).Select(segment =>
            string.Equals(IcalLine.ParameterName(segment), "TZID", StringComparison.OrdinalIgnoreCase) && TimeZoneNames.Normalize(IcalLine.ParameterValue(segment)) == name
                ? IcalLine.ParameterName(segment) + "=" + IcalLine.QuotedIfNeeded(renamed)
                : segment);
        return line.WithText(string.Join(';', [line.Segments[0], .. parameters]) + ":" + line.Value);
    }

    /// <summary>一份原文：逐行的模型（用來寫出）與 Ical.Net 的物件（用來判斷），最上層的元件以出現的順序對應。</summary>
    private sealed class Source
    {
        private readonly Dictionary<ICalendarObject, IcalBlock> _blocks;

        private Source(IcalDocument document, IcalCalendar calendar, Dictionary<ICalendarObject, IcalBlock> blocks)
        {
            Document = document;
            Calendar = calendar;
            _blocks = blocks;
        }

        public IcalDocument Document { get; }

        public IcalCalendar Calendar { get; }

        public IcalBlock Root => Document.Root;

        /// <summary>
        /// 讀取原文；無法解讀時（包括結構錯誤、兩種讀法的元件對不上）為 <see langword="null"/>。結構先檢查，所以結構錯誤一律是無法解讀。
        /// </summary>
        public static Source? Read(string text)
        {
            // 沒有任何 UID 的檔案不讀取：Ical.Net 會為它填入亂數的 UID。以逐行的模型判斷，CR 分行的原文也找得到
            if (text.Length == 0 || text.Length > CalendarResourceParser.MaxLength
                || IcalDocument.Parse(text) is not { } document || !document.Root.AllLines.Any(line => line.Is("UID"))
                || IcalText.Load(text) is not { } calendar)
            {
                return null;
            }

            List<IcalBlock> blocks = [.. document.Root.Blocks];
            List<ICalendarObject> children = [.. calendar.Children];
            if (blocks.Count != children.Count)
            {
                return null;
            }

            // Ical.Net 的事件以 UID 判斷相等（系列與它的例外「相等」），所以以參考對應
            var map = new Dictionary<ICalendarObject, IcalBlock>(ReferenceEqualityComparer.Instance);
            for (int index = 0; index < blocks.Count; index++)
            {
                if (!blocks[index].Is(children[index].Name))
                {
                    return null;
                }

                map[children[index]] = blocks[index];
            }

            return new Source(document, calendar, map);
        }

        public IcalBlock BlockOf(ICalendarObject component) => _blocks[component];

        /// <summary>原文中的每個 <c>VTIMEZONE</c> 區塊與它的物件。</summary>
        public IEnumerable<KeyValuePair<IcalBlock, VTimeZone>> TimeZones =>
            _blocks.Where(pair => pair.Key is VTimeZone).Select(pair => KeyValuePair.Create(pair.Value, (VTimeZone)pair.Key));
    }

    /// <summary>
    /// 一次在副本上的編輯：副本的逐行模型被修改，兩份檔案的 Ical.Net 物件只讀（判斷都以原來的內容為準）。
    /// </summary>
    private sealed class Editing
    {
        private readonly Source _copy;
        private readonly Source _invite;
        private readonly List<CalendarEvent> _mine;
        private readonly CalendarTimeZoneResolver _copyZones;
        private readonly CalendarTimeZoneResolver _inviteZones;

        /// <summary>副本中這個 <c>UID</c> 的事件區塊（包括新增的），決定新的例外放在哪裡。</summary>
        private readonly HashSet<IcalBlock> _sameUid;

        /// <summary>副本與邀請中每個 <c>VTIMEZONE</c> 區塊（包括帶入的複本）的定義，用來比較同名的定義是否相同。</summary>
        private readonly Dictionary<IcalBlock, VTimeZone> _zones = new(ReferenceEqualityComparer.Instance);

        public Editing(Source copy, Source invite, List<CalendarEvent> mine)
        {
            _copy = copy;
            _invite = invite;
            _mine = mine;
            _copyZones = new CalendarTimeZoneResolver(copy.Calendar);
            _inviteZones = new CalendarTimeZoneResolver(invite.Calendar);
            _sameUid = new HashSet<IcalBlock>(mine.Select(copy.BlockOf), ReferenceEqualityComparer.Instance);
            foreach ((IcalBlock block, VTimeZone zone) in copy.TimeZones.Concat(invite.TimeZones))
            {
                _zones[block] = zone;
            }
        }

        private IcalBlock Root => _copy.Root;

        /// <summary>副本中（仍在檔案中的）與邀請的那一次相同的例外：以兩份檔案各自解析的 <c>RECURRENCE-ID</c>（時刻、日期或牆上時間）比對。</summary>
        public IcalBlock? Matching(CalendarEvent occurrence)
        {
            CalendarTime wanted = _inviteZones.TimeOf(occurrence.RecurrenceIdentifier!.StartTime);
            CalendarEvent? found = _mine.FirstOrDefault(item =>
                item.RecurrenceIdentifier is { } identifier && Root.Items.Contains(_copy.BlockOf(item)) && Same(_copyZones.TimeOf(identifier.StartTime), wanted));
            return found is null ? null : _copy.BlockOf(found);
        }

        /// <summary>
        /// 副本中這個 <c>UID</c> 的所有事件換成邀請的所有事件，放在原來第一個事件的位置（同一個 <c>UID</c> 的事件仍然相鄰），
        /// 並帶入它們使用的時區。
        /// </summary>
        public void ReplaceSeries(List<CalendarEvent> invited)
        {
            int at = Root.Items.FindIndex(item => item is IcalBlock block && _sameUid.Contains(block));
            Root.Items.RemoveAll(item => item is IcalBlock block && _sameUid.Contains(block));
            List<IcalBlock> added = [.. invited.Select(item => _invite.BlockOf(item).Copy())];
            Root.Items.InsertRange(Math.Max(0, at), added);
            CarryTimeZones(added, null);
        }

        /// <summary>
        /// 以邀請的那一次新增為副本的例外：放在副本中同一個 <c>UID</c> 的最後一個事件之後（讓系列與例外相鄰，也不打亂其他事件的順序）；
        /// 沒有其他事件時放在 <paramref name="at"/>（被取代的例外原來的位置）或檔案的最後。
        /// 副本有系列時 <c>RECURRENCE-ID</c> 改寫成系列的形式，並帶上新增的例外使用的 <c>VTIMEZONE</c>。
        /// </summary>
        public IcalBlock AddException(CalendarEvent occurrence, int? at)
        {
            IcalBlock added = _invite.BlockOf(occurrence).Copy();
            IcalLine? rewritten = null;
            CalendarEvent? series = _mine.FirstOrDefault(item => item.RecurrenceIdentifier is null);
            int index = added.Items.FindIndex(item => item is IcalLine line && line.Is("RECURRENCE-ID"));
            if (series?.DtStart is { } seriesStart && index >= 0)
            {
                CalendarTime invited = _inviteZones.TimeOf(occurrence.RecurrenceIdentifier!.StartTime);
                rewritten = SeriesForm((IcalLine)added.Items[index], seriesStart, ZoneParameter(_copy.BlockOf(series), seriesStart), invited);
                added.Items[index] = rewritten;
            }

            int last = Root.Items.FindLastIndex(item => item is IcalBlock block && _sameUid.Contains(block));
            Root.Items.Insert(last >= 0 ? last + 1 : Math.Min(at ?? Root.Items.Count, Root.Items.Count), added);
            _sameUid.Add(added);

            // 改寫後的 RECURRENCE-ID 指向副本自己的時區：不帶入邀請中同名的定義，換名時也不改它
            CarryTimeZones([added], rewritten);
            return added;
        }

        /// <summary>
        /// 把邀請的 <c>RECURRENCE-ID</c> 行寫成與系列的 <c>DTSTART</c> 相同的形式：日期、UTC、同一個 <c>TZID</c> 的牆上時間，或浮動。
        /// 屬性名稱與 <c>TZID</c>、<c>VALUE</c> 以外的參數（例如 <c>RANGE</c>）保持原樣。
        /// </summary>
        private IcalLine SeriesForm(IcalLine line, CalDateTime seriesStart, string? zoneParameter, CalendarTime identifier)
        {
            List<string> parameters = [.. line.Segments.Skip(1).Where(segment => IcalLine.ParameterName(segment).ToUpperInvariant() is not ("TZID" or "VALUE"))];
            TimeOnly seriesTime = seriesStart.Time ?? TimeOnly.MinValue;
            if (!seriesStart.HasTime)
            {
                return IcalLine.Compose([line.Segments[0], "VALUE=DATE", .. parameters], DayOf(identifier).ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            }

            if (seriesStart.IsUtc)
            {
                DateTime utc = identifier.Instant?.UtcDateTime ?? WallOf(identifier, seriesTime);
                return IcalLine.Compose([line.Segments[0], .. parameters], utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
            }

            if (zoneParameter is null)
            {
                return IcalLine.Compose([line.Segments[0], .. parameters], WallOf(identifier, seriesTime).ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture));
            }

            DateTime wall = identifier.Instant is { } instant && _copyZones.Resolve(seriesStart.TzId) is { } zone
                ? Instant.FromDateTimeOffset(instant).InZone(zone).LocalDateTime.ToDateTimeUnspecified()
                : WallOf(identifier, seriesTime);
            return IcalLine.Compose([line.Segments[0], "TZID=" + zoneParameter, .. parameters], wall.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// 系列的 <c>DTSTART</c> 的 <c>TZID</c> 參數在原文中的寫法（可能有引號，例如 Outlook 含冒號的顯示名稱）；浮動時為 <see langword="null"/>。
        /// </summary>
        private static string? ZoneParameter(IcalBlock series, CalDateTime seriesStart)
        {
            if (string.IsNullOrEmpty(seriesStart.TzId))
            {
                return null;
            }

            string? segment = series.Lines.FirstOrDefault(line => line.Is("DTSTART"))?.Segments.Skip(1)
                .FirstOrDefault(item => string.Equals(IcalLine.ParameterName(item), "TZID", StringComparison.OrdinalIgnoreCase));
            return segment is null ? IcalLine.QuotedIfNeeded(seriesStart.TzId) : segment[(segment.IndexOf('=', StringComparison.Ordinal) + 1)..];
        }

        /// <summary>
        /// 把 <paramref name="added"/> 使用、而定義在邀請中的 <c>VTIMEZONE</c> 帶入副本。副本已有同名的定義時：內容相同（或名稱由資料庫辨識）的沿用；
        /// 內容不同而副本中沒有其他元件使用的，在原位置換成邀請的定義；仍有其他元件使用的，帶入的定義與 <paramref name="added"/> 中的
        /// <c>TZID</c> 參數（包括子元件的）改用不衝突的名稱。<paramref name="skip"/> 這一行不算使用、也不改名。
        /// </summary>
        private void CarryTimeZones(List<IcalBlock> added, IcalLine? skip)
        {
            HashSet<IcalBlock> addedSet = new(added, ReferenceEqualityComparer.Instance);
            Dictionary<string, string> used = new(StringComparer.Ordinal);
            foreach (string tzid in added.SelectMany(block => block.AllLines).Where(line => !ReferenceEquals(line, skip)).SelectMany(line => line.ParameterValues("TZID")))
            {
                if (TimeZoneNames.Normalize(tzid) is { Length: > 0 } name)
                {
                    used.TryAdd(name, tzid);
                }
            }

            foreach ((string name, string tzid) in used)
            {
                if (Definition(_invite.Root, name) is not { } source)
                {
                    continue;
                }

                if (Definition(Root, name) is not { } existing)
                {
                    InsertZone(CopyZone(source));
                    continue;
                }

                if (TimeZoneNames.FromDatabase(tzid) is not null || ZoneId(existing) == ZoneId(source))
                {
                    continue;
                }

                bool usedElsewhere = Root.Blocks
                    .Where(block => !addedSet.Contains(block) && !block.Is("VTIMEZONE"))
                    .SelectMany(block => block.AllLines)
                    .SelectMany(line => line.ParameterValues("TZID"))
                    .Any(other => TimeZoneNames.Normalize(other) == name);
                if (!usedElsewhere)
                {
                    Root.Items[Root.Items.IndexOf(existing)] = CopyZone(source);
                    continue;
                }

                string renamed = Enumerable.Range(1, int.MaxValue).Select(number => $"{name} {number}").First(candidate => Definition(Root, candidate) is null);
                foreach (IcalBlock block in added)
                {
                    block.Rewrite(line => ReferenceEquals(line, skip) ? line : Renamed(line, name, renamed));
                }

                IcalBlock carried = CopyZone(source);
                int index = carried.Items.FindIndex(item => item is IcalLine line && line.Is("TZID"));
                IcalLine identifier = (IcalLine)carried.Items[index];
                carried.Items[index] = IcalLine.Compose(identifier.Segments, renamed);
                InsertZone(carried);
            }
        }

        /// <summary>新的 <c>VTIMEZONE</c> 放在第一個不是時區的元件之前：時區定義在使用它的元件之前，依序讀取的用戶端也能解讀。</summary>
        private void InsertZone(IcalBlock zone)
        {
            int index = Root.Items.FindIndex(item => item is IcalBlock block && !block.Is("VTIMEZONE"));
            Root.Items.Insert(index < 0 ? Root.Items.Count : index, zone);
        }

        private IcalBlock CopyZone(IcalBlock source)
        {
            IcalBlock copy = source.Copy();
            _zones[copy] = _zones[source];
            return copy;
        }

        /// <summary>檔內定義轉成的時區的識別碼（由定義的內容決定，內容相同的定義識別碼相同）；無法轉換時為 <see langword="null"/>。</summary>
        private string? ZoneId(IcalBlock block) => _zones.TryGetValue(block, out VTimeZone? zone) ? DefinedTimeZone.From(zone)?.Id : null;
    }
}
