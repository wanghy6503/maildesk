using System.Text.Json;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>
/// 套用意圖需要的情境：加入行事曆與寫回回覆狀態以帳號的身分找出「我」；事件的編輯另以引擎的情境判斷角色
/// （帳號的身分加上行事曆使用者位址、主辦人、行事曆是否可寫入、提醒的上限與佔位）。時刻與是否強制取自每一筆意圖。
/// </summary>
/// <param name="Identities">帳號的身分的位址（帳號本身的位址在最前面）。</param>
/// <param name="Editing">事件編輯的情境；它的 <see cref="CalendarEditContext.Now"/> 與 <see cref="CalendarEditContext.Force"/> 由每一筆意圖取代。</param>
public sealed record CalendarIntentContext(IReadOnlyList<string> Identities, CalendarEditContext Editing)
{
    /// <summary>一筆意圖的引擎情境：建立意圖的時刻與是否強制。</summary>
    public CalendarEditContext For(DateTimeOffset now, bool force) => Editing with { Now = now, Force = force };
}

/// <summary>投影一筆意圖的結果：沒有改變、新的內容，或資源在本機刪除。</summary>
internal readonly record struct ProjectionStep(ProjectionOutcome Outcome, string? Text = null)
{
    public static ProjectionStep Unchanged { get; } = new(ProjectionOutcome.Unchanged);

    public static ProjectionStep Deleted { get; } = new(ProjectionOutcome.Deleted);

    public static ProjectionStep With(string text) => new(ProjectionOutcome.Text, text);
}

/// <summary>投影的結果種類。</summary>
internal enum ProjectionOutcome
{
    Unchanged,
    Text,
    Deleted,
}

/// <summary>
/// 以原文的編輯器與事件編輯的引擎套用一筆意圖，依種類明確分派：加入行事曆是「邀請 → 新資源 → 設定我的答案」，寫回回覆狀態是
/// 「（副本較舊時先以邀請的版本取代）→ 設定我的答案」；建立是意圖中的原文；修改、刪除、分割與復原經過引擎的三種結果，
/// 已分歧、目標不存在或無法套用時不投影。本機的顯示與送出都經過這裡，所以兩者的內容一致。
/// </summary>
internal static class CalendarIntentEdits
{
    /// <summary>加入行事曆的新資源的內容。</summary>
    public static CalendarEditResult Add(string invitation, IReadOnlyList<string> myAddresses, InviteAnswer answer)
    {
        CalendarEditResult created = CalendarResourceEditor.ForNewResource(invitation);
        return created is { Status: CalendarEditStatus.Edited, Text: { } text }
            ? CalendarResourceEditor.SetMyAnswer(text, invitation, myAddresses, answer)
            : created;
    }

    /// <summary>在副本上寫入我的答案；副本比邀請舊時先以邀請的版本取代對應的元件。</summary>
    public static CalendarEditResult Answer(string copy, string invitation, IReadOnlyList<string> myAddresses, InviteAnswer answer)
    {
        string text = copy;
        if (CalendarCopyFreshness.IsOutdated(copy, invitation, myAddresses))
        {
            CalendarEditResult replaced = CalendarResourceEditor.ReplaceWithInvitation(copy, invitation);
            if (replaced is not { Status: CalendarEditStatus.Edited, Text: { } newer })
            {
                return replaced;
            }

            text = newer;
        }

        return CalendarResourceEditor.SetMyAnswer(text, invitation, myAddresses, answer);
    }

    /// <summary>
    /// 投影一筆意圖：<paramref name="current"/> 是目前的內容（資源不在伺服器或已在本機刪除時為 <see langword="null"/>），
    /// <paramref name="resource"/> 是要投影的資源（分割同時涉及原系列與剩下的部分）。內容無法讀取的意圖不投影（送出時列入需要處理）。
    /// </summary>
    public static ProjectionStep Project(StoredChange change, CalendarResourceId resource, string? current, CalendarIntentContext context)
    {
        try
        {
            return change.Kind switch
            {
                CalendarIntentKinds.Add => AddStep(CalendarIntentPayload.Parse(change.Payload), current, context),
                CalendarIntentKinds.Answer => AnswerStep(CalendarIntentPayload.Parse(change.Payload), current, context),
                CalendarIntentKinds.Create => current is null ? ProjectionStep.With(CalendarEditIntents.ReadCreate(change.Payload).Text) : ProjectionStep.Unchanged,
                CalendarIntentKinds.Edit => EditStep(CalendarEditIntents.ReadEdit(change.Payload), current, context),
                CalendarIntentKinds.Delete => DeleteStep(CalendarEditIntents.ReadDelete(change.Payload), current, context),
                CalendarIntentKinds.Split => SplitStep(change, CalendarEditIntents.ReadSplit(change.Payload), resource, current, context),
                CalendarIntentKinds.Restore => RestoreStep(change, CalendarEditIntents.ReadRestore(change.Payload), resource, current, context),
                CalendarIntentKinds.Cancel => CancelStep(CalendarEditIntents.ReadCancel(change.Payload), current, context),
                _ => ProjectionStep.Unchanged,
            };
        }
        catch (JsonException)
        {
            return ProjectionStep.Unchanged;
        }
    }

    /// <summary>
    /// 加入行事曆：新資源還沒有內容時以邀請建立；已經有內容（寫入成功而讀不回來，同步之後取得伺服器的版本）時在它上面寫入答案。
    /// </summary>
    private static ProjectionStep AddStep(CalendarIntentPayload payload, string? current, CalendarIntentContext context) =>
        Edited(current is null ? Add(payload.Invitation, context.Identities, payload.Answer) : Answer(current, payload.Invitation, context.Identities, payload.Answer));

    /// <summary>寫回回覆狀態：只在副本有內容時。</summary>
    private static ProjectionStep AnswerStep(CalendarIntentPayload payload, string? current, CalendarIntentContext context) =>
        current is null ? ProjectionStep.Unchanged : Edited(Answer(current, payload.Invitation, context.Identities, payload.Answer));

    private static ProjectionStep Edited(CalendarEditResult result) =>
        result is { Status: CalendarEditStatus.Edited, Text: { } text } ? ProjectionStep.With(text) : ProjectionStep.Unchanged;

    private static ProjectionStep EditStep(CalendarEditIntent intent, string? current, CalendarIntentContext context) =>
        current is null ? ProjectionStep.Unchanged : Applied(CalendarEventEditor.Update(current, intent.Update, context.For(intent.Now, intent.Force)));

    private static ProjectionStep DeleteStep(CalendarDeleteIntent intent, string? current, CalendarIntentContext context) =>
        current is null
            ? ProjectionStep.Unchanged
            : Applied(CalendarEventEditor.Delete(current, intent.Uid, intent.Occurrence, intent.Scope, intent.Seen, context.For(intent.Now, intent.Force)));

    /// <summary>
    /// 分割：原系列是截止之後的內容；剩下的部分在建立之前（第一步還沒有完成、伺服器上還沒有它）是建立意圖時的原文，建立之後是伺服器的版本。
    /// </summary>
    private static ProjectionStep SplitStep(StoredChange change, CalendarSplitIntent intent, CalendarResourceId resource, string? current, CalendarIntentContext context)
    {
        if (change.RelatedResource == resource)
        {
            return change.Step == 0 && current is null ? ProjectionStep.With(intent.Remainder) : ProjectionStep.Unchanged;
        }

        if (current is null)
        {
            return ProjectionStep.Unchanged;
        }

        CalendarSplitResult split = CalendarEventEditor.Split(current, intent.Update, intent.NewUid, context.For(intent.Now, intent.Force));
        return split is { Status: CalendarApplyStatus.Applied, Original: { } original } ? ProjectionStep.With(original) : ProjectionStep.Unchanged;
    }

    /// <summary>
    /// 復原：兩個資源的復原在相關的資源上是第二個資源的部分。強制時不比較預期的內容（以目前的內容當作預期），直接寫入目標的內容。
    /// 兩個部分在送出之前都投影，所以本機同時看到恢復與刪除；列入需要處理時兩者都不投影，本機回到伺服器的版本。
    /// </summary>
    private static ProjectionStep RestoreStep(StoredChange change, CalendarRestoreIntent intent, CalendarResourceId resource, string? current, CalendarIntentContext context)
    {
        CalendarRestorePart part = change.RelatedResource == resource && intent.Then is { } then ? then : intent.First;
        return Applied(CalendarEventEditor.Restore(current, intent.Force ? current : part.Expected, part.Target, context.For(intent.Now, intent.Force)));
    }

    /// <summary>移除被取消的事件：不比較、不改序號與時間戳記。</summary>
    private static ProjectionStep CancelStep(CalendarCancelIntent intent, string? current, CalendarIntentContext context) =>
        current is null ? ProjectionStep.Unchanged : Applied(CalendarEventEditor.ApplyCancellation(current, intent.Uid, intent.Occurrence, context.For(intent.Now, force: false)));

    private static ProjectionStep Applied(CalendarApplyResult result) => result switch
    {
        { Status: CalendarApplyStatus.Applied, DeletesResource: true } => ProjectionStep.Deleted,
        { Status: CalendarApplyStatus.Applied, Text: { } text } => ProjectionStep.With(text),
        _ => ProjectionStep.Unchanged,
    };
}
