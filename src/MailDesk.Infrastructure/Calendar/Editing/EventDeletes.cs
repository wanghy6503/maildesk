using MailDesk.Core.Calendar;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>刪除事件、那一次或那一次及之後，以及收到取消時從來賓的副本移除。</summary>
internal static class EventDeletes
{
    public static CalendarApplyResult Delete(string text, string uid, CalendarTime? occurrence, CalendarEditScope scope, CalendarEventFields seen, CalendarEditContext context)
    {
        (EditableResource? resource, CalendarApplyStatus failure) = EditableResource.Load(text, uid, context);
        if (resource is null)
        {
            // 要刪除的事件已經不在資源中：與伺服器回答資源不存在一樣，刪除已經完成
            return new CalendarApplyResult(failure == CalendarApplyStatus.NotFound ? CalendarApplyStatus.AlreadyApplied : failure);
        }

        if (resource.IsRecurring && resource.Slots is null)
        {
            return new CalendarApplyResult(CalendarApplyStatus.Unreadable);
        }

        if (resource.Role == CalendarEventRole.ReadOnly)
        {
            return new CalendarApplyResult(CalendarApplyStatus.NotAllowed);
        }

        CalendarEditScope effective = resource.IsRecurring ? scope : CalendarEditScope.AllOccurrences;
        if (resource.Role == CalendarEventRole.Guest && effective != CalendarEditScope.AllOccurrences)
        {
            return new CalendarApplyResult(CalendarApplyStatus.ScopeNotAvailable);
        }

        if (effective == CalendarEditScope.AllOccurrences)
        {
            if (!context.Force)
            {
                if (resource.Target(occurrence) is not { } whole)
                {
                    return new CalendarApplyResult(CalendarApplyStatus.NotFound);
                }

                if (Diverged(resource, whole, seen) is { Count: > 0 } fields)
                {
                    return new CalendarApplyResult(CalendarApplyStatus.Diverged) { DivergedFields = fields };
                }
            }

            return Whole(resource);
        }

        if (occurrence is not { } slot
            || (effective == CalendarEditScope.ThisAndFollowing && (resource.Rules.Count != 1 || resource.Master!.All("EXRULE").Any())))
        {
            return new CalendarApplyResult(CalendarApplyStatus.ScopeNotAvailable);
        }

        if (resource.Target(slot) is not { } target)
        {
            return new CalendarApplyResult(effective == CalendarEditScope.ThisOccurrence || EventSplits.IsTruncated(resource, slot) ? CalendarApplyStatus.AlreadyApplied : CalendarApplyStatus.NotFound);
        }

        if (effective == CalendarEditScope.ThisAndFollowing && resource.IsFirst(slot) != false)
        {
            return new CalendarApplyResult(CalendarApplyStatus.ScopeNotAvailable);
        }

        // 範圍的起點：只刪除這一次會去掉 THISANDFUTURE 的例外本身，之後的發生回到系列原本的時間與欄位。
        // 截止（這一次及之後）連同範圍一起去掉，結果正確，不受影響
        if (effective == CalendarEditScope.ThisOccurrence && EditableResource.StartsRange(target))
        {
            return new CalendarApplyResult(CalendarApplyStatus.ScopeNotAvailable);
        }

        if (!context.Force && Diverged(resource, target, seen) is { Count: > 0 } diverged)
        {
            return new CalendarApplyResult(CalendarApplyStatus.Diverged) { DivergedFields = diverged };
        }

        var writer = new EventWriter(resource);
        if (effective == CalendarEditScope.ThisOccurrence)
        {
            writer.Exclude(target.Occurrence!.Value);
        }
        else
        {
            writer.Truncate(target.Occurrence!.Value);
        }

        return new CalendarApplyResult(CalendarApplyStatus.Applied, writer.Finish(resource.Role));
    }

    /// <summary>
    /// 收到取消時從來賓的副本移除：整個事件或某一次，不比較、不改序號與時間戳記。
    /// </summary>
    public static CalendarApplyResult Cancel(string text, string uid, CalendarTime? occurrence, CalendarEditContext context)
    {
        (EditableResource? resource, CalendarApplyStatus failure) = EditableResource.Load(text, uid, context);
        if (resource is null)
        {
            return new CalendarApplyResult(failure == CalendarApplyStatus.NotFound ? CalendarApplyStatus.AlreadyApplied : failure);
        }

        if (resource.Role != CalendarEventRole.Guest)
        {
            return new CalendarApplyResult(CalendarApplyStatus.NotAllowed);
        }

        if (occurrence is not { } slot || (resource.Master is not null && !resource.IsRecurring))
        {
            return Whole(resource);
        }

        if (resource.Master is null)
        {
            if (resource.ExceptionAt(slot) is not { } orphan)
            {
                return new CalendarApplyResult(CalendarApplyStatus.AlreadyApplied);
            }

            if (resource.Exceptions.Count == 1)
            {
                return Whole(resource);
            }

            resource.Root.Items.Remove(orphan.Block);
            return new CalendarApplyResult(CalendarApplyStatus.Applied, resource.Document.ToText());
        }

        if (resource.Slots is null)
        {
            return new CalendarApplyResult(CalendarApplyStatus.Unreadable);
        }

        if (resource.Target(slot) is not { } target)
        {
            return new CalendarApplyResult(CalendarApplyStatus.AlreadyApplied);
        }

        var writer = new EventWriter(resource);
        writer.Exclude(target.Occurrence!.Value);
        return new CalendarApplyResult(CalendarApplyStatus.Applied, writer.Finish(resource.Role));
    }

    /// <summary>
    /// 刪除整個事件：資源中沒有其他內容時刪除資源；還有其他事件或元件時只去掉這個 <c>UID</c> 的事件（刪除資源會一併刪掉它們）。
    /// </summary>
    private static CalendarApplyResult Whole(EditableResource resource)
    {
        bool others = resource.Root.Blocks.Any(block => !block.Is("VTIMEZONE") && !(block.Is("VEVENT") && new EventComponent(block).Uid == resource.Uid));
        if (!others)
        {
            return new CalendarApplyResult(CalendarApplyStatus.Applied) { DeletesResource = true };
        }

        resource.Root.Items.RemoveAll(item => item is ICalendar.IcalBlock block && block.Is("VEVENT") && new EventComponent(block).Uid == resource.Uid);
        return new CalendarApplyResult(CalendarApplyStatus.Applied, resource.Document.ToText());
    }

    /// <summary>目標目前的值與看到的值不同的欄位。</summary>
    private static List<CalendarFieldKind> Diverged(EditableResource resource, EventTarget target, CalendarEventFields seen) =>
        FieldComparison.Differences(resource.FieldsOf(target), seen);
}
