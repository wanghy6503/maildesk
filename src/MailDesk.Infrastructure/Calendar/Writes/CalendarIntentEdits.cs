using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.ICalendar;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>
/// 以原文的編輯器套用一筆意圖：加入行事曆是「邀請 → 新資源 → 設定我的答案」，寫回回覆狀態是「（副本較舊時先以邀請的版本取代）→ 設定我的答案」。
/// 本機的顯示與送出都經過這裡，所以兩者的內容一致；副本是否較舊在每次套用時以當時的副本判斷，不在建立意圖時凍結。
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
    /// 套用一筆意圖：<paramref name="current"/> 是目前的內容（新資源還沒有內容時為 <see langword="null"/>）。
    /// 加入行事曆的意圖遇到已有內容（例如同一個行事曆已有相同 <c>UID</c> 的副本）時改為寫回答案。
    /// </summary>
    public static CalendarEditResult Apply(string kind, CalendarIntentPayload payload, string? current, IReadOnlyList<string> myAddresses) =>
        current is null
            ? kind == CalendarIntentKinds.Add ? Add(payload.Invitation, myAddresses, payload.Answer) : new CalendarEditResult(CalendarEditStatus.Unreadable, null)
            : Answer(current, payload.Invitation, myAddresses, payload.Answer);
}
