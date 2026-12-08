using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Accounts;
using MailDesk.Presentation.Tests.Contacts;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Attention;

/// <summary>
/// 通訊錄與行事曆同步的需要處理：無法同步與需要重新登入的帳號、在伺服器消失的通訊錄，以及需要處理的變更的再試、放棄與重新建立。
/// </summary>
public sealed class SyncAttentionSourceTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly AttentionService _attention = new(new InMemorySettingsStore(), new TestClock());
    private readonly FakeContactSync _contacts = new();
    private readonly FakeCalendarSync _calendar = new();
    private readonly FakeDirectory _directory = new();
    private readonly RecordingConfirmationPresenter _dialogs = new();
    private readonly List<AccountId> _opened = [];
    private readonly List<Exception> _failures = [];
    private readonly ContactSyncAttentionSource _contactSource;
    private readonly CalendarSyncAttentionSource _calendarSource;

    public SyncAttentionSourceTests()
    {
        var confirmations = new ConfirmationService(_dialogs);
        _contactSource = new ContactSyncAttentionSource(_attention, _contacts, _directory, _opened.Add, () => confirmations, new TestClock(), new InlineSynchronizationContext(), _failures.Add);
        _calendarSource = new CalendarSyncAttentionSource(_attention, _calendar, _directory, _opened.Add, new TestClock(), new InlineSynchronizationContext(), _failures.Add);
    }

    [Fact]
    public async Task An_account_whose_address_books_cannot_sync_is_an_item_whose_action_syncs_now()
    {
        _contactSource.Start();
        await _contactSource.CurrentLoad;
        _contacts.Publish(new ContactSyncStatus(Mail.Work, ContactSyncState.Retrying) { Failure = ContactSyncFailure.Unreachable });
        Assert.Equal(0, _attention.Count);

        _contacts.Publish(new ContactSyncStatus(Mail.Work, ContactSyncState.Failed) { Failure = ContactSyncFailure.CertificateUntrusted, NeedsAttention = true });
        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal(("contacts.sync:1", "青嶼科技", "通訊錄無法同步：伺服器的憑證不受信任。"), (item.Key, item.Title, item.Description));
        Assert.False(item.CanDismiss);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal(["SyncNow 1"], _contacts.Calls);

        _contacts.Publish(new ContactSyncStatus(Mail.Work, ContactSyncState.NeedsSignIn));
        item = Assert.Single(_attention.Items);
        Assert.Equal(("通訊錄需要重新登入才能同步。", "開啟帳號設定"), (item.Description, item.PrimaryAction.Label));
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal([Mail.Work], _opened);

        _contacts.Publish(new ContactSyncStatus(Mail.Work, ContactSyncState.Synced));
        Assert.Equal(0, _attention.Count);
    }

    [Fact]
    public async Task A_removed_address_book_is_an_item_until_it_is_acknowledged()
    {
        _contactSource.Start();
        await _contactSource.CurrentLoad;

        _contacts.Publish(new ContactSyncStatus(Mail.Personal, ContactSyncState.Synced)
        {
            RemovedAddressBooks = [new RemovedAddressBook("家人", 2, FixedTimeProvider.Thursday)],
        });

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal(("contacts.removed:2", "個人信箱"), (item.Key, item.Title));
        Assert.Equal("通訊錄「家人」已在伺服器刪除，它還沒送出的 2 項修改已捨棄。", item.Description);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal(["Acknowledge 2"], _contacts.Calls);
    }

    [Fact]
    public async Task A_conflicting_change_can_be_retried_or_given_up_and_a_deleted_contact_recreated()
    {
        _contacts.Problems.Add(new ContactChangeProblem(new ContactChangeId(7), Mail.Work, new AddressBookId(2), ContactChangeProblemKind.Conflict, "Amy", FixedTimeProvider.Thursday) { Contact = new ContactId(3) });
        _contacts.Problems.Add(new ContactChangeProblem(new ContactChangeId(8), Mail.Work, new AddressBookId(2), ContactChangeProblemKind.DeletedOnServer, "Bob", FixedTimeProvider.Thursday) { CanRecreate = true });
        _contacts.Problems.Add(new ContactChangeProblem(new ContactChangeId(9), Mail.Work, new AddressBookId(2), ContactChangeProblemKind.Rejected, "家人", FixedTimeProvider.Thursday) { IsGroup = true, StatusCode = 403 });
        _contactSource.Start();
        await _contactSource.CurrentLoad;

        Assert.Equal(["contacts.change:7", "contacts.change:8", "contacts.change:9"], _attention.Items.Select(item => item.Key).Order(StringComparer.Ordinal));
        AttentionItem conflict = _attention.Items.Single(item => item.Key == "contacts.change:7");
        Assert.Equal(("聯絡人「Amy」", "這項修改無法寫入伺服器：伺服器上的版本一再改變。"), (conflict.Title, conflict.Description));
        AttentionItem rejected = _attention.Items.Single(item => item.Key == "contacts.change:9");
        Assert.Equal(("群組「家人」", "伺服器拒絕了這項修改（403），已回到伺服器的版本。", "知道了"), (rejected.Title, rejected.Description, rejected.PrimaryAction.Label));

        Task retry = conflict.PrimaryAction.Invoke();
        ConfirmationDialog dialog = _dialogs.Shown.Single().Dialog;
        Assert.Equal(("再試一次", "放棄這項修改"), (dialog.PrimaryText, dialog.SecondaryText));
        _dialogs.Shown[^1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await retry;

        AttentionItem deleted = _attention.Items.Single(item => item.Key == "contacts.change:8");
        Task recreate = deleted.PrimaryAction.Invoke();
        Assert.Equal("在這台電腦重新建立", _dialogs.Shown[^1].Dialog.PrimaryText);
        _dialogs.Shown[^1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Secondary, false));
        await recreate;

        await rejected.PrimaryAction.Invoke();
        Assert.Equal(["Retry 7", "Discard 8", "Discard 9"], _contacts.Calls);

        _contacts.RaiseProblemsChanged();
        await _contactSource.CurrentLoad;
        Assert.Equal(0, _attention.Count);
    }

    [Fact]
    public async Task A_calendar_that_needs_attention_is_an_item_and_disappears_once_it_syncs()
    {
        _calendarSource.Start();
        await _calendarSource.CurrentLoad;
        _calendar.Statuses.Add(new CalendarSyncStatus(Mail.Work, CalendarSyncState.Waiting) { ConsecutiveFailures = 2 });
        _calendar.RaiseStatusChanged();
        Assert.Equal(0, _attention.Count);

        _calendar.Statuses[0] = new CalendarSyncStatus(Mail.Work, CalendarSyncState.Failed) { Error = new MailError(MailErrorReason.CertificateUntrusted) };
        _calendar.RaiseStatusChanged();
        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("calendar.sync:1", item.Key);
        Assert.StartsWith("行事曆無法同步：", item.Description, StringComparison.Ordinal);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal(["SyncNow 1"], _calendar.Calls);

        _calendar.Statuses[0] = new CalendarSyncStatus(Mail.Work, CalendarSyncState.NeedsSignIn);
        _calendar.RaiseStatusChanged();
        _attention.Invoke(Assert.Single(_attention.Items).PrimaryAction);
        Assert.Equal([Mail.Work], _opened);

        _calendar.Statuses[0] = new CalendarSyncStatus(Mail.Work, CalendarSyncState.Idle);
        _calendar.RaiseStatusChanged();
        Assert.Equal(0, _attention.Count);
    }

    public void Dispose()
    {
        _contactSource.Dispose();
        _calendarSource.Dispose();
        _culture.Dispose();
    }
}
