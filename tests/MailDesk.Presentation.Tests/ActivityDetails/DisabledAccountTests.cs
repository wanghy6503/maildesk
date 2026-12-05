using MailDesk.Core.Sync;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.ActivityDetails;

/// <summary>停用是使用者的選擇：帳號節點顯示中性的圖示，狀態列不把它當成需要處理的問題。</summary>
public sealed class DisabledAccountTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeMailSyncService _service = new();
    private readonly StatusBarService _statusBar = new();
    private readonly SyncStatusViewModel _sync;

    public DisabledAccountTests() => _sync = Mail.Sync(_service, _statusBar);

    public void Dispose()
    {
        _sync.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public void A_disabled_account_shows_the_neutral_disabled_icon_with_its_explanation()
    {
        _service.Publish(Mail.Work, AccountSyncState.Disabled);
        AccountStatusViewModel status = _sync.For(Mail.Work);

        Assert.Equal(AccountStatusIcon.Disabled, status.Icon);
        Assert.True(status.HasIcon);
        Assert.Equal("這個帳號已停用，不會收發郵件。", status.Message);
    }

    [Fact]
    public void A_disabled_account_does_not_put_an_attention_warning_on_the_status_bar()
    {
        _service.Publish(Mail.Work, AccountSyncState.Disabled);
        _service.Publish(Mail.Personal, AccountSyncState.Synced);

        Assert.Null(_statusBar.ConnectionAlert);
        Assert.NotEqual(StatusKind.Attention, _statusBar.Kind);

        _service.Publish(Mail.Personal, AccountSyncState.NeedsReauthorization);

        Assert.Equal("有帳號需要處理", _statusBar.ConnectionAlert);
    }
}
