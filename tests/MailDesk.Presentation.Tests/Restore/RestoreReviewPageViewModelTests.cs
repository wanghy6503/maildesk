using System.Globalization;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Restore;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tests.Drafts;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Outbox;

namespace MailDesk.Presentation.Tests.Restore;

/// <summary>
/// 還原核對頁：不在暫停中只有一句說明；暫停中列出來源、還原前未寄出的郵件與郵件操作的數量；逐筆的動作沿用待寄匣的命令
/// （返回草稿並開啟、確認後刪除、確認後立即寄送、選擇寄送時間）；郵件操作預設全部捨棄、可以改為保留；恢復先確認不能再回到暫停。
/// </summary>
public sealed class RestoreReviewPageViewModelTests : IDisposable
{
    private static readonly RestoreOrigin Origin = new(new DateTimeOffset(2026, 12, 20, 1, 30, 0, TimeSpan.Zero), BackupScope.FullSnapshot, "1.4.0");
    private static readonly RestoreHoldState Held = new(true, Origin, new DateTimeOffset(2026, 12, 23, 2, 0, 0, TimeSpan.Zero), null);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeRestoreReview _review = new();
    private readonly FakeOutboxReader _reader = new();
    private readonly FakeOutboxCommands _commands = new();
    private readonly FakeDraftService _drafts = new();
    private readonly FakeOutboxLauncher _launcher = new();
    private readonly FakeSendTimePresenter _sendTime = new();
    private readonly RecordingConfirmationPresenter _dialogs = new();
    private readonly OutboxClock _clock = new();
    private readonly List<Exception> _failures = [];
    private readonly RestoreReviewPageViewModel _page;

    public RestoreReviewPageViewModelTests()
    {
        var confirmations = new ConfirmationService(_dialogs);
        _page = new RestoreReviewPageViewModel(
            new RestoreReviewServices(_review, _reader, _commands, _drafts, () => _launcher, _sendTime, _clock, new InlineSynchronizationContext())
            {
                ReportFailure = _failures.Add,
            },
            new SettingsCenterPageContext(() => confirmations, (_, _) => { }, CancellationToken.None));
    }

    public void Dispose()
    {
        _page.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public void The_page_is_registered_in_data_and_maintenance_with_its_searchable_items()
    {
        SettingsCenterPageDescriptor descriptor = RestoreReviewPageViewModel.Descriptor;

        Assert.Equal("restoreReview", descriptor.Id);
        Assert.Equal(SettingsCategory.DataAndMaintenance, descriptor.Category);
        Assert.Equal(300, descriptor.Order);
        Assert.Equal("還原核對", descriptor.Title());
        Assert.Equal(["origin", "heldSubmissions", "unfinishedOperations", "resume"], descriptor.SearchEntries().Select(entry => entry.ItemId));
        Assert.All(descriptor.SearchEntries(), entry => Assert.Contains("還原", entry.Keywords));
    }

    [Fact]
    public async Task A_profile_that_was_not_restored_only_says_so()
    {
        _review.Summary = new RestoreReviewSummary(RestoreHoldState.NotRestored, 0, 0);

        await _page.LoadAsync();

        Assert.Equal(RestoreReviewMode.NotRestored, _page.Mode);
        Assert.False(_page.IsHeld);
        Assert.Equal("這個設定檔不是由備份還原的。", _page.StatusText);
        Assert.Null(_page.OriginText);
        Assert.Empty(_page.Submissions);
        Assert.False(_page.ResumeCommand.CanExecute(null));
        Assert.Equal(0, _reader.Lists);
    }

    [Fact]
    public async Task A_released_profile_only_shows_when_it_was_resumed()
    {
        _review.Summary = new RestoreReviewSummary(Held with { IsHeld = false, ReleasedAt = new DateTimeOffset(2026, 12, 24, 3, 15, 0, TimeSpan.Zero) }, 1, 0);

        await _page.LoadAsync();

        Assert.Equal(RestoreReviewMode.Released, _page.Mode);
        Assert.Equal("已於 " + Local(2026, 12, 24, 11, 15) + " 恢復同步與遠端寫入。", _page.StatusText);
        Assert.Null(_page.OriginText);
        Assert.Empty(_page.Submissions);
        Assert.False(_page.ResumeCommand.CanExecute(null));
    }

    [Fact]
    public async Task While_held_the_page_lists_the_origin_the_unsent_mail_and_the_unfinished_operations()
    {
        _review.Summary = new RestoreReviewSummary(Held, 2, 3);
        _reader.Entries.AddRange(
        [
            OutboxTest.Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.Restored, subject: "Quarterly report"),
            OutboxTest.Entry(2, SubmissionState.NeedsAttention, SubmissionAttentionReason.RecipientsRejected, subject: "Rejected earlier"),
            OutboxTest.Entry(3, SubmissionState.NeedsAttention, SubmissionAttentionReason.Restored, subject: string.Empty),
            OutboxTest.Entry(4, SubmissionState.Queued, subject: "Written during the hold"),
        ]);

        await _page.LoadAsync();

        Assert.Equal(RestoreReviewMode.Held, _page.Mode);
        Assert.Null(_page.StatusText);
        Assert.Equal(Local(2026, 12, 20, 9, 30) + " 建立的備份（完整快照，MailDesk 1.4.0），於 " + Local(2026, 12, 23, 10, 0) + " 還原。", _page.OriginText);
        Assert.Equal([1L, 3L], _page.Submissions.Select(item => item.Id.Value));
        Assert.Equal(["Quarterly report", "（沒有主旨）"], _page.Submissions.Select(item => item.Subject));
        Assert.Equal("寄給 Bob", _page.Submissions[0].Recipients);
        Assert.Equal("2 封郵件等待你決定。", _page.SubmissionsText);
        Assert.Equal("3 個郵件操作還沒送到伺服器。", _page.OperationsText);
        Assert.True(_page.HasUnfinishedOperations);
        Assert.True(_page.DiscardOperations);
        Assert.False(_page.KeepOperations);
        Assert.True(_page.ResumeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Opening_returns_the_message_to_its_draft_and_opens_the_draft()
    {
        await StartHeldAsync();

        await _page.Submissions[0].OpenCommand.ExecuteAsync(null);

        Assert.Equal(["ReturnToDraft 1"], _commands.Calls);
        Assert.Equal([1L], _launcher.Opened.Select(draft => draft.Value));
        Assert.Equal("已返回草稿。", _page.Message);
        Assert.Empty(_dialogs.Shown);
    }

    [Fact]
    public async Task Deleting_asks_first_and_then_discards_the_submission_and_its_draft()
    {
        await StartHeldAsync();

        Task deleting = _page.Submissions[0].DeleteCommand.ExecuteAsync(null);
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> answer) = Assert.Single(_dialogs.Shown);
        Assert.Equal("刪除這封郵件？", dialog.Title);
        Assert.True(dialog.IsDestructive);
        Assert.Empty(_commands.Calls);
        answer.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await deleting;

        Assert.Equal(["Discard 1"], _commands.Calls);
        Assert.Equal(["discard 1"], _drafts.Calls);
        Assert.Equal("已刪除這封郵件。", _page.Message);
    }

    [Fact]
    public async Task Cancelling_the_delete_changes_nothing()
    {
        await StartHeldAsync();

        Task deleting = _page.Submissions[0].DeleteCommand.ExecuteAsync(null);
        _dialogs.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await deleting;

        Assert.Empty(_commands.Calls);
        Assert.Empty(_drafts.Calls);
    }

    [Fact]
    public async Task Sending_now_warns_about_a_duplicate_and_that_it_waits_for_the_resume()
    {
        await StartHeldAsync();

        Task sending = _page.Submissions[0].SendNowCommand.ExecuteAsync(null);
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> answer) = Assert.Single(_dialogs.Shown);
        Assert.Contains("可能已經寄出", dialog.Message, StringComparison.Ordinal);
        Assert.Contains("恢復同步與遠端寫入之後才會寄出", dialog.Message, StringComparison.Ordinal);
        answer.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await sending;

        Assert.Equal(["SendNow 1"], _commands.Calls);
        Assert.Equal("已排入寄送，恢復同步與遠端寫入之後寄出。", _page.Message);
    }

    [Fact]
    public async Task Choosing_a_time_reschedules_the_message_with_the_picked_time()
    {
        await StartHeldAsync();
        _sendTime.OnShow = picker => picker.Choose(picker.Options[1]);

        await _page.Submissions[0].ChooseTimeCommand.ExecuteAsync(null);

        DateTimeOffset chosen = Assert.Single(_commands.Rescheduled);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.FromHours(8)), chosen);
        Assert.Equal(["Reschedule 1"], _commands.Calls);
        Assert.StartsWith("將於 " + Local(2026, 12, 25, 8, 0) + " 寄出", _page.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closing_the_time_picker_changes_nothing()
    {
        await StartHeldAsync();
        _sendTime.OnShow = picker => picker.Cancel();

        await _page.Submissions[0].ChooseTimeCommand.ExecuteAsync(null);

        Assert.Empty(_commands.Calls);
        Assert.Null(_page.Message);
    }

    [Fact]
    public async Task An_action_the_state_no_longer_allows_is_explained_and_the_list_is_read_again()
    {
        await StartHeldAsync();
        _commands.Results["ReturnToDraft"] = new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Queued);
        int lists = _reader.Lists;

        await _page.Submissions[0].OpenCommand.ExecuteAsync(null);

        Assert.Equal("這封郵件的狀態已經改變，無法執行這個動作。", _page.Message);
        Assert.Empty(_launcher.Opened);
        Assert.True(_reader.Lists > lists);
    }

    [Fact]
    public async Task Resuming_with_the_default_asks_first_and_discards_the_operations()
    {
        await StartHeldAsync(operations: 4);

        Task resuming = _page.ResumeCommand.ExecuteAsync(null);
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> answer) = Assert.Single(_dialogs.Shown);
        Assert.Equal("恢復同步與遠端寫入？", dialog.Title);
        Assert.Contains("4 個郵件操作會捨棄", dialog.Message, StringComparison.Ordinal);
        Assert.Contains("不能再回到暫停", dialog.Message, StringComparison.Ordinal);
        Assert.Empty(_review.Resumed);
        answer.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resuming;

        Assert.Equal([RestoreOperationsChoice.Discard], _review.Resumed);
        Assert.Equal(RestoreReviewMode.Released, _page.Mode);
        Assert.Equal("已恢復同步與遠端寫入。", _page.Message);
        Assert.False(_page.ResumeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Keeping_the_operations_resumes_with_them_kept()
    {
        await StartHeldAsync(operations: 2);
        _page.KeepOperations = true;

        Task resuming = _page.ResumeCommand.ExecuteAsync(null);
        Assert.Contains("2 個郵件操作會送到伺服器", _dialogs.Shown[0].Dialog.Message, StringComparison.Ordinal);
        _dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resuming;

        Assert.False(_page.DiscardOperations);
        Assert.Equal([RestoreOperationsChoice.Keep], _review.Resumed);
    }

    [Fact]
    public async Task Cancelling_the_resume_keeps_the_hold()
    {
        await StartHeldAsync();

        Task resuming = _page.ResumeCommand.ExecuteAsync(null);
        _dialogs.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await resuming;

        Assert.Empty(_review.Resumed);
        Assert.Equal(RestoreReviewMode.Held, _page.Mode);
        Assert.True(_page.ResumeCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_failed_resume_is_explained_on_the_page_and_stays_held()
    {
        await StartHeldAsync();
        _review.ResumeFailure = new InvalidOperationException("The database is locked.");

        Task resuming = _page.ResumeCommand.ExecuteAsync(null);
        _dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resuming;

        Assert.Equal("無法完成這個動作。", _page.Message);
        Assert.Equal(RestoreReviewMode.Held, _page.Mode);
        Assert.Single(_failures);
    }

    [Fact]
    public async Task A_change_of_the_review_is_read_again()
    {
        await StartHeldAsync();
        _reader.Entries.Clear();
        _review.Summary = _review.Summary with { HeldSubmissions = 0 };

        _review.Raise();
        await _page.CurrentLoad;

        Assert.Empty(_page.Submissions);
        Assert.Equal("沒有還原前未寄出的郵件。", _page.SubmissionsText);
    }

    [Fact]
    public async Task The_page_texts_exist_in_english()
    {
        using CultureScope english = CultureScope.English();
        _review.Summary = new RestoreReviewSummary(Held, 0, 0);

        await _page.LoadAsync();

        Assert.Equal("Restore review", RestoreReviewPageViewModel.Descriptor.Title());
        Assert.StartsWith("Backup made on", _page.OriginText, StringComparison.Ordinal);
        Assert.Equal("There's no unsent mail from before the restore.", _page.SubmissionsText);
        Assert.Equal("There are no mail changes waiting to be sent to the server.", _page.OperationsText);
    }

    /// <summary>本地時間（UTC+8）在目前文化的簡短日期與時間格式。</summary>
    private static string Local(int year, int month, int day, int hour, int minute) =>
        new DateTime(year, month, day, hour, minute, 0).ToString("g", CultureInfo.CurrentCulture);

    private async Task StartHeldAsync(int operations = 1)
    {
        _review.Summary = new RestoreReviewSummary(Held, 1, operations);
        _reader.Entries.Add(OutboxTest.Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.Restored, subject: "Quarterly report"));
        await _page.LoadAsync();
    }

    /// <summary>還原核對的替身：測試設定摘要；恢復時記下選擇並把摘要改為已解除，或擲出指定的失敗。</summary>
    private sealed class FakeRestoreReview : IRestoreReview
    {
        public RestoreReviewSummary Summary { get; set; } = new(RestoreHoldState.NotRestored, 0, 0);

        public List<RestoreOperationsChoice> Resumed { get; } = [];

        public Exception? ResumeFailure { get; set; }

        public event EventHandler? Changed;

        public Task<RestoreReviewSummary> ReadSummaryAsync(CancellationToken cancellationToken) => Task.FromResult(Summary);

        public Task<bool> ResumeAsync(RestoreOperationsChoice operations, CancellationToken cancellationToken)
        {
            if (ResumeFailure is { } failure)
            {
                throw failure;
            }

            Resumed.Add(operations);
            Summary = Summary with { Hold = Summary.Hold with { IsHeld = false, ReleasedAt = new DateTimeOffset(2026, 12, 24, 3, 15, 0, TimeSpan.Zero) } };
            return Task.FromResult(true);
        }

        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    }
}
