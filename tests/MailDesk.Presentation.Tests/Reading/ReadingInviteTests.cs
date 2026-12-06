using System.Globalization;
using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading;

/// <summary>
/// 閱讀區的會議邀請卡片：時間轉為本機時區並另外顯示不同的原時區、全天只有日期、重複的摘要、與會者的前幾位與總數、
/// 方法與我的答案；回覆先確認寄給誰、主旨依介面語言、送出中按鈕暫停、結果與新的答案；匯出、地點的連結與前往較新的版本。
/// </summary>
public sealed class ReadingInviteTests : IDisposable
{
    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");
    private static readonly EmailAddress Organizer = new("王主辦", "organizer@example.org");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FakeWatcher _watcher = new();
    private readonly FakeAttachmentFiles _files = new();
    private readonly RecordingConfirmationPresenter _confirmations = new();
    private readonly FakeInvites _invites = new();
    private readonly ManualTimeProvider _time = new(FixedTimeProvider.Thursday);
    private long _threads = 10;

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task The_card_shows_local_time_the_differing_original_time_zone_the_rule_the_place_the_organizer_and_the_attendees()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite() with
        {
            Time = new InviteTime(
                new DateTimeOffset(2026, 12, 9, 20, 0, 0, TimeSpan.FromHours(-5)),
                new DateTimeOffset(2026, 12, 9, 21, 0, 0, TimeSpan.FromHours(-5)),
                IsAllDay: false,
                "America/New_York"),
            Recurrence = new InviteRecurrence(InviteFrequency.Weekly, 1) { Weekdays = [new InviteWeekday(DayOfWeek.Thursday, 0)], Count = 10 },
            Attendees = [.. Enumerable.Range(1, 7).Select(index => new InviteAttendee(new InvitePerson($"成員{index}", $"m{index}@example.net"), InviteParticipation.NeedsAction))],
        }));

        using Opened opened = await OpenAsync(1);

        ReadingInvite invite = InviteOf(opened, 11);
        CultureInfo zh = CultureInfo.GetCultureInfo("zh-TW");
        Assert.Equal(ReadingInviteMethod.Request, invite.Method);
        Assert.Equal("會議邀請", invite.MethodText);
        Assert.Equal("產品週會", invite.Title);
        Assert.Equal(
            [
                new ReadingInviteRow(ReadingInviteRowKind.Time, "時間", $"{new DateTime(2026, 12, 10, 9, 0, 0).ToString("f", zh)} – {new DateTime(2026, 12, 10, 10, 0, 0).ToString("t", zh)}"),
                new ReadingInviteRow(ReadingInviteRowKind.OriginalTime, "原時區", $"{new DateTime(2026, 12, 9, 20, 0, 0).ToString("f", zh)} – {new DateTime(2026, 12, 9, 21, 0, 0).ToString("t", zh)}（America/New_York）"),
                new ReadingInviteRow(ReadingInviteRowKind.Recurrence, "重複", "每週的星期四，共 10 次"),
                new ReadingInviteRow(ReadingInviteRowKind.Location, "地點", "3 樓會議室"),
                new ReadingInviteRow(ReadingInviteRowKind.Organizer, "主辦人", "王主辦 <organizer@example.org>"),
                new ReadingInviteRow(ReadingInviteRowKind.Attendees, "與會者", "成員1、成員2、成員3、成員4、成員5（共 7 位）"),
            ],
            invite.Rows);
        Assert.Equal(["接受", "暫定", "拒絕"], invite.Answers.Select(answer => answer.Label));
        Assert.All(invite.Answers, answer => Assert.False(answer.Selected));
        Assert.Empty(invite.Notes);
        Assert.Null(invite.Newer);
        Assert.Equal("匯出為行事曆檔", invite.ExportLabel);
    }

    [Fact]
    public async Task An_event_in_the_local_offset_has_no_original_time_and_an_all_day_event_shows_only_dates()
    {
        Thread(1, [Message(11), Message(12)]);
        _invites.Add(11, Invite());
        _invites.Add(12, Invite() with
        {
            Time = new InviteTime(new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero), IsAllDay: true, null),
        });

        using Opened opened = await OpenAsync(1, expandAll: true);

        Assert.DoesNotContain(InviteOf(opened, 11).Rows, row => row.Kind == ReadingInviteRowKind.OriginalTime);
        CultureInfo zh = CultureInfo.GetCultureInfo("zh-TW");
        ReadingInviteRow time = InviteOf(opened, 12).Rows[0];
        Assert.Equal($"{new DateOnly(2026, 12, 24).ToString("D", zh)} – {new DateOnly(2026, 12, 26).ToString("D", zh)}", time.Value);
    }

    [Theory]
    [InlineData(InviteFrequency.Monthly, 1, -1, 0, "每月最後一個星期二")]
    [InlineData(InviteFrequency.Monthly, 1, 2, 0, "每月第二個星期二")]
    [InlineData(InviteFrequency.Monthly, 1, 0, 15, "每月 15 日")]
    [InlineData(InviteFrequency.Monthly, 1, 0, -1, "每月的最後一天")]
    [InlineData(InviteFrequency.Monthly, 2, 0, 0, "每 2 個月")]
    [InlineData(InviteFrequency.Daily, 3, 0, 0, "每 3 天")]
    [InlineData(InviteFrequency.Weekly, 2, 0, 0, "每 2 週")]
    [InlineData(InviteFrequency.Yearly, 1, 0, 0, "每年")]
    public async Task The_rule_summary_names_the_frequency_the_days_and_the_end(InviteFrequency frequency, int interval, int ordinal, int monthDay, string expected)
    {
        var recurrence = new InviteRecurrence(frequency, interval)
        {
            Weekdays = ordinal == 0 ? [] : [new InviteWeekday(DayOfWeek.Tuesday, ordinal)],
            MonthDays = monthDay == 0 ? [] : [monthDay],
            Until = new DateOnly(2027, 6, 30),
        };

        ReadingInvite invite = await BuildAsync(new MessageInvite(new MessageId(1), Invite() with { Recurrence = recurrence }));

        string until = new DateOnly(2027, 6, 30).ToString("D", CultureInfo.GetCultureInfo("zh-TW"));
        Assert.Equal($"{expected}，到 {until} 為止", invite.Rows.Single(row => row.Kind == ReadingInviteRowKind.Recurrence).Value);
    }

    [Fact]
    public async Task A_rule_the_summary_cannot_express_says_only_that_it_repeats()
    {
        var recurrence = new InviteRecurrence(InviteFrequency.Monthly, 1) { Weekdays = [new InviteWeekday(DayOfWeek.Friday, 0)], HasOtherParts = true };

        ReadingInvite invite = await BuildAsync(new MessageInvite(new MessageId(1), Invite() with { Recurrence = recurrence }));

        Assert.Equal("重複", invite.Rows.Single(row => row.Kind == ReadingInviteRowKind.Recurrence).Value);
    }

    [Fact]
    public async Task Updates_cancellations_and_replies_are_labelled_and_only_requests_have_answers()
    {
        ReadingInvite update = await BuildAsync(Replyable(Invite() with { Sequence = 2 }));
        ReadingInvite cancel = await BuildAsync(new MessageInvite(new MessageId(1), Invite() with { Method = InviteMethod.Cancel, IsCancelled = true }) { ReplyBlock = InviteReplyBlock.Cancelled });
        ReadingInvite reply = await BuildAsync(new MessageInvite(
            new MessageId(1),
            Invite() with { Method = InviteMethod.Reply, Attendees = [new InviteAttendee(new InvitePerson("Bob", "bob@example.net"), InviteParticipation.Declined)] })
        {
            ReplyBlock = InviteReplyBlock.NotARequest,
        });

        Assert.Equal((ReadingInviteMethod.Update, "邀請已更新"), (update.Method, update.MethodText));
        Assert.Equal(3, update.Answers.Count);
        Assert.Equal((ReadingInviteMethod.Cancel, "會議已取消", true), (cancel.Method, cancel.MethodText, cancel.Cancelled));
        Assert.Equal(["這個活動已取消"], cancel.Notes);
        Assert.Empty(cancel.Answers);
        Assert.Equal((ReadingInviteMethod.Reply, "邀請的回覆"), (reply.Method, reply.MethodText));
        Assert.Equal(["Bob 已拒絕"], reply.Notes);
        Assert.Empty(reply.Answers);
    }

    [Fact]
    public async Task My_answer_is_pressed_and_replying_from_a_non_attendee_address_is_explained()
    {
        ReadingInvite invite = await BuildAsync(new MessageInvite(new MessageId(1), Invite())
        {
            Answer = InviteAnswer.Tentative,
            ReplyTarget = new InviteReplyTarget(Organizer, new IdentityId(1), "me@example.com", IsAttendee: false),
        });

        Assert.Equal([false, true, false], invite.Answers.Select(answer => answer.Selected));
        Assert.Equal(["你的位址不在與會者名單中；回覆會以 me@example.com 寄出"], invite.Notes);
    }

    [Theory]
    [InlineData(InviteReplyBlock.NoOrganizer, "這個邀請沒有主辦人的電子郵件位址，無法回覆")]
    [InlineData(InviteReplyBlock.OrganizerIsMe, "你是這個活動的主辦人")]
    [InlineData(InviteReplyBlock.NoIdentity, "這個帳號目前無法寄送郵件，無法回覆")]
    public async Task An_invite_that_cannot_be_answered_says_why(InviteReplyBlock block, string note)
    {
        ReadingInvite invite = await BuildAsync(new MessageInvite(new MessageId(1), Invite()) { ReplyBlock = block });

        Assert.Equal([note], invite.Notes);
        Assert.Empty(invite.Answers);
    }

    [Fact]
    public async Task Replying_asks_who_it_goes_to_then_sends_with_the_localized_subject_and_shows_the_new_answer()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite()));
        var states = new List<ReadingInvite?>();
        using Opened opened = await OpenAsync(1, card => states.Add(card.Invite));
        TaskCompletionSource<InviteReplyResult> sending = _invites.HoldReply();

        Task reply = opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.Accept, _cancellationToken);

        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> answer) = Assert.Single(_confirmations.Shown);
        Assert.Equal("寄出回覆", dialog.Title);
        Assert.Equal("將以 me@example.com 寄出「接受」的回覆給 organizer@example.org。", dialog.Message);
        Assert.Equal("寄出", dialog.PrimaryText);
        answer.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await ComposeLikeWaits.UntilAsync(() => _invites.Replies.Count == 1);

        Assert.True(InviteOf(opened, 11).Busy);
        InviteReplyRequest request = Assert.Single(_invites.Replies);
        Assert.Equal((new MessageId(11), InviteAnswer.Accepted, "已接受：產品週會", "林雨晴 已接受這個邀請：產品週會"), (request.Message, request.Answer, request.Subject, request.Text));

        sending.SetResult(new InviteReplyResult(InviteReplyStatus.Queued, new Core.Sending.SubmissionId(7)));
        await reply;

        ReadingInvite done = InviteOf(opened, 11);
        Assert.False(done.Busy);
        Assert.Equal([true, false, false], done.Answers.Select(item => item.Selected));
        Assert.Equal(["給 organizer@example.org 的回覆已交給待寄匣寄出；你的答案只記錄在這台電腦"], done.Notes);
        Assert.Contains(states, state => state?.Busy == true);
    }

    [Fact]
    public async Task Cancelling_the_confirmation_sends_nothing_and_a_failure_is_explained()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite()));
        using Opened opened = await OpenAsync(1);

        Task cancelled = opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.Decline, _cancellationToken);
        _confirmations.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await cancelled;
        Assert.Empty(_invites.Replies);

        _invites.NextResult = new InviteReplyResult(InviteReplyStatus.IdentityUnavailable);
        Task failed = opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.Decline, _cancellationToken);
        _confirmations.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await failed;

        Assert.Equal("已拒絕：產品週會", Assert.Single(_invites.Replies).Subject);
        Assert.Equal(["寄件身分已無法使用，回覆沒有寄出"], InviteOf(opened, 11).Notes);
        Assert.All(InviteOf(opened, 11).Answers, item => Assert.False(item.Selected));
    }

    [Fact]
    public async Task The_subject_prefix_follows_the_interface_language()
    {
        using CultureScope english = CultureScope.English();
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite()));
        using Opened opened = await OpenAsync(1);

        Task reply = opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.Tentative, _cancellationToken);
        _confirmations.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await reply;

        InviteReplyRequest request = Assert.Single(_invites.Replies);
        Assert.Equal(("Tentative: 產品週會", "林雨晴 has tentatively accepted this invitation: 產品週會"), (request.Subject, request.Text));
    }

    [Fact]
    public async Task Exporting_writes_the_calendar_file_into_the_open_folder_and_hands_it_to_the_system()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Invite());
        using Opened opened = await OpenAsync(1);

        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.Export, _cancellationToken);

        (string folder, string name, byte[] content) = Assert.Single(_files.Written);
        Assert.Equal(("open", "產品週會.ics"), (folder, name));
        Assert.Equal(FakeInvites.CalendarBytes, content);
        Assert.Equal(["open/產品週會.ics"], _files.Opened);
        Assert.Empty(InviteOf(opened, 11).Notes);
    }

    [Fact]
    public async Task An_export_without_a_calendar_file_opens_nothing_and_says_so()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Invite());
        _invites.ExportFails = true;
        using Opened opened = await OpenAsync(1);

        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.Export, _cancellationToken);

        Assert.Empty(_files.Opened);
        Assert.Equal(["無法匯出行事曆檔"], InviteOf(opened, 11).Notes);
    }

    [Fact]
    public async Task The_location_link_comes_from_the_invite_only_when_it_is_a_web_address()
    {
        Thread(1, [Message(11), Message(12)]);
        _invites.Add(11, Invite() with { Location = " https://meet.example.com/weekly " });
        _invites.Add(12, Invite() with { Location = "javascript:alert(1)" });
        using Opened opened = await OpenAsync(1, expandAll: true);

        Assert.True(InviteOf(opened, 11).Rows.Single(row => row.Kind == ReadingInviteRowKind.Location).IsLink);
        Assert.Equal("https://meet.example.com/weekly", opened.Reading.InviteLink(new MessageId(11)));
        Assert.False(InviteOf(opened, 12).Rows.Single(row => row.Kind == ReadingInviteRowKind.Location).IsLink);
        Assert.Null(opened.Reading.InviteLink(new MessageId(12)));
    }

    [Fact]
    public async Task A_newer_version_in_the_same_conversation_is_expanded_and_scrolled_to()
    {
        Thread(1, [Message(11), Message(12), Message(13)]);
        _invites.Add(11, new MessageInvite(new MessageId(11), Invite()) { Newer = new InviteNewerVersion(new MessageId(12), T(1), IsCancellation: false) });
        var scrolled = new List<MessageId>();
        using Opened opened = await OpenAsync(1, expandAll: true);
        await opened.Reading.SetExpandedAsync(new MessageId(12), expanded: false, _cancellationToken);
        opened.Reading.ScrollToCardRequested += (_, e) => scrolled.Add(e.Message);

        Assert.Equal(new ReadingInviteNewer("有較新的版本", "前往"), InviteOf(opened, 11).Newer);
        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.ShowNewer, _cancellationToken);

        Assert.True(Card(opened, 12).Expanded);
        Assert.Equal([new MessageId(12)], scrolled);
    }

    [Fact]
    public async Task A_newer_version_elsewhere_is_opened_only_when_the_host_can_open_threads()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, new MessageInvite(new MessageId(11), Invite()) { Newer = new InviteNewerVersion(new MessageId(90), T(9), IsCancellation: true) });
        var opens = new List<ThreadId>();
        using Opened opened = await OpenAsync(1);

        Assert.Equal(new ReadingInviteNewer("這個邀請之後已取消", null), InviteOf(opened, 11).Newer);

        opened.Reading.OpenThread = opens.Add;
        Assert.Equal(new ReadingInviteNewer("這個邀請之後已取消", "前往"), InviteOf(opened, 11).Newer);
        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.ShowNewer, _cancellationToken);

        Assert.Equal([T(9)], opens);
    }

    [Fact]
    public async Task Collapsed_cards_have_no_invite_and_drafts_are_not_asked_for_one()
    {
        Thread(1, [Message(11), Message(12, draft: true), Message(13)]);
        _invites.Add(11, Invite());

        using Opened opened = await OpenAsync(1);

        Assert.False(Card(opened, 11).Expanded);
        Assert.Null(Card(opened, 11).Invite);
        Assert.DoesNotContain(new MessageId(12), _invites.Requested);
        Assert.Contains(new MessageId(11), _invites.Requested);
        await opened.Reading.SetExpandedAsync(new MessageId(11), expanded: true, _cancellationToken);
        Assert.NotNull(Card(opened, 11).Invite);
    }

    private static CalendarInvite Invite() => new()
    {
        Method = InviteMethod.Request,
        Uid = "meeting-1@example.org",
        Sequence = 0,
        Summary = "產品週會",
        Time = new InviteTime(
            new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.FromHours(8)),
            IsAllDay: false,
            "Asia/Taipei"),
        Location = "3 樓會議室",
        Organizer = new InvitePerson("王主辦", "organizer@example.org"),
        Attendees = [new InviteAttendee(new InvitePerson("林雨晴", "me@example.com"), InviteParticipation.NeedsAction)],
    };

    private static MessageInvite Replyable(CalendarInvite invite) => new(new MessageId(1), invite)
    {
        ReplyTarget = new InviteReplyTarget(Organizer, new IdentityId(1), "me@example.com", IsAttendee: true),
    };

    /// <summary>在一個只有這封郵件的新討論串中開啟它，傳回它的邀請卡片。</summary>
    private async Task<ReadingInvite> BuildAsync(MessageInvite invite)
    {
        long thread = ++_threads;
        long message = 100 + thread;
        Thread(thread, [Message(message)]);
        _invites.Add(message, invite);
        using Opened opened = await OpenAsync(thread);
        return InviteOf(opened, message);
    }

    private static ReadingCard Card(Opened opened, long message) =>
        opened.Reading.Items.OfType<ReadingCardItem>().Select(item => item.Card).Single(card => card.Message.Value == message);

    private static ReadingInvite InviteOf(Opened opened, long message) =>
        Card(opened, message).Invite ?? throw new InvalidOperationException($"Message {message} has no invite card.");

    private static ThreadMessage Message(long id, bool draft = false) => new(
        new MessageId(id),
        Organizer,
        [Me],
        [],
        FixedTimeProvider.Thursday.AddMinutes(id - 100),
        false,
        draft,
        [],
        BodyAvailability.Available)
    {
        Snippet = "摘要",
    };

    private void Thread(long id, IReadOnlyList<ThreadMessage> messages)
    {
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, "邀請：產品週會", messages);
        foreach (ThreadMessage message in messages)
        {
            _bodies.Available(message.Id.Value, $"內文 {message.Id.Value}");
        }
    }

    private async Task<Opened> OpenAsync(long thread, Action<ReadingCard>? changedCard = null, bool expandAll = false)
    {
        _source.Data = _ => Mail.Threads(20);
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        var reading = new ReadingViewModel(
            _workspace,
            list,
            _reader,
            _directory,
            _bodies,
            new FakeRenderer(),
            _watcher,
            new FakeRemoteContent(),
            new ConfirmationService(_confirmations),
            _files,
            _time,
            new InlineSynchronizationContext(),
            invites: _invites);
        if (changedCard is not null)
        {
            reading.CardChanged += (_, e) =>
            {
                if (reading.Items.OfType<ReadingCardItem>().FirstOrDefault(item => item.Card.Message == e.Message) is { } item)
                {
                    changedCard(item.Card);
                }
            };
        }

        _workspace.Click(T(thread));
        await reading.CurrentLoad;
        if (expandAll)
        {
            await reading.ExpandAllAsync(_cancellationToken);
        }

        return new Opened(list, reading);
    }

    private sealed record Opened(ThreadListViewModel List, ReadingViewModel Reading) : IDisposable
    {
        public void Dispose()
        {
            Reading.Dispose();
            List.Dispose();
        }
    }

    /// <summary>等到條件成立；回覆在確認之後才在背景繼續。</summary>
    private static class ComposeLikeWaits
    {
        public static async Task UntilAsync(Func<bool> condition)
        {
            for (int attempt = 0; attempt < 200 && !condition(); attempt++)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Assert.True(condition());
        }
    }

    /// <summary>由測試控制的邀請：記得被詢問的郵件與回覆的要求；回覆排入後答案改為送出的答案。</summary>
    private sealed class FakeInvites : IMessageInvites
    {
        public static readonly byte[] CalendarBytes = Encoding.UTF8.GetBytes("BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n");

        private readonly Dictionary<MessageId, MessageInvite> _invites = [];
        private TaskCompletionSource<InviteReplyResult>? _held;

        public List<MessageId> Requested { get; } = [];

        public List<InviteReplyRequest> Replies { get; } = [];

        public InviteReplyResult NextResult { get; set; } = new(InviteReplyStatus.Queued, new Core.Sending.SubmissionId(1));

        public bool ExportFails { get; set; }

        public void Add(long message, CalendarInvite invite) => Add(message, new MessageInvite(new MessageId(message), invite));

        public void Add(long message, MessageInvite invite) => _invites[new MessageId(message)] = invite with { Message = new MessageId(message) };

        public TaskCompletionSource<InviteReplyResult> HoldReply() => _held = new TaskCompletionSource<InviteReplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<MessageInvite?> GetAsync(MessageId message, CancellationToken cancellationToken = default)
        {
            Requested.Add(message);
            return Task.FromResult(_invites.GetValueOrDefault(message));
        }

        public async Task<InviteReplyResult> ReplyAsync(InviteReplyRequest request, CancellationToken cancellationToken = default)
        {
            Replies.Add(request);
            InviteReplyResult result = _held is { } held ? await held.Task : NextResult;
            if (result.Status == InviteReplyStatus.Queued && _invites.TryGetValue(request.Message, out MessageInvite? invite))
            {
                _invites[request.Message] = invite with { Answer = request.Answer };
            }

            return result;
        }

        public async Task<bool> ExportAsync(MessageId message, Stream destination, CancellationToken cancellationToken = default)
        {
            if (ExportFails || !_invites.ContainsKey(message))
            {
                return false;
            }

            await destination.WriteAsync(CalendarBytes, cancellationToken);
            return true;
        }
    }
}
