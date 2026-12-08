using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Attention;

/// <summary>
/// 行事曆寫入的需要處理項目：每筆一個不能略過的項目，標題是事件、說明是種類與原因；處理時選擇再試一次或放棄，
/// 副本已刪除時改為以邀請郵件重新加入行事曆（成功後放棄原本的寫入），沒有郵件時只能放棄；寫入改變時重新讀取。
/// </summary>
public sealed class CalendarWriteAttentionSourceTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly AttentionService _attention = new(new InMemorySettingsStore(), new TestClock());
    private readonly FakeWrites _writes = new();
    private readonly FakeInvites _invites = new();
    private readonly RecordingConfirmationPresenter _confirmations = new();
    private readonly List<Exception> _failures = [];

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Each_problem_is_an_item_that_cannot_be_dismissed_and_disappears_when_the_writes_change()
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.RepeatedConflicts, CalendarWriteKind.WriteBackAnswer, "產品週會"));
        _writes.Problems.Add(Problem(2, CalendarWriteProblemReason.UnsafeContent, CalendarWriteKind.AddToCalendar, " "));
        using CalendarWriteAttentionSource source = Source();

        source.Start();
        await source.CurrentLoad;

        AttentionItem answer = Assert.Single(_attention.Items, item => item.Key == "calendar.write:1");
        Assert.Equal(("產品週會", "無法把回覆狀態寫回行事曆：連續多次遇到版本衝突，還沒有寫入", "處理"), (answer.Title, answer.Description, answer.PrimaryAction.Label));
        Assert.False(answer.CanDismiss);
        AttentionItem add = Assert.Single(_attention.Items, item => item.Key == "calendar.write:2");
        Assert.Equal(("（沒有標題）", "無法把邀請加入行事曆：行事曆中的內容無法安全地修改，沒有寫入"), (add.Title, add.Description));

        _writes.Problems.Clear();
        _writes.RaiseChanged();
        await source.CurrentLoad;
        Assert.Empty(_attention.Items);
    }

    [Theory]
    [InlineData(ConfirmationChoice.Primary, "retry")]
    [InlineData(ConfirmationChoice.Secondary, "discard")]
    [InlineData(ConfirmationChoice.Cancel, "")]
    public async Task Resolving_asks_whether_to_try_again_or_discard(ConfirmationChoice choice, string expected)
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.Rejected, CalendarWriteKind.WriteBackAnswer, "產品週會"));
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("再試一次", "放棄這次寫入"), (dialog.PrimaryText, dialog.SecondaryText));
        result.SetResult(new ConfirmationResult(choice, false));
        await resolving;

        Assert.Equal(expected, string.Join(",", _writes.Calls));
    }

    [Fact]
    public async Task A_deleted_copy_is_added_again_from_the_invite_and_the_old_write_is_then_discarded()
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.CopyDeleted, CalendarWriteKind.WriteBackAnswer, "產品週會", new MessageId(42)));
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("重新加入行事曆", "放棄這次寫入"), (dialog.PrimaryText, dialog.SecondaryText));
        result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resolving;

        Assert.Equal([new MessageId(42)], _invites.Added);
        Assert.Equal(["discard"], _writes.Calls);
    }

    [Fact]
    public async Task A_deleted_copy_whose_invite_cannot_be_added_keeps_the_old_write()
    {
        _invites.Result = null;
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.CopyDeleted, CalendarWriteKind.WriteBackAnswer, "產品週會", new MessageId(42)));
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        _confirmations.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resolving;

        Assert.Equal([new MessageId(42)], _invites.Added);
        Assert.Empty(_writes.Calls);
    }

    [Theory]
    [InlineData(CalendarWriteProblemReason.CopyDeleted)]
    [InlineData(CalendarWriteProblemReason.CalendarDeleted)]
    [InlineData(CalendarWriteProblemReason.NotWritable)]
    [InlineData(CalendarWriteProblemReason.NotAnAttendee)]
    [InlineData(CalendarWriteProblemReason.DifferentEvent)]
    [InlineData(CalendarWriteProblemReason.UnsafeContent)]
    public async Task Problems_that_trying_again_cannot_fix_can_only_be_discarded(CalendarWriteProblemReason reason)
    {
        _writes.Problems.Add(Problem(1, reason, CalendarWriteKind.WriteBackAnswer, "產品週會"));
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("放棄這次寫入", null), (dialog.PrimaryText, dialog.SecondaryText));
        result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resolving;

        Assert.Empty(_invites.Added);
        Assert.Equal(["discard"], _writes.Calls);
    }

    [Fact]
    public async Task Disposing_withdraws_the_items_and_a_failed_read_is_reported()
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.CalendarDeleted, CalendarWriteKind.AddToCalendar, "產品週會"));
        CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;
        Assert.Single(_attention.Items);

        _writes.Fails = true;
        _writes.RaiseChanged();
        await source.CurrentLoad;
        Assert.Single(_failures);
        Assert.Single(_attention.Items);

        source.Dispose();
        Assert.Empty(_attention.Items);
    }

    private static CalendarWriteProblem Problem(long id, CalendarWriteProblemReason reason, CalendarWriteKind kind, string summary, MessageId? message = null) =>
        new(new CalendarChangeId(id), new AccountId(1), kind, reason, summary, FixedTimeProvider.Thursday, message);

    private CalendarWriteAttentionSource Source() => new(
        _attention,
        _writes,
        _invites,
        new ConfirmationService(_confirmations),
        new InlineSynchronizationContext(),
        _failures.Add);

    private sealed class FakeWrites : ICalendarWrites
    {
        public event EventHandler? Changed;

        public List<CalendarWriteProblem> Problems { get; } = [];

        public List<string> Calls { get; } = [];

        public bool Fails { get; set; }

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public Task<IReadOnlyList<CalendarWriteProblem>> GetProblemsAsync(CancellationToken cancellationToken = default) =>
            Fails ? throw new InvalidOperationException("The calendar store is not available.") : Task.FromResult<IReadOnlyList<CalendarWriteProblem>>([.. Problems]);

        public Task RetryAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
        {
            Calls.Add("retry");
            return Task.CompletedTask;
        }

        public Task DiscardAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
        {
            Calls.Add("discard");
            return Task.CompletedTask;
        }

        public Task<CalendarCopy?> FindMyCopyAsync(AccountId account, string invitation, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CalendarWriteResult> AddToCalendarAsync(CalendarAddRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CalendarWriteResult> WriteBackAnswerAsync(CalendarAnswerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> HasUnsyncedChangesAsync(CalendarResourceId resource, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeInvites : IMessageInvites
    {
        public event EventHandler? CalendarChanged
        {
            add { }
            remove { }
        }

        public List<MessageId> Added { get; } = [];

        public CalendarWriteResult? Result { get; set; } = new(CalendarWriteOutcome.Queued, new CalendarChangeId(9));

        public Task<CalendarWriteResult?> AddToCalendarAsync(MessageId message, CancellationToken cancellationToken = default)
        {
            Added.Add(message);
            return Task.FromResult(Result);
        }

        public Task<MessageInvite?> GetAsync(MessageId message, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<InviteReplyResult> ReplyAsync(InviteReplyRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> ExportAsync(MessageId message, Stream destination, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<InviteCalendar?> GetCalendarAsync(MessageId message, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
