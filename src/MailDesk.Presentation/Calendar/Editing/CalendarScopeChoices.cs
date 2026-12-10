using MailDesk.Core.Calendar;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>範圍的詢問可以提供的選項，以及選項受限的原因。</summary>
/// <param name="Options">可以選的範圍，依「只有這一次」、「這一次及之後」、「所有的發生」的順序；空的時候這次修改不能儲存。</param>
/// <param name="Reason">選項受限的原因（給使用者看的文字）；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarScopeChoice(IReadOnlyList<CalendarEditScope> Options, string? Reason);

/// <summary>
/// 重複的事件在儲存與刪除時可以選的範圍。規則：系列的第一次沒有「這一次及之後」（等於所有的發生）；不能分割
/// （<see cref="EditableCalendarEvent.CanSplit"/> 為否，例如來賓或多個規則）時沒有「這一次及之後」；改變重複規則時沒有「只有這一次」；
/// 規則不能整體移到其他日期（<see cref="EditableCalendarEvent.CanMoveSeriesDates"/> 為否）而開始的日期改變時只有「只有這一次」並說明原因。
/// 拖曳與鍵盤的移動也可以使用這裡的規則。
/// </summary>
public static class CalendarScopeChoices
{
    /// <summary>儲存修改時的選項。</summary>
    /// <param name="target">要修改的事件（重複事件的那一次）。</param>
    /// <param name="ruleChanged">修改包含重複規則。</param>
    /// <param name="dateChanged">開始的日期改變了（在事件的時區中）。</param>
    public static CalendarScopeChoice ForSave(EditableCalendarEvent target, bool ruleChanged, bool dateChanged)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.IsRecurring)
        {
            return new([CalendarEditScope.AllOccurrences], null);
        }

        List<CalendarEditScope> options = Available(target);
        if (ruleChanged)
        {
            options.Remove(CalendarEditScope.ThisOccurrence);
        }

        if (dateChanged && !target.CanMoveSeriesDates)
        {
            // 規則有不能輪轉的部分：整個系列不能移到其他日期，只能修改這一次；同時改變規則時沒有任何一個範圍可以用
            return ruleChanged
                ? new([], CalendarEditingStrings.Get("Scope.NoOption"))
                : new([CalendarEditScope.ThisOccurrence], CalendarEditingStrings.Get("Scope.DatesLocked"));
        }

        return new(options, null);
    }

    /// <summary>刪除時的選項：來賓只能移除整個事件。</summary>
    public static CalendarScopeChoice ForDelete(EditableCalendarEvent target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return !target.IsRecurring || target.Role == CalendarEventRole.Guest
            ? new([CalendarEditScope.AllOccurrences], null)
            : new(Available(target), null);
    }

    private static List<CalendarEditScope> Available(EditableCalendarEvent target)
    {
        List<CalendarEditScope> options = [CalendarEditScope.ThisOccurrence];
        if (target.CanSplit && !target.IsFirstOccurrence && target.Role == CalendarEventRole.Organizer)
        {
            options.Add(CalendarEditScope.ThisAndFollowing);
        }

        options.Add(CalendarEditScope.AllOccurrences);
        return options;
    }
}
