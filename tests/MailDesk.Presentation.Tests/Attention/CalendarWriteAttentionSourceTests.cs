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
/// 副本已刪除時改為以邀請郵件重新加入行事曆（成功後放棄原本的寫入），沒有郵件、答案是拒絕或還沒有答案時只能放棄；寫入改變時重新讀取。
/// 事件的編輯：每種動作的說明、已分歧時列出欄位並可以以我的修改覆寫或放棄，事件或那一次已不存在時只能放棄；
/// 每一種寫入與原因在兩種語言都有說明。
/// </summary>
public sealed class CalendarWriteAttentionSourceTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly AttentionService _attention = new(new InMemorySettingsStore(), new TestClock());
    private readonly FakeWrites _writes = new();
    private readonly FakeInvites _invites = new();
    private readonly FakeEditing _editing = new();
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

    [Fact]
    public async Task A_deleted_copy_of_a_declined_invite_is_not_offered_again_and_can_only_be_discarded()
    {
        _invites.Answer = InviteAnswer.Declined;
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.CopyDeleted, CalendarWriteKind.WriteBackAnswer, "產品週會", new MessageId(42)));
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("放棄這次寫入", null), (dialog.PrimaryText, dialog.SecondaryText));
        Assert.Equal("無法把回覆狀態寫回行事曆：行事曆中的副本已在伺服器上刪除。你對這個邀請的答案是拒絕，所以不會重新加入行事曆，只能放棄這次寫入。", dialog.Message);
        result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resolving;

        Assert.Empty(_invites.Added);
        Assert.Equal(["discard"], _writes.Calls);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(null, false)]
    public async Task A_deleted_copy_without_an_answer_or_a_readable_invite_can_only_be_discarded(InviteAnswer? answer, bool readable)
    {
        (_invites.Answer, _invites.Readable) = (answer, readable);
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.CopyDeleted, CalendarWriteKind.AddToCalendar, "產品週會", new MessageId(42)));
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("放棄這次寫入", null), (dialog.PrimaryText, dialog.SecondaryText));
        Assert.EndsWith("讀不到原本的邀請，或你還沒有接受這個邀請，所以不能重新加入行事曆，只能放棄這次寫入。", dialog.Message, StringComparison.Ordinal);
        result.SetResult(new ConfirmationResult(ConfirmationChoice.Cancel, false));
        await resolving;

        Assert.Empty(_invites.Added);
        Assert.Empty(_writes.Calls);
    }

    [Fact]
    public async Task A_deleted_copy_whose_invite_fails_to_load_can_still_be_discarded_and_the_failure_is_reported()
    {
        _invites.ReadFailure = new IOException("content store");
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.CopyDeleted, CalendarWriteKind.WriteBackAnswer, "產品週會", new MessageId(42)));
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("放棄這次寫入", null), (dialog.PrimaryText, dialog.SecondaryText));
        result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resolving;

        Assert.IsType<IOException>(Assert.Single(_failures));
        Assert.Equal(["discard"], _writes.Calls);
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

    [Theory]
    [InlineData(CalendarWriteKind.Create, "無法建立事件：伺服器拒絕了這次寫入")]
    [InlineData(CalendarWriteKind.Edit, "無法修改事件：伺服器拒絕了這次寫入")]
    [InlineData(CalendarWriteKind.Delete, "無法刪除事件：伺服器拒絕了這次寫入")]
    [InlineData(CalendarWriteKind.Split, "無法修改這一次及之後的事件：伺服器拒絕了這次寫入")]
    [InlineData(CalendarWriteKind.Restore, "無法復原事件：伺服器拒絕了這次寫入")]
    public async Task Editing_problems_say_which_action_failed(CalendarWriteKind kind, string description)
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.Rejected, kind, "產品週會"));
        using CalendarWriteAttentionSource source = Source();

        source.Start();
        await source.CurrentLoad;

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal(("產品週會", description), (item.Title, item.Description));
    }

    [Theory]
    [MemberData(nameof(EveryKindAndReason))]
    public async Task Every_kind_and_reason_has_a_description_in_both_languages(CalendarWriteKind kind, CalendarWriteProblemReason reason, string culture)
    {
        using CultureScope scope = culture == "en-US" ? CultureScope.English() : CultureScope.Chinese();
        _writes.Problems.Add(Problem(1, reason, kind, "Review") with { DivergedFields = reason == CalendarWriteProblemReason.Diverged ? [CalendarEditableField.Time] : [] });
        using CalendarWriteAttentionSource source = Source();

        source.Start();
        await source.CurrentLoad;

        Assert.Empty(_failures);
        AttentionItem item = Assert.Single(_attention.Items);
        Assert.False(string.IsNullOrWhiteSpace(item.Description));
        Assert.DoesNotContain("{", item.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_diverged_edit_lists_the_fields_changed_elsewhere_and_can_be_overwritten_with_my_changes()
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.Diverged, CalendarWriteKind.Edit, "產品週會") with
        {
            DivergedFields = [CalendarEditableField.Summary, CalendarEditableField.Time],
        });
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("無法修改事件：這個事件在其他地方被修改了（標題、時間），沒有寫入", item.Description);
        Task resolving = item.PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("以我的修改覆寫", "放棄我的修改"), (dialog.PrimaryText, dialog.SecondaryText));
        result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resolving;

        Assert.Equal([new CalendarChangeId(1)], _editing.Overwritten);
        Assert.Empty(_writes.Calls);
    }

    [Fact]
    public async Task A_diverged_split_says_that_following_events_already_created_are_kept()
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.Diverged, CalendarWriteKind.Split, "產品週會") with { DivergedFields = [CalendarEditableField.Time] });
        using CalendarWriteAttentionSource source = Source();

        source.Start();
        await source.CurrentLoad;

        Assert.Equal(
            "無法修改這一次及之後的事件：這個事件在其他地方被修改了（時間），沒有寫入。已經建立的之後的事件在放棄時會保留，不需要時可以刪除它",
            Assert.Single(_attention.Items).Description);
    }

    [Fact]
    public async Task A_diverged_edit_can_be_discarded_instead()
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.Diverged, CalendarWriteKind.Delete, "產品週會") with { DivergedFields = [CalendarEditableField.Location] });
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        _confirmations.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Secondary, false));
        await resolving;

        Assert.Empty(_editing.Overwritten);
        Assert.Equal(["discard"], _writes.Calls);
    }

    [Fact]
    public async Task An_edit_whose_event_was_deleted_elsewhere_can_only_be_discarded()
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.Diverged, CalendarWriteKind.Edit, "產品週會"));
        using CalendarWriteAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("無法修改事件：這個事件或這一次已在其他地方刪除或移動，不能以你的修改覆寫", item.Description);
        Task resolving = item.PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("放棄我的修改", null), (dialog.PrimaryText, dialog.SecondaryText));
        result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resolving;

        Assert.Empty(_editing.Overwritten);
        Assert.Equal(["discard"], _writes.Calls);
    }

    [Fact]
    public async Task Without_event_editing_a_diverged_edit_can_only_be_discarded()
    {
        _writes.Problems.Add(Problem(1, CalendarWriteProblemReason.Diverged, CalendarWriteKind.Edit, "產品週會") with { DivergedFields = [CalendarEditableField.Summary] });
        using var source = new CalendarWriteAttentionSource(_attention, _writes, _invites, new ConfirmationService(_confirmations), new InlineSynchronizationContext(), _failures.Add);
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("放棄我的修改", null), (dialog.PrimaryText, dialog.SecondaryText));
        result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await resolving;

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

    /// <summary>每一種寫入與每一種原因，在台灣繁體中文與英文。</summary>
    public static TheoryData<CalendarWriteKind, CalendarWriteProblemReason, string> EveryKindAndReason()
    {
        var data = new TheoryData<CalendarWriteKind, CalendarWriteProblemReason, string>();
        foreach (CalendarWriteKind kind in Enum.GetValues<CalendarWriteKind>())
        {
            foreach (CalendarWriteProblemReason reason in Enum.GetValues<CalendarWriteProblemReason>())
            {
                data.Add(kind, reason, "zh-TW");
                data.Add(kind, reason, "en-US");
            }
        }

        return data;
    }

    private static CalendarWriteProblem Problem(long id, CalendarWriteProblemReason reason, CalendarWriteKind kind, string summary, MessageId? message = null) =>
        new(new CalendarChangeId(id), new AccountId(1), kind, reason, summary, FixedTimeProvider.Thursday, message);

    private CalendarWriteAttentionSource Source() => new(
        _attention,
        _writes,
        _invites,
        new ConfirmationService(_confirmations),
        new InlineSynchronizationContext(),
        _failures.Add,
        _editing);

    /// <summary>只記錄以我的修改覆寫的事件編輯。</summary>
    private sealed class FakeEditing : ICalendarEditing
    {
        public List<CalendarChangeId> Overwritten { get; } = [];

        public Task OverwriteAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
        {
            Overwritten.Add(change);
            return Task.CompletedTask;
        }

        public Task<EditableCalendarEvent?> LoadAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CalendarId?> GetDefaultCalendarAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CalendarEventEditResult> CreateAsync(CalendarCreateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CalendarEventEditResult> UpdateAsync(CalendarUpdateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CalendarEventEditResult> DeleteAsync(CalendarDeleteRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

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

        /// <summary>郵件中的邀請與我的答案；<see langword="null"/> 是讀不到邀請。</summary>
        public InviteAnswer? Answer { get; set; } = InviteAnswer.Accepted;

        public bool Readable { get; set; } = true;

        /// <summary>讀取邀請時擲出的例外；沒有時正常讀取。</summary>
        public Exception? ReadFailure { get; set; }

        public Task<CalendarWriteResult?> AddToCalendarAsync(MessageId message, CancellationToken cancellationToken = default)
        {
            Added.Add(message);
            return Task.FromResult(Result);
        }

        public Task<MessageInvite?> GetAsync(MessageId message, CancellationToken cancellationToken = default) =>
            ReadFailure is { } failure ? Task.FromException<MessageInvite?>(failure) : Task.FromResult<MessageInvite?>(Readable
                ? new MessageInvite(
                    message,
                    new CalendarInvite
                    {
                        Method = InviteMethod.Request,
                        Uid = "weekly@example.com",
                        Sequence = 0,
                        Time = new InviteTime(FixedTimeProvider.Thursday, FixedTimeProvider.Thursday.AddHours(1), IsAllDay: false, TimeZone: null),
                    })
                {
                    Answer = Answer,
                }
                : null);

        public Task<InviteReplyResult> ReplyAsync(InviteReplyRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> ExportAsync(MessageId message, Stream destination, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<InviteCalendar?> GetCalendarAsync(MessageId message, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
