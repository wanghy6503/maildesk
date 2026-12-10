using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Invites;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>一個 <c>ATTENDEE</c> 行與讀出的內容。</summary>
/// <param name="Line">原文的行。</param>
/// <param name="Address"><c>mailto:</c> 的位址；其他形式的值（例如 <c>urn:x-uid:</c>、主體的網址）是空字串。</param>
/// <param name="Name">名稱（<c>CN</c>）；沒有時為 <see langword="null"/>。</param>
/// <param name="Role">角色。</param>
/// <param name="Participation">回覆狀態。</param>
internal sealed record AttendeeLine(IcalLine Line, string Address, string? Name, CalendarAttendeeRole Role, InviteParticipation Participation);

/// <summary>來賓的差異：新增、移除（位址的等價形式）與改了角色的來賓。</summary>
internal sealed record GuestDiff(IReadOnlyList<CalendarAttendee> Added, IReadOnlySet<string> Removed, IReadOnlyList<CalendarAttendee> RoleChanged)
{
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && RoleChanged.Count == 0;

    /// <summary>看到的來賓與改成的來賓的差異，以位址的等價形式比對。</summary>
    public static GuestDiff Between(IReadOnlyList<CalendarAttendee> seen, IReadOnlyList<CalendarAttendee> changed)
    {
        Dictionary<string, CalendarAttendee> before = Index(seen);
        Dictionary<string, CalendarAttendee> after = Index(changed);
        return new GuestDiff(
            [.. after.Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value)],
            new HashSet<string>(before.Keys.Where(key => !after.ContainsKey(key)), StringComparer.Ordinal),
            [.. after.Where(pair => before.TryGetValue(pair.Key, out CalendarAttendee? old) && old.Role != pair.Value.Role).Select(pair => pair.Value)]);
    }

    private static Dictionary<string, CalendarAttendee> Index(IReadOnlyList<CalendarAttendee> guests)
    {
        Dictionary<string, CalendarAttendee> index = new(StringComparer.Ordinal);
        foreach (CalendarAttendee guest in guests)
        {
            index.TryAdd(AddressEquivalence.Normalize(guest.Person.Address), guest);
        }

        return index;
    }
}

/// <summary>
/// 主辦人與與會者的讀寫：只看事件本身的行（提醒中的 <c>ATTENDEE</c> 是提醒郵件的收件人，不是與會者）。
/// 不是 <c>mailto:</c> 的與會者（會議室、主體的網址）不在來賓之中，也不被修改。
/// </summary>
internal static class EventGuests
{
    public static List<AttendeeLine> Attendees(EventComponent component) =>
    [
        .. component.All("ATTENDEE").Select(line => new AttendeeLine(
            line,
            IcalValues.MailtoAddress(line.Value),
            CalendarInviteParser.NameOf(line.ParameterValues("CN").FirstOrDefault()),
            RoleOf(line.ParameterValues("ROLE").FirstOrDefault()),
            CalendarInviteParser.ParticipationOf(line.ParameterValues("PARTSTAT").FirstOrDefault()))),
    ];

    /// <summary>主辦人的 <c>mailto:</c> 位址；沒有主辦人或不是 <c>mailto:</c> 時是空字串。</summary>
    public static string OrganizerAddress(EventComponent component) => IcalValues.MailtoAddress(component.First("ORGANIZER")?.Value);

    /// <summary>
    /// 值是我：<c>mailto:</c> 的位址與我的任一位址（可以帶 <c>mailto:</c>）等價；其他形式的值與我的某個位址完全相同（不分大小寫）。
    /// </summary>
    public static bool IsMe(string? value, IReadOnlyList<string> myAddresses)
    {
        string text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return false;
        }

        string address = IcalValues.MailtoAddress(text);
        foreach (string mine in myAddresses)
        {
            string candidate = IcalValues.MailtoAddress(mine) is { Length: > 0 } inMailto ? inMailto : mine.Trim();
            if (address.Length > 0 ? candidate.Length > 0 && AddressEquivalence.AreEquivalent(address, candidate) : string.Equals(text, mine.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 編輯器的來賓：有 <c>mailto:</c> 位址的與會者，不含主辦人；<paramref name="excludeMe"/> 時也不含我。同一個位址只列第一次，依原文的順序。
    /// </summary>
    public static IReadOnlyList<CalendarAttendee> Guests(EventComponent component, string organizerAddress, IReadOnlyList<string> myAddresses, bool excludeMe)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<CalendarAttendee> guests = [];
        foreach (AttendeeLine attendee in Attendees(component))
        {
            if (attendee.Address.Length == 0
                || (organizerAddress.Length > 0 && AddressEquivalence.AreEquivalent(attendee.Address, organizerAddress))
                || (excludeMe && IsMe(attendee.Line.Value, myAddresses))
                || !seen.Add(AddressEquivalence.Normalize(attendee.Address)))
            {
                continue;
            }

            guests.Add(new CalendarAttendee(new InvitePerson(attendee.Name, attendee.Address), attendee.Role, attendee.Participation));
        }

        return guests;
    }

    /// <summary>
    /// 在元件上套用來賓的差異：移除的整行去掉，改了角色的換 <c>ROLE</c>，新增的加一行（已經有同一個位址時不重複）。
    /// 加入之後有來賓而元件沒有主辦人時寫入主辦人與我的 <c>ATTENDEE</c>；移除之後除了我以外沒有任何與會者時去掉主辦人與我的 <c>ATTENDEE</c>。
    /// 其他行（含不是 <c>mailto:</c> 的與會者、回覆狀態與未知的參數）不變。
    /// </summary>
    public static void Apply(EventComponent component, GuestDiff diff, InvitePerson? organizer, IReadOnlyList<string> myAddresses, BlockChanges changes)
    {
        IcalBlock block = component.Block;
        string organizerAddress = OrganizerAddress(component);
        for (int index = block.Items.Count - 1; index >= 0; index--)
        {
            if (block.Items[index] is not IcalLine line || !line.Is("ATTENDEE"))
            {
                continue;
            }

            string address = IcalValues.MailtoAddress(line.Value);
            if (address.Length == 0)
            {
                continue;
            }

            string key = AddressEquivalence.Normalize(address);
            if (diff.Removed.Contains(key))
            {
                changes.RemoveAt(block, index, visible: true);
            }
            else if (diff.RoleChanged.FirstOrDefault(guest => AddressEquivalence.Normalize(guest.Person.Address) == key) is { } changedRole)
            {
                changes.Replace(block, index, WithParameter(line, "ROLE", RoleText(changedRole.Role)), visible: true);
            }
        }

        HashSet<string> present = new(Attendees(component).Where(item => item.Address.Length > 0).Select(item => AddressEquivalence.Normalize(item.Address)), StringComparer.Ordinal);
        foreach (CalendarAttendee guest in diff.Added)
        {
            if (present.Add(AddressEquivalence.Normalize(guest.Person.Address)))
            {
                changes.Insert(block, AttendeeInsertion(block), GuestLine(guest), visible: true);
            }
        }

        List<AttendeeLine> attendees = Attendees(component);
        bool othersRemain = attendees.Any(attendee => !IsMine(attendee, organizerAddress, myAddresses));
        if (diff.Added.Count > 0 && othersRemain && component.First("ORGANIZER") is null && organizer is not null)
        {
            int at = block.Items.FindIndex(item => item is IcalLine line && line.Is("ATTENDEE"));
            changes.Insert(block, at < 0 ? AttendeeInsertion(block) : at, OrganizerLine(organizer), visible: true);
            if (!attendees.Any(attendee => attendee.Address.Length > 0 && AddressEquivalence.AreEquivalent(attendee.Address, organizer.Address)))
            {
                changes.Insert(block, block.Items.FindIndex(item => item is IcalLine line && line.Is("ORGANIZER")) + 1, ChairLine(organizer), visible: true);
            }
        }
        else if (diff.Removed.Count > 0 && !othersRemain)
        {
            for (int index = block.Items.Count - 1; index >= 0; index--)
            {
                if (block.Items[index] is IcalLine line && (line.Is("ORGANIZER") || (line.Is("ATTENDEE") && IcalValues.MailtoAddress(line.Value).Length > 0)))
                {
                    changes.RemoveAt(block, index, visible: true);
                }
            }
        }
    }

    /// <summary>新事件的主辦人行。</summary>
    public static IcalLine OrganizerLine(InvitePerson organizer) =>
        IcalLine.Compose(Named(["ORGANIZER"], organizer.Name), "mailto:" + organizer.Address.Trim());

    /// <summary>主辦人自己的與會者行：已接受、主持。</summary>
    public static IcalLine ChairLine(InvitePerson organizer) =>
        IcalLine.Compose([.. Named(["ATTENDEE"], organizer.Name), "ROLE=CHAIR", "PARTSTAT=ACCEPTED"], "mailto:" + organizer.Address.Trim());

    /// <summary>新來賓的行：名稱、角色、尚未回覆、請求回覆。</summary>
    public static IcalLine GuestLine(CalendarAttendee guest) =>
        IcalLine.Compose([.. Named(["ATTENDEE"], guest.Person.Name), "ROLE=" + RoleText(guest.Role), "PARTSTAT=NEEDS-ACTION", "RSVP=TRUE"], "mailto:" + guest.Person.Address.Trim());

    public static string RoleText(CalendarAttendeeRole role) => role switch
    {
        CalendarAttendeeRole.Optional => "OPT-PARTICIPANT",
        CalendarAttendeeRole.Chair => "CHAIR",
        CalendarAttendeeRole.NonParticipant => "NON-PARTICIPANT",
        _ => "REQ-PARTICIPANT",
    };

    private static CalendarAttendeeRole RoleOf(string? role) => role?.Trim().ToUpperInvariant() switch
    {
        "CHAIR" => CalendarAttendeeRole.Chair,
        "OPT-PARTICIPANT" => CalendarAttendeeRole.Optional,
        "NON-PARTICIPANT" => CalendarAttendeeRole.NonParticipant,
        _ => CalendarAttendeeRole.Required,
    };

    /// <summary>主辦人或我自己的與會者行（不是 <c>mailto:</c> 的與會者不算）。</summary>
    private static bool IsMine(AttendeeLine attendee, string organizerAddress, IReadOnlyList<string> myAddresses) =>
        attendee.Address.Length > 0 && ((organizerAddress.Length > 0 && AddressEquivalence.AreEquivalent(attendee.Address, organizerAddress)) || IsMe(attendee.Line.Value, myAddresses));

    private static List<string> Named(List<string> segments, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            segments.Add("CN=" + IcalValues.Parameter(name.Trim()));
        }

        return segments;
    }

    /// <summary>參數換值（沒有時加在最後）；其他參數的順序、大小寫與引號不變。</summary>
    private static IcalLine WithParameter(IcalLine line, string name, string value)
    {
        List<string> segments = [line.Segments[0]];
        bool set = false;
        foreach (string segment in line.Segments.Skip(1))
        {
            if (string.Equals(IcalLine.ParameterName(segment), name, StringComparison.OrdinalIgnoreCase))
            {
                if (!set)
                {
                    segments.Add(IcalLine.ParameterName(segment) + "=" + value);
                    set = true;
                }

                continue;
            }

            segments.Add(segment);
        }

        if (!set)
        {
            segments.Add(name + "=" + value);
        }

        return line.WithText(string.Join(';', segments) + ":" + line.Value);
    }

    /// <summary>新的與會者行放在最後一個與會者之後；沒有時放在主辦人之後，再沒有時放在屬性的最後。</summary>
    private static int AttendeeInsertion(IcalBlock block)
    {
        int last = block.Items.FindLastIndex(item => item is IcalLine line && line.Is("ATTENDEE"));
        if (last >= 0)
        {
            return last + 1;
        }

        int organizer = block.Items.FindIndex(item => item is IcalLine line && line.Is("ORGANIZER"));
        return organizer >= 0 ? organizer + 1 : BlockChanges.PropertyEnd(block);
    }
}
