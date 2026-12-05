using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Drafts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Drafts;

public sealed class DraftRecoveryNoticeTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly FakeDraftService _drafts = new();
    private readonly FakeComposeLauncher _launcher = new();
    private readonly NotificationBarService _notifications = new(new RecordingAnnouncer());
    private readonly List<Exception> _failures = [];

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Without_drafts_left_open_by_the_last_run_no_notification_is_published()
    {
        IReadOnlyList<RecoveredDraft> listed = await Notice().CheckAsync(_cancellationToken);

        Assert.Empty(listed);
        Assert.Empty(_notifications.Items);
        Assert.Equal(["recover"], _drafts.Calls);
    }

    [Fact]
    public async Task The_notification_lists_the_recovered_drafts_and_offers_open_and_skip()
    {
        _drafts.Recovered = [Recovered(1, "合約修訂"), Recovered(2, string.Empty)];

        await Notice().CheckAsync(_cancellationToken);

        Notification notification = Assert.Single(_notifications.Items);
        Assert.Equal(DraftRecoveryNotice.NotificationId, notification.Id);
        Assert.Equal("有 2 份草稿上次沒有正常關閉", notification.Title);
        Assert.Equal("已保留最後一次儲存的內容：「合約修訂」、「（沒有主旨）」", notification.Message);
        Assert.Equal(["開啟", "略過"], notification.Actions.Select(action => action.Label));
    }

    [Fact]
    public async Task Open_opens_every_recovered_draft_and_removes_the_notification()
    {
        _drafts.Recovered = [Recovered(1, "甲"), Recovered(2, "乙")];
        await Notice().CheckAsync(_cancellationToken);

        await _notifications.InvokeActionAsync(DraftRecoveryNotice.NotificationId, 0);

        Assert.Equal([new DraftId(1), new DraftId(2)], _launcher.Opened);
        Assert.Empty(_notifications.Items);
    }

    [Fact]
    public async Task Skip_removes_the_notification_without_opening_anything()
    {
        _drafts.Recovered = [Recovered(1, "甲")];
        await Notice().CheckAsync(_cancellationToken);

        Assert.Equal("有 1 份草稿上次沒有正常關閉", _notifications.Items[0].Title);
        await _notifications.InvokeActionAsync(DraftRecoveryNotice.NotificationId, 1);

        Assert.Empty(_launcher.Opened);
        Assert.Empty(_notifications.Items);
    }

    [Fact]
    public async Task Only_the_first_subjects_are_listed_followed_by_the_total()
    {
        _drafts.Recovered = [Recovered(1, "甲"), Recovered(2, "乙"), Recovered(3, "丙"), Recovered(4, "丁")];

        await Notice().CheckAsync(_cancellationToken);

        Assert.Equal("已保留最後一次儲存的內容：「甲」、「乙」、「丙」 等 4 份", _notifications.Items[0].Message);
    }

    [Fact]
    public async Task Without_a_compose_interface_the_notification_only_offers_skip()
    {
        _drafts.Recovered = [Recovered(1, "甲")];

        await new DraftRecoveryNotice(_drafts, null, _notifications, _failures.Add).CheckAsync(_cancellationToken);

        Assert.Equal(["略過"], _notifications.Items[0].Actions.Select(action => action.Label));
    }

    private static RecoveredDraft Recovered(long id, string subject) =>
        new(new DraftId(id), new AccountId(1), DraftKind.New, subject, DateTimeOffset.UnixEpoch);

    private DraftRecoveryNotice Notice() => new(_drafts, _launcher, _notifications, _failures.Add);
}
