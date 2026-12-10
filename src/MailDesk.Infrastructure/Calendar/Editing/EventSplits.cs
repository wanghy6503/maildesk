using System.Globalization;
using System.Text;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 分割系列（這一次及之後）：原系列截止在目標之前，剩下的部分是新的資源與新的 <c>UID</c>。
/// </summary>
internal static class EventSplits
{
    public static CalendarSplitResult Split(string text, CalendarEventUpdate update, string newUid, CalendarEditContext context)
    {
        (EditableResource? resource, CalendarApplyStatus failure) = EditableResource.Load(text, update.Uid, context);
        if (resource is null)
        {
            return new CalendarSplitResult(failure, null, null);
        }

        if (resource.Role == CalendarEventRole.Guest)
        {
            return new CalendarSplitResult(CalendarApplyStatus.ScopeNotAvailable, null, null);
        }

        if (EventUpdates.Prepare(resource, update, out List<CalendarFieldKind> kinds) is { } refused)
        {
            return new CalendarSplitResult(refused, null, null);
        }

        if (!resource.IsRecurring || resource.Rules.Count != 1 || resource.Master!.All("EXRULE").Any() || update.Occurrence is not { } occurrence)
        {
            return new CalendarSplitResult(CalendarApplyStatus.ScopeNotAvailable, null, null);
        }

        // 有 THISANDFUTURE 的例外時不分割（不論改的是什麼欄位）：剩下的部分去掉了較早的範圍例外，那些發生會回到系列原本的時間與欄位；
        // 範圍在目標之後時，它在剩下的部分中也不會跟著時間的改變移動
        if (resource.HasThisAndFuture)
        {
            return new CalendarSplitResult(CalendarApplyStatus.ScopeNotAvailable, null, null);
        }

        if (resource.Target(occurrence) is not { } target)
        {
            return new CalendarSplitResult(IsTruncated(resource, occurrence) ? CalendarApplyStatus.AlreadyApplied : CalendarApplyStatus.NotFound, null, null);
        }

        if (resource.IsFirst(occurrence) != false || !EventUpdates.CanMove(resource, update, kinds))
        {
            return new CalendarSplitResult(CalendarApplyStatus.ScopeNotAvailable, null, null);
        }

        CalendarEventFields current = resource.FieldsOf(target);
        Comparison comparison = EventUpdates.Compare(kinds, update.Seen, current, update.Changed, context.Force);
        if (comparison.Status != CalendarApplyStatus.Applied)
        {
            return new CalendarSplitResult(comparison.Status, null, null) { DivergedFields = EventUpdates.Ordered(comparison.Diverged) };
        }

        if (!EventUpdates.CanWriteAlarms(target, current, comparison.Write))
        {
            return new CalendarSplitResult(CalendarApplyStatus.NotAllowed, null, null);
        }

        CalendarTime slot = target.Occurrence!.Value;
        int? count = null;
        if (RuleValue.Parse(resource.Rules[0].Value ?? string.Empty).Get("COUNT") is { } countText)
        {
            if (!int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int total) || Remaining(resource, slot, total) is not { } remaining)
            {
                return new CalendarSplitResult(CalendarApplyStatus.ScopeNotAvailable, null, null);
            }

            count = remaining;
        }

        if (Remainder(text, update, current, newUid, context, slot, count, comparison.Write) is not { } remainder)
        {
            return new CalendarSplitResult(CalendarApplyStatus.Unreadable, null, null);
        }

        var writer = new EventWriter(resource);
        writer.Truncate(slot);
        return new CalendarSplitResult(CalendarApplyStatus.Applied, writer.Finish(resource.Role), remainder) { ChangedFields = EventUpdates.Ordered(comparison.Write) };
    }

    /// <summary>
    /// 系列已經截止在那一次之前：唯一的規則的 <c>UNTIL</c> 早於那一次，系列的開始也早於它，而且沒有不早於它的加入的日期。
    /// </summary>
    public static bool IsTruncated(EditableResource resource, CalendarTime slot)
    {
        if (resource.Master is null || resource.Rules is not [{ Value: { } value }] || RuleValue.Parse(value).Get("UNTIL") is not { } until)
        {
            return false;
        }

        ComponentTimes series = resource.MasterTimes!;
        TimeOnly seriesTime = TimeOnly.FromDateTime(series.StartWall);
        DateTime wall = series.Form.Wall(slot, seriesTime);
        return RecurrenceRules.UntilOf(until, series.Form, resource.Context.LocalZone) is { } end
            && series.Form.Wall(end, TimeOnly.MaxValue) < wall
            && series.StartWall < wall
            && !resource.Reader.Dates(resource.Master, "RDATE").Any(item => series.Form.Wall(item.Time, seriesTime) >= wall);
    }

    /// <summary>
    /// 剩下的部分的 <c>COUNT</c>：原來的次數減去規則在那一次之前產生的次數（系列的開始算第一次，被排除的也算，加入的日期不算）；
    /// 那一次不是規則產生的（來自加入的日期）時它自己是剩下的部分的第一次，多算一次。展開不完整時為 <see langword="null"/>。
    /// </summary>
    private static int? Remaining(EditableResource resource, CalendarTime slot, int total)
    {
        IcalBlock probe = resource.Master!.Block.Copy();
        probe.Items.RemoveAll(item => item is IcalLine line && (line.Is("RDATE") || line.Is("EXDATE")));
        if (SeriesSlots.Create(resource.Zones, probe, untilZone: resource.Context.LocalZone) is not { } slots
            || slots.Members(SeriesSlots.Key(resource.MasterTimes!.Start), SeriesSlots.Key(slot)) is not { } before)
        {
            return null;
        }

        int remaining = total - before.Count + (slots.Find(slot) is null ? 1 : 0);
        return Math.Max(1, remaining);
    }

    /// <summary>
    /// 剩下的部分的原文：系列的複本從那一次開始、帶著之後的例外與排除，改用新的 <c>UID</c>、序號是 0、時間戳記與建立時間是現在，
    /// 帶上用到的時區定義，再以「所有的發生」套用要寫入的欄位（以目標目前的值 <paramref name="current"/> 為基準）。
    /// </summary>
    private static string? Remainder(string text, CalendarEventUpdate update, CalendarEventFields current, string newUid, CalendarEditContext context, CalendarTime slot, int? count, IReadOnlyCollection<CalendarFieldKind> write)
    {
        (EditableResource? copy, _) = EditableResource.Load(text, update.Uid, context);
        if (copy is null)
        {
            return null;
        }

        var cut = new EventWriter(copy);
        cut.KeepFrom(slot, count);
        string stamp = IcalValues.Stamp(context.Now);
        List<IcalBlock> events = [.. copy.Root.Blocks.Where(block => block.Is("VEVENT") && new EventComponent(block).Uid == update.Uid)];
        var fresh = new BlockChanges();
        foreach (IcalBlock block in events)
        {
            fresh.SetValue(block, "UID", IcalValues.Escape(newUid), visible: true);
            fresh.SetValue(block, "DTSTAMP", stamp, visible: true, after: "UID");
            fresh.SetValue(block, "CREATED", stamp, visible: true, after: "DTSTAMP");
            fresh.SetValue(block, "SEQUENCE", "0", visible: true, after: "CREATED");
            if (block.Lines.Any(line => line.Is("LAST-MODIFIED")))
            {
                fresh.SetValue(block, "LAST-MODIFIED", stamp, visible: true);
            }
        }

        HashSet<string> used = new(events.SelectMany(block => block.AllLines).SelectMany(line => line.ParameterValues("TZID")).Select(TimeZoneNames.Normalize), StringComparer.Ordinal);
        var output = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:");
        output.Append(CalendarEventEditor.ProductId).Append("\r\nCALSCALE:GREGORIAN\r\n");
        foreach (IcalBlock zone in copy.Root.Blocks.Where(block => block.Is("VTIMEZONE") && block.Lines.FirstOrDefault(line => line.Is("TZID"))?.Value is { } id && used.Contains(TimeZoneNames.Normalize(id))))
        {
            zone.WriteTo(output);
        }

        foreach (IcalBlock block in events)
        {
            block.WriteTo(output);
        }

        output.Append("END:VCALENDAR\r\n");
        (EditableResource? remainder, _) = EditableResource.Load(output.ToString(), newUid, context);
        if (remainder?.Target(slot) is not { } target)
        {
            return null;
        }

        var writer = new EventWriter(remainder);
        foreach (IcalLine line in remainder.Root.Blocks.Where(block => block.Is("VEVENT")).SelectMany(block => block.Lines))
        {
            foreach (string zone in line.Segments.Skip(1).Where(segment => string.Equals(IcalLine.ParameterName(segment), "TZID", StringComparison.OrdinalIgnoreCase)))
            {
                if (TimeForm.ForParameter(zone[(zone.IndexOf('=', StringComparison.Ordinal) + 1)..], remainder.Reader.Zones) is { } form && remainder.MasterTimes is { } times)
                {
                    writer.Track(form, times.StartWall);
                }
            }
        }

        CalendarFieldKind[] others = [.. write.Where(kind => kind is not (CalendarFieldKind.Time or CalendarFieldKind.Recurrence))];
        EventUpdates.ApplyToSeries(writer, target, write, others, current, update.Changed, GuestDiff.Between(current.Guests, update.Changed.Guests));
        return writer.Finish(remainder.Role, stamp: false);
    }
}
