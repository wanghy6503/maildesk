using MailDesk.Core.Calendar;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>範圍的詢問可以提供的選項，以及選項受限的原因。</summary>
/// <param name="Options">可以選的範圍，依「只有這一次」、「這一次及之後」、「所有的發生」的順序；空的時候這次修改不能儲存。</param>
/// <param name="Reason">選項受限的原因（給使用者看的文字）；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarScopeChoice(IReadOnlyList<CalendarEditScope> Options, string? Reason);

/// <summary>
/// 重複的事件在儲存與刪除時可以選的範圍。規則：系列的第一次沒有「這一次及之後」（等於所有的發生）；不能分割
/// （<see cref="EditableCalendarEvent.CanSplit"/> 為否，例如來賓或多個規則）時沒有「這一次及之後」；改變重複規則時沒有「只有這一次」；
/// 規則不能整體移到其他日期（<see cref="EditableCalendarEvent.CanMoveSeriesDates"/> 為否）而開始的日期改變時只有「只有這一次」並說明原因；
/// 系列從某一次起另外改過時間（<see cref="EditableCalendarEvent.SeriesTimesLocked"/>）時，修改一律沒有「這一次及之後」，
/// 時間改變（移動或改長度）時也沒有「所有的發生」；這一次是那個範圍的起點（<see cref="EditableCalendarEvent.ThisOccurrenceLocked"/>）時，
/// 修改與刪除都沒有「只有這一次」。沒有任何範圍可以用時說明原因，不能儲存。拖曳與鍵盤的移動也可以使用這裡的規則。
/// </summary>
public static class CalendarScopeChoices
{
    /// <summary>儲存修改時的選項。</summary>
    /// <param name="target">要修改的事件（重複事件的那一次）。</param>
    /// <param name="ruleChanged">修改包含重複規則。</param>
    /// <param name="dateChanged">開始的日期改變了（在事件的時區中）。</param>
    /// <param name="timeChanged">時間改變了：開始、結束、全天或時區（日期改變時一定是）。</param>
    public static CalendarScopeChoice ForSave(EditableCalendarEvent target, bool ruleChanged, bool dateChanged, bool timeChanged = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.IsRecurring)
        {
            return new([CalendarEditScope.AllOccurrences], null);
        }

        List<CalendarEditScope> options = Available(target);
        if (ruleChanged || target.ThisOccurrenceLocked)
        {
            // 範圍的起點：只有這一次寫入的是範圍本身，任何欄位都會帶到之後的發生
            options.Remove(CalendarEditScope.ThisOccurrence);
        }

        if (target.SeriesTimesLocked)
        {
            // 分割會去掉較早的範圍，剩下的部分回到系列原本的時間：不論改什麼都不分割
            options.Remove(CalendarEditScope.ThisAndFollowing);
        }

        // 規則有不能輪轉的部分而日期改變，或系列從某一次起另外改過時間而時間改變：整個系列不能一起移動，只剩只有這一次
        bool datesLocked = dateChanged && !target.CanMoveSeriesDates;
        bool timesLocked = (timeChanged || dateChanged) && target.SeriesTimesLocked;
        if (datesLocked || timesLocked)
        {
            options.Remove(CalendarEditScope.ThisAndFollowing);
            options.Remove(CalendarEditScope.AllOccurrences);
        }

        string? reason = options.Count == 0
            ? (target.ThisOccurrenceLocked ? "Scope.RangeStartNoOption" : datesLocked ? "Scope.NoOption" : "Scope.TimesLockedNoOption")
            : target.ThisOccurrenceLocked && !ruleChanged ? "Scope.RangeStart"
            : datesLocked ? "Scope.DatesLocked"
            : timesLocked ? "Scope.TimesLocked"
            : null;
        return new(options, reason is null ? null : CalendarEditingStrings.Get(reason));
    }

    /// <summary>刪除時的選項：來賓只能移除整個事件；範圍的起點不能只刪除這一次（之後的發生會回到原本的時間）。</summary>
    public static CalendarScopeChoice ForDelete(EditableCalendarEvent target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.IsRecurring || target.Role == CalendarEventRole.Guest)
        {
            return new([CalendarEditScope.AllOccurrences], null);
        }

        List<CalendarEditScope> options = Available(target);
        if (!target.ThisOccurrenceLocked)
        {
            return new(options, null);
        }

        options.Remove(CalendarEditScope.ThisOccurrence);
        return new(options, CalendarEditingStrings.Get("Scope.RangeStartDelete"));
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
