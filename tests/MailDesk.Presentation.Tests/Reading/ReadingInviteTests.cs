using System.Globalization;
using System.Text;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;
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
/// 方法與我的答案；回覆先確認寄給誰、主旨依介面語言、送出中按鈕暫停、結果與新的答案；匯出、地點的連結與前往較新的版本；
/// 帳號同步行事曆時的在行事曆中、時間衝突、同時加入行事曆（預設、選擇、拒絕不加入）、寫入失敗的說明與行事曆改變時的更新。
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
    private readonly RecordingNavigator _navigator = new();
    private readonly FakeInviteActions _actions = new();
    private readonly FakeProposalDialog _dialog = new();
    private bool _calendarActions;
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

    [Fact]
    public async Task Without_calendar_sync_the_card_has_no_calendar_section()
    {
        ReadingInvite invite = await BuildAsync(Replyable(Invite()));

        Assert.Null(invite.Calendar);
    }

    [Fact]
    public async Task A_copy_in_my_calendar_is_shown_with_its_sync_state_and_opens_that_occurrence_in_the_calendar()
    {
        Thread(1, [Message(11)]);
        var occurrence = new InviteOccurrence(CalendarTime.At(Slot), Slot, Slot.AddHours(1), IsAllDay: false);
        _invites.Add(11, Replyable(Invite()) with
        {
            Calendar = new InviteCalendar
            {
                Copy = new CalendarCopy(new CalendarResourceId(5), new CalendarId(2), "工作", IsOutdated: true, HasUnsyncedChange: true),
                Occurrence = occurrence,
                Calendars = [Calendar(3, "家庭")],
                DefaultCalendar = new CalendarId(3),
            },
        });
        using Opened opened = await OpenAsync(1);

        ReadingInviteCalendar calendar = Assert.IsType<ReadingInviteCalendar>(InviteOf(opened, 11).Calendar);
        Assert.Equal(new ReadingInviteCopy("已在「工作」中", "尚未同步", "行事曆中的副本較舊：這張卡片顯示的是邀請的版本，回覆時會以它更新行事曆", "在行事曆中檢視"), calendar.Copy);
        Assert.Null(calendar.Conflicts);

        // 已有副本時不提供加入，回覆會寫回副本
        Assert.Null(calendar.Add);

        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.ShowInCalendar, _cancellationToken);

        Assert.Equal(new CalendarOccurrenceTarget(new CalendarId(2), new CalendarResourceId(5), CalendarTime.At(Slot), Slot), Assert.Single(_navigator.Shown));
    }

    [Fact]
    public async Task Without_a_calendar_view_there_is_no_way_to_open_the_copy()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite()) with
        {
            Calendar = new InviteCalendar { Copy = new CalendarCopy(new CalendarResourceId(5), new CalendarId(2), "工作", IsOutdated: false, HasUnsyncedChange: false) },
        });
        using Opened opened = await OpenAsync(1, navigator: false);

        Assert.Equal(new ReadingInviteCopy("已在「工作」中", null, null, null), InviteOf(opened, 11).Calendar?.Copy);
    }

    [Fact]
    public async Task Conflicts_list_the_first_three_with_the_total_and_each_title_opens_that_event_in_the_calendar()
    {
        Thread(1, [Message(11), Message(12)]);
        CalendarOccurrence[] conflicts = [Conflict(21, "設計審查", 0), Conflict(22, "", 15), Conflict(23, "面試", 30)];
        _invites.Add(11, Replyable(Invite()) with { Calendar = new InviteCalendar { Conflicts = conflicts, ConflictCount = 4 } });
        _invites.Add(12, Replyable(Invite()) with { Calendar = new InviteCalendar { Conflicts = [conflicts[0]], ConflictCount = 1 } });
        using Opened opened = await OpenAsync(1, expandAll: true);

        CultureInfo zh = CultureInfo.GetCultureInfo("zh-TW");
        ReadingInviteConflicts many = InviteOf(opened, 11).Calendar!.Conflicts!;
        Assert.Equal("與 4 個事件的時間衝突，以下是前 3 個：", many.Text);
        Assert.Equal(["設計審查", "（沒有標題）", "面試"], many.Items.Select(item => item.Title));
        Assert.Equal($"{new DateTime(2026, 12, 10, 9, 30, 0).ToString("f", zh)} – {new DateTime(2026, 12, 10, 10, 0, 0).ToString("t", zh)}", many.Items[2].Time);
        Assert.Equal("與這個事件的時間衝突：", InviteOf(opened, 12).Calendar!.Conflicts!.Text);

        opened.Reading.ShowInviteConflict(new MessageId(11), 2);
        opened.Reading.ShowInviteConflict(new MessageId(11), 3);

        CalendarOccurrence third = conflicts[2];
        Assert.Equal(new CalendarOccurrenceTarget(third.Calendar, third.Resource, third.RecurrenceId, third.StartsAt), Assert.Single(_navigator.Shown));
    }

    [Fact]
    public async Task Adding_to_the_calendar_is_offered_checked_with_the_default_calendar_and_sends_the_chosen_one_with_accept()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite()) with
        {
            Calendar = new InviteCalendar { Calendars = [Calendar(3, "工作"), Calendar(4, "家庭")], DefaultCalendar = new CalendarId(4) },
        });
        using Opened opened = await OpenAsync(1);

        ReadingInviteAddition offered = InviteOf(opened, 11).Calendar!.Add!;
        Assert.Equal(("同時加入行事曆", true, "加入的行事曆"), (offered.Label, offered.Checked, offered.CalendarLabel));
        Assert.Equal([new ReadingInviteCalendarChoice("3", "工作", false), new ReadingInviteCalendarChoice("4", "家庭", true)], offered.Calendars);

        // 不在清單中的選擇不採用；改選工作
        opened.Reading.SetInviteCalendarChoice(new MessageId(11), add: true, new CalendarId(99));
        Assert.Equal([false, true], InviteOf(opened, 11).Calendar!.Add!.Calendars.Select(item => item.Selected));
        opened.Reading.SetInviteCalendarChoice(new MessageId(11), add: true, new CalendarId(3));
        Assert.Equal([true, false], InviteOf(opened, 11).Calendar!.Add!.Calendars.Select(item => item.Selected));

        await ReplyAsync(opened, 11, ReadingInviteAction.Accept);

        Assert.Equal(new CalendarId(3), Assert.Single(_invites.Replies).AddToCalendar);
    }

    [Fact]
    public async Task Declining_or_unchecking_adds_nothing_to_the_calendar()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite()) with
        {
            Calendar = new InviteCalendar { Calendars = [Calendar(3, "工作")], DefaultCalendar = new CalendarId(3) },
        });
        using Opened opened = await OpenAsync(1);

        await ReplyAsync(opened, 11, ReadingInviteAction.Decline);
        opened.Reading.SetInviteCalendarChoice(new MessageId(11), add: false, new CalendarId(3));
        Assert.False(InviteOf(opened, 11).Calendar!.Add!.Checked);
        await ReplyAsync(opened, 11, ReadingInviteAction.Tentative);

        Assert.Equal([null, null], _invites.Replies.Select(reply => reply.AddToCalendar));
        Assert.Equal([InviteAnswer.Declined, InviteAnswer.Tentative], _invites.Replies.Select(reply => reply.Answer));
    }

    [Fact]
    public async Task A_calendar_write_that_was_not_queued_is_explained_while_the_reply_still_counts_as_sent()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite()) with
        {
            Calendar = new InviteCalendar { Calendars = [Calendar(3, "工作")], DefaultCalendar = new CalendarId(3) },
        });
        _invites.NextResult = new InviteReplyResult(InviteReplyStatus.Queued, new Core.Sending.SubmissionId(7))
        {
            Calendar = new CalendarWriteResult(CalendarWriteOutcome.UnsafeContent, new CalendarChangeId(1)),
        };
        using Opened opened = await OpenAsync(1);

        await ReplyAsync(opened, 11, ReadingInviteAction.Accept);

        Assert.Equal(["給 organizer@example.org 的回覆已交給待寄匣寄出；你的答案只記錄在這台電腦", "回覆已寄出，但沒有寫入行事曆"], InviteOf(opened, 11).Notes);
        Assert.Equal([true, false, false], InviteOf(opened, 11).Answers.Select(item => item.Selected));
    }

    [Fact]
    public async Task When_the_calendar_changes_only_the_calendar_part_of_the_cards_is_read_again()
    {
        Thread(1, [Message(11)]);
        var unsynced = new CalendarCopy(new CalendarResourceId(5), new CalendarId(2), "工作", IsOutdated: false, HasUnsyncedChange: true);
        _invites.Add(11, Replyable(Invite()) with { Calendar = new InviteCalendar { Copy = unsynced } });
        using Opened opened = await OpenAsync(1);
        Assert.Equal("尚未同步", InviteOf(opened, 11).Calendar?.Copy?.Status);
        int requested = _invites.Requested.Count;

        _invites.Calendars[new MessageId(11)] = new InviteCalendar { Copy = unsynced with { HasUnsyncedChange = false } };
        _invites.RaiseCalendarChanged();
        await opened.Reading.InviteCalendarRefresh;

        Assert.Null(InviteOf(opened, 11).Calendar?.Copy?.Status);
        Assert.Equal(requested, _invites.Requested.Count);
        Assert.Equal([new MessageId(11)], _invites.CalendarRequests);
    }

    [Fact]
    public async Task A_proposal_to_me_shows_who_proposed_what_time_and_its_note_and_offers_to_accept_or_decline_when_my_calendar_has_the_event()
    {
        _calendarActions = true;
        CalendarInvite counter = Invite() with
        {
            Method = InviteMethod.Counter,
            Comment = "週四比較方便",
            Attendees = [new InviteAttendee(new InvitePerson("陳小明", "ming@example.net"), InviteParticipation.Tentative)],
        };
        var copy = new InviteCalendar { Copy = new CalendarCopy(new CalendarResourceId(5), new CalendarId(2), "工作", IsOutdated: false, HasUnsyncedChange: false) };

        ReadingInvite respondable = await BuildAsync(new MessageInvite(new MessageId(1), counter) { OrganizerIsMe = true, Calendar = copy });
        ReadingInvite notInCalendar = await BuildAsync(new MessageInvite(new MessageId(1), counter) { OrganizerIsMe = true });
        ReadingInvite notMine = await BuildAsync(new MessageInvite(new MessageId(1), counter) { Calendar = copy });

        CultureInfo zh = CultureInfo.GetCultureInfo("zh-TW");
        Assert.Equal((ReadingInviteMethod.Counter, "提議新時間"), (respondable.Method, respondable.MethodText));
        Assert.Equal(
            [$"陳小明 提議改成 {new DateTime(2026, 12, 10, 9, 0, 0).ToString("f", zh)} – {new DateTime(2026, 12, 10, 10, 0, 0).ToString("t", zh)}", "說明：週四比較方便"],
            respondable.Notes);
        Assert.Equal(
            [new ReadingInviteCommand(ReadingInviteAction.AcceptProposal, "接受提議"), new ReadingInviteCommand(ReadingInviteAction.DeclineProposal, "拒絕提議")],
            respondable.Commands);
        Assert.Empty(respondable.Answers);
        Assert.Empty(notInCalendar.Commands);
        Assert.Equal(respondable.Notes, notInCalendar.Notes);
        Assert.Empty(notMine.Commands);
    }

    [Fact]
    public async Task Accepting_and_declining_a_proposal_run_the_calendar_actions_and_explain_the_result()
    {
        _calendarActions = true;
        Thread(1, [Message(11)]);
        _invites.Add(11, new MessageInvite(new MessageId(11), Invite() with { Method = InviteMethod.Counter })
        {
            OrganizerIsMe = true,
            Calendar = new InviteCalendar { Copy = new CalendarCopy(new CalendarResourceId(5), new CalendarId(2), "工作", IsOutdated: false, HasUnsyncedChange: false) },
        });
        using Opened opened = await OpenAsync(1);

        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.AcceptProposal, _cancellationToken);
        Assert.Contains("已接受提議：事件改到新的時間，來賓會收到更新。", InviteOf(opened, 11).Notes);
        _actions.Accepted = new CalendarEventEditResult(CalendarEditOutcome.EventNotFound);
        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.AcceptProposal, _cancellationToken);
        Assert.Contains("無法接受提議：行事曆中的事件已不存在或無法修改。", InviteOf(opened, 11).Notes);
        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.DeclineProposal, _cancellationToken);
        Assert.Contains("已拒絕提議，提議的人會收到通知。", InviteOf(opened, 11).Notes);

        Assert.Equal(["accept 11", "accept 11", "decline 11"], _actions.Calls);
        Assert.False(InviteOf(opened, 11).Busy);
    }

    [Fact]
    public async Task A_cancellation_of_an_event_in_my_calendar_offers_to_remove_it_and_removes_it()
    {
        _calendarActions = true;
        Thread(1, [Message(11), Message(12)]);
        var copy = new InviteCalendar { Copy = new CalendarCopy(new CalendarResourceId(5), new CalendarId(2), "工作", IsOutdated: false, HasUnsyncedChange: false) };
        _invites.Add(11, new MessageInvite(new MessageId(11), Invite() with { Method = InviteMethod.Cancel, IsCancelled = true }) { Calendar = copy });
        _invites.Add(12, new MessageInvite(new MessageId(12), Invite() with { Method = InviteMethod.Cancel, IsCancelled = true }));
        using Opened opened = await OpenAsync(1, expandAll: true);

        Assert.Equal([new ReadingInviteCommand(ReadingInviteAction.RemoveFromCalendar, "從行事曆移除")], InviteOf(opened, 11).Commands);
        Assert.Empty(InviteOf(opened, 12).Commands);
        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.RemoveFromCalendar, _cancellationToken);
        await opened.Reading.InviteActionAsync(new MessageId(12), ReadingInviteAction.RemoveFromCalendar, _cancellationToken);

        Assert.Equal(["remove 11"], _actions.Calls);
        Assert.Contains("已從行事曆移除。", InviteOf(opened, 11).Notes);
    }

    [Fact]
    public async Task Proposing_a_new_time_asks_for_the_time_and_sends_the_proposal_unless_cancelled()
    {
        _calendarActions = true;
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite()));
        using Opened opened = await OpenAsync(1);
        Assert.Equal([new ReadingInviteCommand(ReadingInviteAction.ProposeNewTime, "提議新時間")], InviteOf(opened, 11).Commands);

        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.ProposeNewTime, _cancellationToken);
        Assert.Empty(_actions.Calls);

        var proposal = new CalendarProposal(CalendarTime.At(Slot.AddHours(2)), CalendarTime.At(Slot.AddHours(3)), "改下午");
        _dialog.Next = proposal;
        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.ProposeNewTime, _cancellationToken);

        CalendarProposalRequest asked = _dialog.Asked[0];
        Assert.Equal(("產品週會", CalendarTime.At(Slot), CalendarTime.At(Slot.AddHours(1))), (asked.Title, asked.Start, asked.End));
        Assert.Equal(["propose 11"], _actions.Calls);
        Assert.Same(proposal, _actions.Proposed);
        Assert.Contains("已把提議寄給主辦人。", InviteOf(opened, 11).Notes);
    }

    [Fact]
    public async Task Without_the_calendar_actions_the_card_has_no_calendar_commands_and_ignores_them()
    {
        Thread(1, [Message(11)]);
        _invites.Add(11, Replyable(Invite()));
        using Opened opened = await OpenAsync(1);

        Assert.Empty(InviteOf(opened, 11).Commands);
        await opened.Reading.InviteActionAsync(new MessageId(11), ReadingInviteAction.ProposeNewTime, _cancellationToken);
        Assert.Empty(_dialog.Asked);
    }

    private static readonly DateTimeOffset Slot = new(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8));

    private static CalendarInfo Calendar(long id, string name) => new(new CalendarId(id), new AccountId(1), name, null, IsHidden: false, IsReadOnly: false, CalendarOwnership.Mine);

    private static CalendarOccurrence Conflict(long resource, string summary, int minutes) => new()
    {
        Resource = new CalendarResourceId(resource),
        Calendar = new CalendarId(2),
        Uid = $"other-{resource}@example.org",
        RecurrenceId = minutes == 0 ? null : CalendarTime.At(Slot.AddMinutes(minutes)),
        Start = CalendarTime.At(Slot.AddMinutes(minutes)),
        End = CalendarTime.At(Slot.AddMinutes(minutes + 30)),
        StartsAt = Slot.AddMinutes(minutes),
        EndsAt = Slot.AddMinutes(minutes + 30),
        Summary = summary,
    };

    /// <summary>以確認對話框的「寄出」回覆並等它完成。</summary>
    private async Task ReplyAsync(Opened opened, long message, ReadingInviteAction action)
    {
        int shown = _confirmations.Shown.Count;
        Task reply = opened.Reading.InviteActionAsync(new MessageId(message), action, _cancellationToken);
        _confirmations.Shown[shown].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await reply;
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

    private async Task<Opened> OpenAsync(long thread, Action<ReadingCard>? changedCard = null, bool expandAll = false, bool navigator = true)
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
            invites: _invites,
            calendarNavigator: navigator ? _navigator : null,
            inviteActions: _calendarActions ? _actions : null,
            proposalDialog: _calendarActions ? _dialog : null);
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

    /// <summary>記下被要求顯示的發生。</summary>
    private sealed class RecordingNavigator : ICalendarOccurrenceNavigator
    {
        public List<CalendarOccurrenceTarget> Shown { get; } = [];

        public void ShowOccurrence(CalendarOccurrenceTarget target) => Shown.Add(target);
    }

    /// <summary>由測試控制的邀請：記得被詢問的郵件與回覆的要求；回覆排入後答案改為送出的答案。</summary>
    private sealed class FakeInvites : IMessageInvites
    {
        public event EventHandler? CalendarChanged;

        /// <summary>只重新讀取行事曆部分時傳回的值；沒有時沿用邀請原本的行事曆部分。</summary>
        public Dictionary<MessageId, InviteCalendar?> Calendars { get; } = [];

        public List<MessageId> CalendarRequests { get; } = [];

        public void RaiseCalendarChanged() => CalendarChanged?.Invoke(this, EventArgs.Empty);

        public Task<InviteCalendar?> GetCalendarAsync(MessageId message, CancellationToken cancellationToken = default)
        {
            CalendarRequests.Add(message);
            return Task.FromResult(Calendars.TryGetValue(message, out InviteCalendar? calendar) ? calendar : _invites.GetValueOrDefault(message)?.Calendar);
        }

        public Task<CalendarWriteResult?> AddToCalendarAsync(MessageId message, CancellationToken cancellationToken = default) =>
            Task.FromResult<CalendarWriteResult?>(null);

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

    /// <summary>卡片的行事曆動作的替身：記錄呼叫，結果由測試設定。</summary>
    private sealed class FakeInviteActions : IInviteCalendarActions
    {
        public List<string> Calls { get; } = [];

        public CalendarProposal? Proposed { get; private set; }

        public CalendarEventEditResult? Accepted { get; set; } = new(CalendarEditOutcome.Queued);

        public Task<CalendarProposalOutcome> ProposeAsync(MessageId message, CalendarProposal proposal, CancellationToken cancellationToken = default)
        {
            Calls.Add($"propose {message.Value}");
            Proposed = proposal;
            return Task.FromResult(CalendarProposalOutcome.Queued);
        }

        public Task<CalendarEventEditResult?> AcceptProposalAsync(MessageId message, CancellationToken cancellationToken = default)
        {
            Calls.Add($"accept {message.Value}");
            return Task.FromResult(Accepted);
        }

        public Task<CalendarProposalOutcome> DeclineProposalAsync(MessageId message, CancellationToken cancellationToken = default)
        {
            Calls.Add($"decline {message.Value}");
            return Task.FromResult(CalendarProposalOutcome.Queued);
        }

        public Task<CalendarEventEditResult?> RemoveCancelledAsync(MessageId message, CancellationToken cancellationToken = default)
        {
            Calls.Add($"remove {message.Value}");
            return Task.FromResult<CalendarEventEditResult?>(new CalendarEventEditResult(CalendarEditOutcome.Queued));
        }
    }

    /// <summary>提議新時間的對話框的替身：記下詢問，傳回測試設定的提議（沒有設定時是取消）。</summary>
    private sealed class FakeProposalDialog : ICalendarProposalDialog
    {
        public List<CalendarProposalRequest> Asked { get; } = [];

        public CalendarProposal? Next { get; set; }

        public Task<CalendarProposal?> AskAsync(CalendarProposalRequest request)
        {
            Asked.Add(request);
            return Task.FromResult(Next);
        }
    }
}
