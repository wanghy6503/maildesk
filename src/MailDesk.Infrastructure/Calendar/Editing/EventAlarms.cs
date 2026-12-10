using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;
using IcalDuration = Ical.Net.DataTypes.Duration;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>一個元件的提醒：可以表示的提醒、是否全部可以表示，以及修改時要換掉的提醒區塊。</summary>
/// <param name="Alarms">可以表示的提醒，依時間先後、不重複。</param>
/// <param name="Editable">每個提醒都可以表示（沒有提醒時也是）。</param>
/// <param name="Replaceable">修改提醒時去掉的區塊：可以表示的提醒與沒有動作的佔位。</param>
internal sealed record AlarmState(IReadOnlyList<CalendarAlarm> Alarms, bool Editable, IReadOnlyList<IcalBlock> Replaceable);

/// <summary>
/// 提醒（<c>VALARM</c>）的讀寫。可以表示的提醒：動作是顯示或音效，觸發是相對開始（沒有相對結束）的時間長度，沒有重複；
/// 時間長度在開始前四週到開始之間（全天的事件也可以是當天之內的正值，例如當天上午 9 點）。沒有動作的提醒是佔位，不算提醒。
/// </summary>
internal static class EventAlarms
{
    /// <summary>提醒佔位的觸發時間：常見的寫法，代表「沒有提醒」的固定時刻。</summary>
    private const string PlaceholderTrigger = "19760401T005545Z";

    /// <summary>可以表示的最早的提醒：開始前四週。</summary>
    private static readonly TimeSpan Earliest = TimeSpan.FromDays(-28);

    public static AlarmState Read(IcalBlock component, bool allDay)
    {
        List<CalendarAlarm> alarms = [];
        List<IcalBlock> replaceable = [];
        bool editable = true;
        foreach (IcalBlock alarm in component.Blocks.Where(block => block.Is("VALARM")))
        {
            switch (Classify(alarm, allDay))
            {
                case { } offset:
                    alarms.Add(new CalendarAlarm(offset));
                    replaceable.Add(alarm);
                    break;
                case null when IsPlaceholder(alarm):
                    replaceable.Add(alarm);
                    break;
                default:
                    editable = false;
                    break;
            }
        }

        return new AlarmState([.. alarms.Distinct().OrderBy(alarm => alarm.Offset)], editable, replaceable);
    }

    /// <summary>提醒可以表示（數量以外的條件）：在可以表示的時間範圍內。</summary>
    public static bool IsRepresentable(CalendarAlarm alarm, bool allDay) =>
        alarm.Offset >= Earliest && (allDay ? alarm.Offset < TimeSpan.FromDays(1) : alarm.Offset <= TimeSpan.Zero);

    /// <summary>
    /// 換掉元件的可以表示的提醒與佔位，寫入新的提醒（顯示、說明、觸發）；沒有提醒而 <paramref name="placeholder"/> 時寫入一個佔位。
    /// 新的區塊放在第一個被換掉的區塊的位置，沒有時放在元件的最後；不能表示的提醒不變。
    /// </summary>
    public static void Replace(IcalBlock component, AlarmState current, IReadOnlyList<CalendarAlarm> alarms, bool placeholder, BlockChanges changes)
    {
        HashSet<IcalBlock> removed = new(current.Replaceable, ReferenceEqualityComparer.Instance);
        int at = component.Items.FindIndex(item => item is IcalBlock block && removed.Contains(block));
        for (int index = component.Items.Count - 1; index >= 0; index--)
        {
            if (component.Items[index] is IcalBlock block && removed.Contains(block))
            {
                changes.RemoveAt(component, index, visible: false);
            }
        }

        at = at < 0 ? component.Items.Count : Math.Min(at, component.Items.Count);
        List<IcalBlock> added = [.. alarms.Distinct().OrderBy(alarm => alarm.Offset).Select(Block)];
        if (added.Count == 0 && placeholder)
        {
            added.Add(Placeholder());
        }

        foreach (IcalBlock block in added)
        {
            changes.Insert(component, at++, block, visible: false);
        }
    }

    /// <summary>新事件的提醒區塊（與 <see cref="Replace"/> 相同的寫法）。</summary>
    public static IEnumerable<IcalBlock> Blocks(IReadOnlyList<CalendarAlarm> alarms, bool placeholder)
    {
        List<IcalBlock> blocks = [.. alarms.Distinct().OrderBy(alarm => alarm.Offset).Select(Block)];
        if (blocks.Count == 0 && placeholder)
        {
            blocks.Add(Placeholder());
        }

        return blocks;
    }

    /// <summary>可以表示的提醒的觸發時間；不能表示時為 <see langword="null"/>。</summary>
    private static TimeSpan? Classify(IcalBlock alarm, bool allDay)
    {
        string? action = alarm.Lines.FirstOrDefault(line => line.Is("ACTION"))?.Value?.Trim();
        if (action is null || !(action.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase) || action.Equals("AUDIO", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        List<IcalLine> triggers = [.. alarm.Lines.Where(line => line.Is("TRIGGER"))];
        if (triggers is not [{ Value: { } value } trigger]
            || alarm.Lines.Any(line => line.Is("REPEAT"))
            || trigger.ParameterValues("VALUE").Any(kind => !kind.Trim().Equals("DURATION", StringComparison.OrdinalIgnoreCase))
            || trigger.ParameterValues("RELATED").Any(related => !related.Trim().Equals("START", StringComparison.OrdinalIgnoreCase))
            || IcalDuration.Parse(value.Trim()) is not { } duration)
        {
            return null;
        }

        var alarmTime = new CalendarAlarm(duration.ToTimeSpanUnspecified());
        return IsRepresentable(alarmTime, allDay) ? alarmTime.Offset : null;
    }

    private static bool IsPlaceholder(IcalBlock alarm) =>
        alarm.Lines.FirstOrDefault(line => line.Is("ACTION"))?.Value?.Trim().Equals("NONE", StringComparison.OrdinalIgnoreCase) == true;

    private static IcalBlock Block(CalendarAlarm alarm) => Component(
        "VALARM",
        IcalLine.Compose(["ACTION"], "DISPLAY"),
        IcalLine.Compose(["DESCRIPTION"], "Reminder"),
        IcalLine.Compose(["TRIGGER"], IcalValues.Nominal(alarm.Offset)));

    private static IcalBlock Placeholder() => Component(
        "VALARM",
        IcalLine.Compose(["ACTION"], "NONE"),
        IcalLine.Compose(["TRIGGER", "VALUE=DATE-TIME"], PlaceholderTrigger));

    /// <summary>一個新的元件區塊。</summary>
    public static IcalBlock Component(string name, params IcalNode[] items)
    {
        var block = new IcalBlock(name, IcalLine.Compose(["BEGIN"], name)) { End = IcalLine.Compose(["END"], name) };
        block.Items.AddRange(items);
        return block;
    }
}
