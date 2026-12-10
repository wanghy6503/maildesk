using System.Globalization;
using MailDesk.Infrastructure.Calendar.ICalendar;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 復原與重做的快照比較：伺服器目前的原文、動作之後的快照（預期）與動作之前的快照（目標）。
/// </summary>
/// <remarks>
/// 兩份原文相同是指每個元件的屬性行（接回摺行之後的文字，屬性名稱不分大小寫）與子元件的集合相同：忽略 <c>SEQUENCE</c>、<c>DTSTAMP</c>、
/// <c>LAST-MODIFIED</c> 與 <c>PRODID</c>（伺服器與每次寫入都會改變它們），也不看行與元件的順序（順序沒有意義，伺服器常會重新排列）。
/// 寫入目標的內容時，與伺服器目前相同的元件沿用伺服器的版本；改變的元件的序號不低於伺服器目前的值：主辦人改變來賓看得到的內容時是目前的值加一、
/// 只改變提醒與顯示為時是目前的值，時間戳記是現在；來賓的副本沿用伺服器的序號與時間戳記。伺服器上沒有的元件（重新建立或加回的例外）在主辦人的事件中
/// 序號是它與伺服器上同一個事件的序號中較大的加一。
/// </remarks>
internal static class ResourceSnapshots
{
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase) { "SEQUENCE", "DTSTAMP", "LAST-MODIFIED", "PRODID" };

    public static CalendarApplyResult Restore(string? current, string? expected, string? target, CalendarEditContext context)
    {
        if (!context.CalendarWritable)
        {
            return new CalendarApplyResult(CalendarApplyStatus.NotAllowed);
        }

        if (!TryRead(current, out IcalDocument? now) || !TryRead(expected, out IcalDocument? after) || !TryRead(target, out IcalDocument? before))
        {
            return new CalendarApplyResult(CalendarApplyStatus.Unreadable);
        }

        if (Same(now, before))
        {
            return new CalendarApplyResult(CalendarApplyStatus.AlreadyApplied);
        }

        if (!Same(now, after))
        {
            return new CalendarApplyResult(CalendarApplyStatus.Diverged) { DivergedFields = Differences(now, after) };
        }

        IReadOnlyList<CalendarFieldKind> changed = Differences(now, before);
        if (before is null)
        {
            return new CalendarApplyResult(CalendarApplyStatus.Applied) { DeletesResource = true, ChangedFields = changed };
        }

        Adjust(before, now, context);
        return new CalendarApplyResult(CalendarApplyStatus.Applied, before.ToText()) { ChangedFields = changed };
    }

    /// <summary>比較用的形式：元件名稱、屬性行與子元件，各自排序。</summary>
    public static string Canonical(IcalBlock block, bool visibleOnly = false) =>
        block.Name.ToUpperInvariant() + "{" + string.Join(
            "\n",
            block.Items
                .Where(item => !(visibleOnly && ((item is IcalLine line && line.Is("TRANSP")) || (item is IcalBlock child && child.Is("VALARM")))))
                .Select(item => item is IcalBlock child ? Canonical(child, visibleOnly) : Key((IcalLine)item))
                .OfType<string>()
                .Order(StringComparer.Ordinal)) + "}";

    private static bool TryRead(string? text, out IcalDocument? document)
    {
        document = null;
        if (text is null)
        {
            return true;
        }

        document = text.Length <= CalendarResourceParser.MaxLength ? IcalDocument.Parse(text) : null;
        return document is not null;
    }

    private static bool Same(IcalDocument? a, IcalDocument? b) =>
        a is null || b is null ? a is null && b is null : string.Equals(Canonical(a.Root), Canonical(b.Root), StringComparison.Ordinal);

    /// <summary>屬性行比較用的文字：名稱以大寫，其他照原樣；忽略的屬性為 <see langword="null"/>。</summary>
    private static string? Key(IcalLine line) => Ignored.Contains(line.Name) ? null : line.Name.ToUpperInvariant() + line.Text[line.Segments[0].Length..];

    /// <summary>事件元件的識別：<c>UID</c> 與 <c>RECURRENCE-ID</c> 的行（系列是空的）。</summary>
    private static string Identity(IcalBlock block) =>
        new EventComponent(block).Uid + "\n" + (block.Lines.FirstOrDefault(line => line.Is("RECURRENCE-ID")) is { } id ? Key(id) : string.Empty);

    private static Dictionary<string, IcalBlock> Events(IcalDocument? document)
    {
        Dictionary<string, IcalBlock> events = new(StringComparer.Ordinal);
        foreach (IcalBlock block in document?.Root.Blocks.Where(block => block.Is("VEVENT")) ?? [])
        {
            events.TryAdd(Identity(block), block);
        }

        return events;
    }

    /// <summary>兩份原文中事件不同的欄位；有一份不存在時是全部的欄位。</summary>
    private static IReadOnlyList<CalendarFieldKind> Differences(IcalDocument? a, IcalDocument? b)
    {
        if (a is null || b is null)
        {
            return FieldComparison.All;
        }

        Dictionary<string, IcalBlock> left = Events(a);
        Dictionary<string, IcalBlock> right = Events(b);
        HashSet<CalendarFieldKind> kinds = [];
        foreach (string identity in left.Keys.Union(right.Keys))
        {
            if (!left.TryGetValue(identity, out IcalBlock? one) || !right.TryGetValue(identity, out IcalBlock? two))
            {
                kinds.Add(CalendarFieldKind.Time);
                continue;
            }

            HashSet<string> first = Parts(one);
            HashSet<string> second = Parts(two);
            first.SymmetricExceptWith(second);
            foreach (string part in first)
            {
                if (KindOf(part) is { } kind)
                {
                    kinds.Add(kind);
                }
            }
        }

        return EventUpdates.Ordered(kinds);
    }

    /// <summary>元件的屬性行與子元件（比較用的形式）。</summary>
    private static HashSet<string> Parts(IcalBlock block) =>
        new(block.Items.Select(item => item is IcalBlock child ? Canonical(child) : Key((IcalLine)item)).OfType<string>(), StringComparer.Ordinal);

    private static CalendarFieldKind? KindOf(string part)
    {
        int end = part.IndexOfAny([';', ':', '{']);
        return (end < 0 ? part : part[..end]) switch
        {
            "SUMMARY" => CalendarFieldKind.Summary,
            "LOCATION" => CalendarFieldKind.Location,
            "DESCRIPTION" or "X-ALT-DESC" => CalendarFieldKind.Description,
            "DTSTART" or "DTEND" or "DURATION" or "RECURRENCE-ID" => CalendarFieldKind.Time,
            "TRANSP" => CalendarFieldKind.Transparency,
            "ATTENDEE" or "ORGANIZER" => CalendarFieldKind.Guests,
            "VALARM" => CalendarFieldKind.Alarms,
            "RRULE" or "RDATE" or "EXDATE" or "EXRULE" => CalendarFieldKind.Recurrence,
            _ => null,
        };
    }

    /// <summary>寫入目標的內容之前，依伺服器目前的內容決定每個事件元件的序號與時間戳記。</summary>
    private static void Adjust(IcalDocument target, IcalDocument? current, CalendarEditContext context)
    {
        Dictionary<string, IcalBlock> server = Events(current);
        string stamp = IcalValues.Stamp(context.Now);
        var changes = new BlockChanges();
        for (int index = 0; index < target.Root.Items.Count; index++)
        {
            if (target.Root.Items[index] is not IcalBlock block || !block.Is("VEVENT"))
            {
                continue;
            }

            var component = new EventComponent(block);
            bool organizer = IsOrganizer(target, component.Uid, context);
            if (server.TryGetValue(Identity(block), out IcalBlock? existing))
            {
                if (Canonical(block) == Canonical(existing))
                {
                    target.Root.Items[index] = existing;
                    continue;
                }

                int sequence = new EventComponent(existing).Sequence;
                if (!organizer)
                {
                    changes.SetValue(block, "SEQUENCE", sequence.ToString(CultureInfo.InvariantCulture), visible: false, after: "DTSTAMP");
                    if (existing.Lines.FirstOrDefault(line => line.Is("DTSTAMP"))?.Value is { } serverStamp)
                    {
                        changes.SetValue(block, "DTSTAMP", serverStamp, visible: false, after: "UID");
                    }

                    continue;
                }

                bool visible = Canonical(block, visibleOnly: true) != Canonical(existing, visibleOnly: true);
                Stamp(changes, block, Math.Max(sequence, component.Sequence) + (visible ? 1 : 0), stamp);
            }
            else if (organizer)
            {
                int highest = server.Values.Where(item => new EventComponent(item).Uid == component.Uid).Select(item => new EventComponent(item).Sequence).DefaultIfEmpty(0).Max();
                Stamp(changes, block, Math.Max(highest, component.Sequence) + 1, stamp);
            }
        }
    }

    private static void Stamp(BlockChanges changes, IcalBlock block, int sequence, string stamp)
    {
        changes.SetValue(block, "DTSTAMP", stamp, visible: true, after: "UID");
        changes.SetValue(block, "SEQUENCE", sequence.ToString(CultureInfo.InvariantCulture), visible: true, after: "DTSTAMP");
        if (block.Lines.Any(line => line.Is("LAST-MODIFIED")))
        {
            changes.SetValue(block, "LAST-MODIFIED", stamp, visible: true);
        }
    }

    /// <summary>我是這個事件的主辦人：系列（沒有時第一個元件）沒有主辦人或主辦人是我。</summary>
    private static bool IsOrganizer(IcalDocument document, string? uid, CalendarEditContext context)
    {
        List<EventComponent> components = [.. document.Root.Blocks.Where(block => block.Is("VEVENT")).Select(block => new EventComponent(block)).Where(item => item.Uid == uid)];
        EventComponent main = components.FirstOrDefault(item => !item.HasRecurrenceId) ?? components[0];
        string? organizer = main.First("ORGANIZER")?.Value;
        return string.IsNullOrWhiteSpace(organizer) || EventGuests.IsMe(organizer, context.MyAddresses);
    }
}
