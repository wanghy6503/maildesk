using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Invites.Calendar;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using Microsoft.Extensions.Logging.Abstractions;
using static MailDesk.Infrastructure.Tests.Invites.InviteSamples;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>
/// 邀請服務與行事曆的接線：沒有開啟同步時卡片與回覆都和沒有行事曆時相同；回覆凍結之後才新增寫入的意圖（有副本時寫回、
/// 否則依要求加入、拒絕不加入）；行事曆的錯誤不影響卡片與已寄出的回覆；只把郵件的邀請加入行事曆；行事曆改變的通知。
/// </summary>
public sealed class InviteCalendarReplyTests : IAsyncLifetime
{
    private readonly FakeCalendarSync _sync = new();
    private readonly RecordingWrites _writes = new();
    private InviteFixture _fixture = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _fixture = await InviteFixture.CreateAsync(time => new InviteCalendarPlanner(
            _sync, _writes, new EmptyOccurrences(), new MemorySettingsStore(), time, NullLogger<InviteCalendarPlanner>.Instance));
        _writes.Watch(_fixture);
    }

    public async ValueTask DisposeAsync() => await _fixture.DisposeAsync();

    [Fact]
    public async Task Without_calendar_sync_the_invite_has_no_calendar_part_and_a_reply_writes_nothing()
    {
        _sync.Enabled = false;
        StoredMessage message = await _fixture.ReceiveAsync(Request());

        MessageInvite? invite = await _fixture.Invites.GetAsync(message.Id, Token);
        InviteReplyResult result = await _fixture.Invites.ReplyAsync(Reply(message.Id, InviteAnswer.Accepted) with { AddToCalendar = new CalendarId(3) }, Token);

        Assert.NotNull(invite);
        Assert.Null(invite.Calendar);
        Assert.Null(await _fixture.Invites.GetCalendarAsync(message.Id, Token));
        Assert.Equal(InviteReplyStatus.Queued, result.Status);
        Assert.Null(result.Calendar);
        Assert.Empty(_writes.Added);
        Assert.Empty(_writes.Answered);
    }

    [Fact]
    public async Task With_calendar_sync_the_invite_shows_my_copy()
    {
        _writes.Copy = new CalendarCopy(new CalendarResourceId(5), new CalendarId(2), "工作", IsOutdated: false, HasUnsyncedChange: true);
        StoredMessage message = await _fixture.ReceiveAsync(Request());

        MessageInvite? invite = await _fixture.Invites.GetAsync(message.Id, Token);

        Assert.Equal(_writes.Copy, invite?.Calendar?.Copy);
        Assert.Empty(invite!.Calendar!.Calendars);
        Assert.Equal(_writes.Copy, (await _fixture.Invites.GetCalendarAsync(message.Id, Token))?.Copy);
        Assert.Equal(Request(), Assert.Single(_writes.Found.Distinct()));
    }

    [Fact]
    public async Task A_reply_writes_my_answer_back_to_my_copy_after_the_reply_is_frozen()
    {
        _writes.Copy = new CalendarCopy(new CalendarResourceId(5), new CalendarId(2), "工作", IsOutdated: false, HasUnsyncedChange: false);
        StoredMessage message = await _fixture.ReceiveAsync(Request());

        InviteReplyResult result = await _fixture.Invites.ReplyAsync(Reply(message.Id, InviteAnswer.Tentative) with { AddToCalendar = new CalendarId(3) }, Token);

        Assert.Equal(InviteReplyStatus.Queued, result.Status);
        Assert.Equal(CalendarWriteOutcome.Queued, result.Calendar?.Outcome);
        CalendarAnswerRequest answered = Assert.Single(_writes.Answered);
        Assert.Equal((_fixture.Account.Id, Request(), InviteAnswer.Tentative, (MessageId?)message.Id), (answered.Account, answered.Invitation, answered.Answer, answered.SourceMessage));
        Assert.Empty(_writes.Added);

        // 寫入的意圖在回覆交給寄送的管線、答案記錄之後才新增
        Assert.True(_writes.SubmissionExistedWhenWritten);
        Assert.Equal("tentative", _fixture.Response(message.Id)?.Response);
    }

    [Fact]
    public async Task Without_a_copy_accepting_adds_to_the_chosen_calendar_and_declining_adds_nothing()
    {
        StoredMessage message = await _fixture.ReceiveAsync(Request());

        InviteReplyResult declined = await _fixture.Invites.ReplyAsync(Reply(message.Id, InviteAnswer.Declined) with { AddToCalendar = new CalendarId(3) }, Token);
        InviteReplyResult notAsked = await _fixture.Invites.ReplyAsync(Reply(message.Id, InviteAnswer.Accepted), Token);
        InviteReplyResult accepted = await _fixture.Invites.ReplyAsync(Reply(message.Id, InviteAnswer.Accepted) with { AddToCalendar = new CalendarId(3) }, Token);

        Assert.Equal([InviteReplyStatus.Queued, InviteReplyStatus.Queued, InviteReplyStatus.Queued], new[] { declined.Status, notAsked.Status, accepted.Status });
        Assert.Null(declined.Calendar);
        Assert.Null(notAsked.Calendar);
        CalendarAddRequest added = Assert.Single(_writes.Added);
        Assert.Equal((_fixture.Account.Id, new CalendarId(3), InviteAnswer.Accepted, (MessageId?)message.Id), (added.Account, added.Calendar, added.Answer, added.SourceMessage));
        Assert.Equal(CalendarWriteOutcome.Queued, accepted.Calendar?.Outcome);
    }

    [Fact]
    public async Task A_failing_calendar_never_affects_the_card_or_the_reply()
    {
        _writes.Fails = true;
        StoredMessage message = await _fixture.ReceiveAsync(Request());

        MessageInvite? invite = await _fixture.Invites.GetAsync(message.Id, Token);
        InviteReplyResult result = await _fixture.Invites.ReplyAsync(Reply(message.Id, InviteAnswer.Accepted) with { AddToCalendar = new CalendarId(3) }, Token);

        Assert.Equal("產品週會", invite?.Invite.Summary);
        Assert.Null(invite?.Calendar);
        Assert.Equal(InviteReplyStatus.Queued, result.Status);
        Assert.NotNull(result.Submission);
        Assert.Null(result.Calendar);
        Assert.Equal("accepted", _fixture.Response(message.Id)?.Response);
        Assert.Equal("organizer@example.org", _fixture.Snapshot(result.Submission.Value).To.Mailboxes.Single().Address);
    }

    [Fact]
    public async Task Adding_without_replying_uses_my_recorded_answer_and_the_default_calendar()
    {
        _writes.Writable = [Calendar(4, "家庭"), Calendar(3, "工作")];
        StoredMessage unanswered = await _fixture.ReceiveAsync(Request());
        StoredMessage answered = await _fixture.ReceiveAsync(Request("meeting-2@example.org"));
        await _fixture.Invites.ReplyAsync(Reply(answered.Id, InviteAnswer.Tentative), Token);

        Assert.Null(await _fixture.Invites.AddToCalendarAsync(unanswered.Id, Token));
        CalendarWriteResult? added = await _fixture.Invites.AddToCalendarAsync(answered.Id, Token);

        Assert.Equal(CalendarWriteOutcome.Queued, added?.Outcome);
        CalendarAddRequest request = Assert.Single(_writes.Added);
        Assert.Equal((new CalendarId(4), InviteAnswer.Tentative, (MessageId?)answered.Id), (request.Calendar, request.Answer, request.SourceMessage));
    }

    [Fact]
    public async Task Calendar_changes_are_passed_on_to_the_cards()
    {
        int changes = 0;
        _fixture.Invites.CalendarChanged += (_, _) => changes++;

        _writes.RaiseChanged();

        Assert.Equal(1, changes);
    }

    private static CalendarInfo Calendar(long id, string name) => new(new CalendarId(id), new AccountId(1), name, null, IsHidden: false, IsReadOnly: false, CalendarOwnership.Mine);

    private static InviteReplyRequest Reply(MessageId message, InviteAnswer answer) => new(message, answer, "已回覆：產品週會", "林雨晴 已回覆這個邀請");

    private sealed class FakeCalendarSync : ICalendarSync
    {
        public event EventHandler? StatusChanged
        {
            add { }
            remove { }
        }

        public bool Enabled { get; set; } = true;

        public Task<bool> IsEnabledAsync(AccountId account, CancellationToken cancellationToken = default) => Task.FromResult(Enabled);

        public Task<CalendarEnableResult> EnableAsync(AccountId account, Uri? userUrl, string? confirmedHost, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CalendarDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DisableAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void SyncNow(AccountId? account = null)
        {
        }

        public void ViewOpened()
        {
        }

        public void CalendarMailArrived(AccountId account)
        {
        }

        public void ConnectivityRestored()
        {
        }

        public IReadOnlyList<CalendarSyncStatus> GetStatuses() => [];
    }

    /// <summary>記下新增的意圖；可以設定我的副本、可寫入的行事曆，或讓每個呼叫都失敗。</summary>
    private sealed class RecordingWrites : ICalendarWrites
    {
        private InviteFixture? _fixture;

        public event EventHandler? Changed;

        public CalendarCopy? Copy { get; set; }

        public IReadOnlyList<CalendarInfo> Writable { get; set; } = [];

        public bool Fails { get; set; }

        public List<string> Found { get; } = [];

        public List<CalendarAddRequest> Added { get; } = [];

        public List<CalendarAnswerRequest> Answered { get; } = [];

        public bool SubmissionExistedWhenWritten { get; private set; }

        public void Watch(InviteFixture fixture) => _fixture = fixture;

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public Task<CalendarCopy?> FindMyCopyAsync(AccountId account, string invitation, CancellationToken cancellationToken = default)
        {
            Found.Add(invitation);
            return Fails ? throw new InvalidOperationException("The calendar store is not available.") : Task.FromResult(Copy);
        }

        public Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(AccountId account, CancellationToken cancellationToken = default) =>
            Task.FromResult(Writable);

        public Task<CalendarWriteResult> AddToCalendarAsync(CalendarAddRequest request, CancellationToken cancellationToken = default)
        {
            Added.Add(request);
            return Task.FromResult(new CalendarWriteResult(CalendarWriteOutcome.Queued, new CalendarChangeId(1), new CalendarResourceId(9)));
        }

        public Task<CalendarWriteResult> WriteBackAnswerAsync(CalendarAnswerRequest request, CancellationToken cancellationToken = default)
        {
            Answered.Add(request);
            SubmissionExistedWhenWritten = request.SourceMessage is { } message && _fixture?.Response(message)?.Submission is not null;
            return Task.FromResult(new CalendarWriteResult(CalendarWriteOutcome.Queued, new CalendarChangeId(2), Copy?.Resource));
        }

        public Task<bool> HasUnsyncedChangesAsync(CalendarResourceId resource, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<IReadOnlyList<CalendarWriteProblem>> GetProblemsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarWriteProblem>>([]);

        public Task RetryAsync(CalendarChangeId change, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DiscardAsync(CalendarChangeId change, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class EmptyOccurrences : ICalendarOccurrenceQuery
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<IReadOnlyList<CalendarOccurrence>> GetOccurrencesAsync(CalendarWindow window, CalendarOccurrenceFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarOccurrence>>([]);

        public Task<IReadOnlyList<CalendarOccurrence>> FindConflictsAsync(CalendarWindow slot, CalendarConflictCriteria criteria, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarOccurrence>>([]);
    }
}
