using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;

// 架構規則的正例：只使用讀取成員的型別，偵測邏輯不得把它們當成違規。

namespace MailDesk.Architecture.Tests.SideEffectSamples.Allowed;

/// <summary>只使用稍後處理與聯絡人的讀取方法。</summary>
public sealed class ReadsSnoozeAndContacts(ISnoozeService snooze, IContactBook contacts)
{
    public Task<ThreadSnooze?> SnoozedAsync(ThreadId thread) => snooze.GetAsync(thread, CancellationToken.None);

    public Task<IReadOnlyList<ContactSummary>> ContactsAsync() => contacts.ListAsync(string.Empty, includeHidden: false);
}
