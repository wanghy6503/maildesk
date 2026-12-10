using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Compose;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading;

public sealed class ReadingViewModelTests : IDisposable
{
    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");
    private static readonly EmailAddress Bob = new("黃柏翰", "bohan@example.org");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FakeRenderer _renderer = new();
    private readonly FakeWatcher _watcher = new();
    private readonly FakeRemoteContent _remote = new();
    private readonly FakeContentService _content = new();
    private readonly FakeAttachmentFiles _files = new();
    private readonly RecordingConfirmationPresenter _confirmations = new();
    private readonly ManualTimeProvider _time = new(FixedTimeProvider.Thursday);

    // 帳號的同步狀態；需要它的測試在開啟討論串之前設定
    private SyncStatusViewModel? _accountStatus;

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Without_a_selection_the_reading_pane_is_empty()
    {
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            Assert.Equal(ReadingState.Empty, reading.State);
            Assert.Equal("沒有選取討論串", reading.EmptyTitle);
            Assert.NotEmpty(reading.EmptyDescription);
            Assert.Empty(reading.Items);
        }
    }

    [Fact]
    public async Task Without_accounts_the_reading_pane_explains_that_no_account_was_added()
    {
        _directory.Value = Mail.Directory();
        (ThreadListViewModel list, ReadingViewModel reading) = await Create([]);
        using (list)
        using (reading)
        {
            Assert.Equal(ReadingState.Empty, reading.State);
            Assert.Equal("尚未新增帳號", reading.EmptyTitle);
        }
    }

    [Fact]
    public async Task Unread_messages_the_last_one_and_the_last_draft_are_expanded_by_default()
    {
        Thread(1, [
            Message(11, Alice),
            Message(12, Alice, unread: true),
            Message(13, Me, draft: true),
            Message(14, Me),
            Message(15, Alice),
        ]);
        foreach (long id in new long[] { 11, 12, 13, 14, 15 })
        {
            _bodies.Available(id, $"內文 {id}");
        }

        using Opened opened = await OpenAsync(1);

        Assert.Equal(ReadingState.Thread, opened.Reading.State);
        Assert.Equal([false, true, true, false, true], Cards(opened).Select(card => card.Expanded));

        // 最後一封顯示的郵件不能摺疊
        Assert.Equal([true, true, true, true, false], Cards(opened).Select(card => card.Collapsible));
    }

    [Fact]
    public async Task Messages_only_in_junk_or_trash_are_hidden_with_a_notice_that_can_be_opened()
    {
        Thread(1, [
            Message(11, Alice),
            Message(12, Alice, onlyDiscarded: true),
            Message(13, Alice, onlyDiscarded: true),
            Message(14, Alice),
        ]);
        using Opened opened = await OpenAsync(1);

        Assert.Equal([11, 14], Cards(opened).Select(card => card.Message.Value));
        Assert.Equal("已隱藏 2 封在垃圾桶或垃圾郵件中的郵件", opened.Reading.HiddenNotice);

        await opened.Reading.ShowHiddenAsync(_cancellationToken);

        Assert.Equal([11, 12, 13, 14], Cards(opened).Select(card => card.Message.Value));
        Assert.Null(opened.Reading.HiddenNotice);
    }

    [Fact]
    public async Task Three_or_more_collapsed_messages_after_the_first_become_a_group_that_expands_them_all()
    {
        Thread(1, [.. Enumerable.Range(11, 7).Select(id => Message(id, Alice))]);
        using Opened opened = await OpenAsync(1);

        ReadingGroupItem group = Assert.Single(opened.Reading.Items.OfType<ReadingGroupItem>());
        Assert.Equal("5 封較早的郵件", group.Label);
        Assert.Equal([11, 17], Cards(opened).Select(card => card.Message.Value));

        await opened.Reading.ExpandGroupAsync(group.GroupId, _cancellationToken);

        // 群組內的五封全部展開；群組之外的第一封維持原本的狀態
        Assert.Empty(opened.Reading.Items.OfType<ReadingGroupItem>());
        Assert.Equal([11, 12, 13, 14, 15, 16, 17], Cards(opened).Select(card => card.Message.Value));
        Assert.Equal([false, true, true, true, true, true, true], Cards(opened).Select(card => card.Expanded));
    }

    [Fact]
    public async Task Expand_all_and_collapse_all_keep_the_last_message_expanded()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice), Message(13, Alice)]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.ExpandAllAsync(_cancellationToken);
        Assert.All(Cards(opened), card => Assert.True(card.Expanded));

        opened.Reading.CollapseAll();

        Assert.Equal([false, false, true], Cards(opened).Select(card => card.Expanded));
    }

    [Fact]
    public async Task Expanding_a_message_reads_and_renders_its_body()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice)]);
        _bodies.Available(11, "第一封");
        _bodies.Available(12, "第二封");
        using Opened opened = await OpenAsync(1);
        Assert.Equal(ReadingBodyKind.None, Card(opened, 11).Body.Kind);

        await opened.Reading.SetExpandedAsync(new MessageId(11), expanded: true, _cancellationToken);

        ReadingCard card = Card(opened, 11);
        Assert.True(card.Expanded);
        Assert.Equal(ReadingBodyKind.Frame, card.Body.Kind);
        Assert.Equal("<p>第一封</p>", card.Body.FrameContent);
    }

    [Fact]
    public async Task A_message_with_only_headers_is_requested_and_shows_a_skeleton_until_it_arrives()
    {
        Thread(1, [Message(11, Alice, body: BodyAvailability.HeadersOnly)]);
        _bodies.State(11, BodyReadState.NotDownloaded);
        _content.BodyOutcome = ContentOutcome.Completed;
        var states = new List<ReadingBodyKind>();

        using Opened opened = await OpenAsync(1, card => states.Add(card.Body.Kind));

        // 請求時是骨架，下載完成之後是框架
        Assert.Contains(ReadingBodyKind.Loading, states);
        Assert.Equal(new MessageId(11), Assert.Single(_content.BodyRequests).Displayed);
    }

    [Theory]
    [InlineData(ContentOutcome.NeedsConnection, "需要連線才能下載這封郵件", true)]
    [InlineData(ContentOutcome.AccountNotSyncing, "這個帳號目前無法下載郵件；請查看資料夾窗格中的帳號狀態", false)]
    [InlineData(ContentOutcome.AccountError, "這個帳號目前無法下載郵件；請查看資料夾窗格中的帳號狀態", false)]
    [InlineData(ContentOutcome.NotOnServer, "伺服器上已找不到這封郵件", false)]
    [InlineData(ContentOutcome.Failed, "無法下載這封郵件", true)]
    public async Task Every_download_outcome_has_its_own_notice(ContentOutcome outcome, string expected, bool canRetry)
    {
        Thread(1, [Message(11, Alice, body: BodyAvailability.HeadersOnly)]);
        _bodies.State(11, BodyReadState.NotDownloaded);
        _content.BodyOutcome = outcome;

        using Opened opened = await OpenAsync(1);

        ReadingNotice notice = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.BodyUnavailable);
        Assert.Equal(expected, notice.Text);
        Assert.Equal(canRetry, notice.Actions.Any(action => action.Label == "重試"));
    }

    [Theory]
    [InlineData(ContentOutcome.AccountNotSyncing)]
    [InlineData(ContentOutcome.AccountError)]
    public async Task An_account_problem_shows_the_status_of_the_account_and_its_actions_instead_of_a_retry(ContentOutcome outcome)
    {
        var sync = new FakeMailSyncService();
        using SyncStatusViewModel status = Mail.Sync(sync);
        sync.Publish(Mail.Work, AccountSyncState.NeedsReauthorization, new MailError(MailErrorReason.CredentialRejected));
        var requested = new List<string>();
        status.CommandRequested += (_, command) => requested.Add(command);
        _accountStatus = status;
        Thread(1, [Message(11, Alice, body: BodyAvailability.HeadersOnly)]);
        _bodies.State(11, BodyReadState.NotDownloaded);
        _content.BodyOutcome = outcome;

        using Opened opened = await OpenAsync(1);

        ReadingNotice notice = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.BodyUnavailable);
        Assert.Equal("這個帳號目前無法下載郵件", notice.Text);
        Assert.Equal(["伺服器拒絕了密碼或權杖，請重新登入。"], notice.Details);
        ReadingNoticeAction signIn = Assert.Single(notice.Actions);
        Assert.Equal("重新登入", signIn.Label);

        // 卡片沒有的動作不執行；卡片上的動作與資料夾窗格的帳號節點一樣以命令執行，作用在這個帳號
        await opened.Reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.BodyUnavailable, "account-Enable", _cancellationToken);
        Assert.Empty(requested);
        await opened.Reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.BodyUnavailable, signIn.Id, _cancellationToken);
        Assert.Equal([CommandIds.AccountSignInAgain], requested);
        Assert.Equal(Mail.Work, status.ActionAccount);
        Assert.Single(_content.BodyRequests);
    }

    [Fact]
    public async Task The_card_follows_the_current_status_of_the_account_and_ignores_progress()
    {
        var sync = new FakeMailSyncService();
        using SyncStatusViewModel status = Mail.Sync(sync);
        sync.Publish(Mail.Work, AccountSyncState.Disabled);
        _accountStatus = status;
        Thread(1, [Message(11, Alice, body: BodyAvailability.HeadersOnly)]);
        _bodies.State(11, BodyReadState.NotDownloaded);
        _content.BodyOutcome = ContentOutcome.AccountNotSyncing;
        var changes = new List<ReadingCard>();
        using Opened opened = await OpenAsync(1);
        opened.Reading.CardChanged += (_, e) => changes.Add(Card(opened, e.Message.Value));
        ReadingNotice disabled = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.BodyUnavailable);
        Assert.Equal(["這個帳號已停用，不會收發郵件。"], disabled.Details);
        Assert.Equal(["啟用"], disabled.Actions.Select(action => action.Label));

        sync.Publish(Mail.Work, AccountSyncState.Offline, new MailError(MailErrorReason.Unreachable));

        ReadingNotice offline = Assert.Single(Assert.Single(changes).Notices, note => note.Kind == ReadingNoticeKind.BodyUnavailable);
        Assert.Equal(["無法連線到伺服器，稍後會自動重試。"], offline.Details);
        await opened.Reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.BodyUnavailable, Assert.Single(offline.Actions).Id, _cancellationToken);
        Assert.Equal([Mail.Work], sync.RetryCalls);

        // 同步中與已是最新不是帳號的問題：只說明帳號目前無法下載；同步的進度不重新產生卡片
        sync.Publish(Mail.Work, AccountSyncState.Syncing, activity: new SyncActivity(SyncActivityKind.SyncingFolder, SyncPass.Full, null, null, 1, 10));
        sync.Publish(Mail.Work, AccountSyncState.Syncing, activity: new SyncActivity(SyncActivityKind.SyncingFolder, SyncPass.Full, null, null, 5, 10));
        sync.Publish(Mail.Work, AccountSyncState.Synced);

        Assert.Equal(2, changes.Count);
        ReadingNotice settled = Assert.Single(changes[1].Notices, note => note.Kind == ReadingNoticeKind.BodyUnavailable);
        Assert.Equal("這個帳號目前無法下載郵件；請查看資料夾窗格中的帳號狀態", settled.Text);
        Assert.Empty(settled.Details);
        Assert.Empty(settled.Actions);
    }

    [Fact]
    public async Task A_message_with_no_text_part_says_so()
    {
        Thread(1, [Message(11, Alice)]);
        _bodies.Results[new MessageId(11)] = new BodyReadResult(BodyReadState.Available, [], []);

        using Opened opened = await OpenAsync(1);

        ReadingBody body = Card(opened, 11).Body;
        Assert.Equal(ReadingBodyKind.Message, body.Kind);
        Assert.Equal("這封郵件沒有文字內容", body.Text);
    }

    [Fact]
    public async Task Content_that_is_missing_is_requested_once_more_before_it_counts_as_a_failure()
    {
        Thread(1, [Message(11, Alice)]);
        _bodies.State(11, BodyReadState.Missing);

        using Opened opened = await OpenAsync(1);

        // 一次原本的讀取加上修正參照之後的一次重讀
        Assert.Equal(2, _bodies.Reads.Count(read => read.Value == 11));
        Assert.Contains(Card(opened, 11).Notices, notice => notice.Kind == ReadingNoticeKind.BodyUnavailable);
    }

    [Fact]
    public async Task A_message_that_has_disappeared_removes_its_card()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice)]);
        _bodies.Available(11);
        _bodies.State(12, BodyReadState.NotFound);
        var removed = new List<MessageId>();

        using Opened opened = await OpenAsync(1, removedCard: removed.Add);

        Assert.Equal([new MessageId(12)], removed);
        Assert.Equal([11], Cards(opened).Select(card => card.Message.Value));
    }

    [Fact]
    public async Task Blocked_remote_content_offers_both_allowances_and_the_sender_one_is_remembered()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice)]);
        _bodies.Available(11);
        _bodies.Available(12);
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = "<p>內容</p>",
            FrameCsp = "default-src 'none'",
            RemoteResourceCount = 2,
            RemoteContentShown = request.Context.RemoteContentAllowed,
            TrackersRemoved = 3,
        };
        using Opened opened = await OpenAsync(1);
        await opened.Reading.ExpandAllAsync(_cancellationToken);

        ReadingNotice notice = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.RemoteContent);
        Assert.Equal("已阻擋遠端內容", notice.Text);
        Assert.Equal(["已移除 3 個追蹤像素"], notice.Details);
        Assert.Equal(
            ["顯示這封郵件的遠端內容", "一律顯示來自 yuting@example.com 的遠端內容"],
            notice.Actions.Select(action => action.Label));

        await opened.Reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.RemoteContent, notice.Actions[1].Id, _cancellationToken);

        Assert.Contains("yuting@example.com", _remote.Allowed);
        Assert.Equal("已顯示這封郵件的遠端內容", Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.RemoteContent).Text);
        Assert.Equal("已顯示這封郵件的遠端內容", Assert.Single(Card(opened, 12).Notices, note => note.Kind == ReadingNoticeKind.RemoteContent).Text);
    }

    [Fact]
    public async Task Allowing_remote_content_for_one_message_only_affects_that_message()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice)]);
        _bodies.Available(11);
        _bodies.Available(12);
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = "<p>內容</p>",
            FrameCsp = "default-src 'none'",
            RemoteResourceCount = 1,
            RemoteContentShown = request.Context.RemoteContentAllowed,
        };
        using Opened opened = await OpenAsync(1);
        await opened.Reading.ExpandAllAsync(_cancellationToken);

        await opened.Reading.NoticeActionAsync(new MessageId(12), ReadingNoticeKind.RemoteContent, "remote-once", _cancellationToken);

        Assert.Empty(_remote.Allowed);
        Assert.Equal("已顯示這封郵件的遠端內容", Assert.Single(Card(opened, 12).Notices).Text);
        Assert.Equal("已阻擋遠端內容", Assert.Single(Card(opened, 11).Notices).Text);
    }

    [Fact]
    public async Task A_message_with_a_junk_copy_never_fetches_remote_content_and_has_no_allowance()
    {
        Thread(1, [Message(11, Alice, junk: true)]);
        _bodies.Available(11);
        _remote.Allow(Alice.Address);
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = "<p>內容</p>",
            FrameCsp = "default-src 'none'",
            RemoteResourceCount = 1,
            RemoteContentShown = false,
        };

        using Opened opened = await OpenAsync(1);

        ReadingNotice notice = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.RemoteContent);
        Assert.Equal("這封郵件有副本在垃圾郵件中，一律不取得遠端內容", notice.Text);
        Assert.Empty(notice.Actions);
        Assert.True(Assert.Single(_renderer.Requests).Context.HasJunkPlacement);
    }

    [Fact]
    public async Task Every_suspicious_check_is_reported_on_the_card_that_fails_it()
    {
        Thread(1, [
            Message(11, Alice),
            Message(12, new EmailAddress("支援 service@bank.example", "noreply@evil.example"), replyTo: [Bob], junk: true),
        ]);
        _bodies.Available(11);
        _bodies.Available(12);
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = "<p>內容</p>",
            FrameCsp = "default-src 'none'",
            DeceptiveLinkCount = request.Message.Value == 12 ? 2 : 0,
        };
        using Opened opened = await OpenAsync(1);
        await opened.Reading.ExpandAllAsync(_cancellationToken);

        Assert.DoesNotContain(Card(opened, 11).Notices, notice => notice.Kind == ReadingNoticeKind.Suspicious);
        ReadingNotice suspicious = Assert.Single(Card(opened, 12).Notices, notice => notice.Kind == ReadingNoticeKind.Suspicious);
        Assert.Equal("這封郵件有可疑之處", suspicious.Text);
        Assert.Equal(
            [
                "回覆至的網域與寄件者的網域不同",
                "寄件者的名稱中有另一個電子郵件位址",
                "郵件中的連結文字與實際前往的網址不同",
                "這封郵件有副本在垃圾郵件中",
            ],
            suspicious.Details);
    }

    [Fact]
    public async Task A_truncated_message_offers_the_full_content_and_renders_it_untruncated()
    {
        Thread(1, [Message(11, Alice)]);
        _bodies.Available(11);
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = "<p>內容</p>",
            FrameCsp = "default-src 'none'",
            Truncated = !request.Untruncated,
        };
        using Opened opened = await OpenAsync(1);

        ReadingNotice notice = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.Truncated);
        Assert.Equal("顯示完整內容", Assert.Single(notice.Actions).Label);

        await opened.Reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.Truncated, notice.Actions[0].Id, _cancellationToken);

        Assert.True(_renderer.Requests[^1].Untruncated);
        Assert.DoesNotContain(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.Truncated);
    }

    [Fact]
    public async Task Data_problems_from_the_pipeline_become_one_notice_with_a_detail_for_each_kind()
    {
        Thread(1, [Message(11, Alice)]);
        _bodies.Available(11);
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = "<p>內容</p>",
            FrameCsp = "default-src 'none'",
            Problems =
            [
                new RenderProblem(RenderProblemKind.InlineImageMissing, "2"),
                new RenderProblem(RenderProblemKind.InlineImageMissing, "3"),
                new RenderProblem(RenderProblemKind.NestingTooDeep),
            ],
        };

        using Opened opened = await OpenAsync(1);

        ReadingNotice notice = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.DataProblem);
        Assert.Equal("部分內容無法顯示", notice.Text);
        Assert.Equal(["找不到郵件中參照的內嵌圖片", "內容的結構過深，已改以文字顯示"], notice.Details);
    }

    [Fact]
    public async Task Attachments_list_their_state_size_and_icon_including_inline_parts_the_body_did_not_use()
    {
        Thread(1, [Message(11, Alice, attachments:
        [
            new AttachmentInfo("報價單.pdf", 12_345, "application/pdf") { Section = "2" },
            new AttachmentInfo("setup.exe", 2_400_000, "application/octet-stream") { Section = "3", IsDownloaded = true },
        ])]);
        _bodies.Results[new MessageId(11)] = new BodyReadResult(
            BodyReadState.Available,
            [new BodyText("1", BodyTextFormat.PlainText, "內文")],
            [new InlinePartInfo("4", "<logo@test>", "image/png", 2048, true)]);
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = "<p>內文</p>",
            FrameCsp = "default-src 'none'",
            InlineSectionsForAttachments = ["4"],
        };

        using Opened opened = await OpenAsync(1);

        IReadOnlyList<ReadingAttachment> attachments = Card(opened, 11).Attachments;
        Assert.Equal(["2", "3", "4"], attachments.Select(attachment => attachment.Section));
        Assert.Equal(["報價單.pdf", "setup.exe", "附件.png"], attachments.Select(attachment => attachment.Name));
        Assert.Equal(["pdf", "executable", "image"], attachments.Select(attachment => attachment.Icon));
        Assert.Equal(
            [ReadingAttachmentState.NotDownloaded, ReadingAttachmentState.Downloaded, ReadingAttachmentState.Downloaded],
            attachments.Select(attachment => attachment.State));
        Assert.Equal(["12 KB", "2.3 MB", "2 KB"], attachments.Select(attachment => attachment.SizeText));
    }

    [Fact]
    public async Task Saving_an_attachment_writes_the_sanitized_name_to_the_chosen_file()
    {
        Thread(1, [Message(11, Alice, attachments: [new AttachmentInfo("../報價單.pdf", 12, "application/pdf") { Section = "2" }])]);
        _bodies.Available(11);
        _files.SaveFile = @"C:\out\報價單.pdf";
        using Opened opened = await OpenAsync(1);

        await opened.Reading.AttachmentActionAsync(new MessageId(11), "2", ReadingAttachmentAction.Save, _cancellationToken);

        Assert.Equal(["報價單.pdf"], _files.SuggestedNames);
        (string _, string path, byte[] content) = Assert.Single(_files.Written);
        Assert.Equal(@"C:\out\報價單.pdf", path);
        Assert.Equal(_content.PartContent, content);
        Assert.Equal(ReadingAttachmentState.Downloaded, Attachment(opened, 11, "2").State);
    }

    [Fact]
    public async Task Saving_all_attachments_writes_every_one_into_the_chosen_folder()
    {
        Thread(1, [Message(11, Alice, attachments:
        [
            new AttachmentInfo("a.pdf", 1, "application/pdf") { Section = "2" },
            new AttachmentInfo("b.txt", 1, "text/plain") { Section = "3" },
        ])]);
        _bodies.Available(11);
        _files.SaveFolder = @"C:\out";
        using Opened opened = await OpenAsync(1);

        await opened.Reading.SaveAllAttachmentsAsync(new MessageId(11), _cancellationToken);

        Assert.Equal([(@"C:\out", "a.pdf"), (@"C:\out", "b.txt")], _files.Written.Select(entry => (entry.Folder, entry.Name)));
    }

    [Fact]
    public async Task A_failed_download_leaves_the_attachment_in_the_failed_state()
    {
        Thread(1, [Message(11, Alice, attachments: [new AttachmentInfo("a.pdf", 1, "application/pdf") { Section = "2" }])]);
        _bodies.Available(11);
        _files.SaveFile = @"C:\out\a.pdf";
        _content.PartOutcome = ContentOutcome.Failed;
        using Opened opened = await OpenAsync(1);

        await opened.Reading.AttachmentActionAsync(new MessageId(11), "2", ReadingAttachmentAction.Save, _cancellationToken);

        Assert.Equal(ReadingAttachmentState.Failed, Attachment(opened, 11, "2").State);
    }

    [Fact]
    public async Task A_cancelled_download_returns_the_attachment_to_not_downloaded()
    {
        Thread(1, [Message(11, Alice, attachments: [new AttachmentInfo("a.pdf", 1, "application/pdf") { Section = "2" }])]);
        _bodies.Available(11);
        _files.SaveFile = @"C:\out\a.pdf";
        _content.CancelPart = true;
        using Opened opened = await OpenAsync(1);

        await opened.Reading.AttachmentActionAsync(new MessageId(11), "2", ReadingAttachmentAction.Save, _cancellationToken);

        Assert.Equal(ReadingAttachmentState.NotDownloaded, Attachment(opened, 11, "2").State);
    }

    [Fact]
    public async Task Download_progress_is_reported_on_the_attachment_while_it_runs()
    {
        Thread(1, [Message(11, Alice, attachments: [new AttachmentInfo("a.pdf", 1, "application/pdf") { Section = "2" }])]);
        _bodies.Available(11);
        _files.SaveFile = @"C:\out\a.pdf";
        _content.PartProgress = [new ContentDownloadProgress(250, 1000)];
        var progress = new List<double?>();
        using Opened opened = await OpenAsync(1, card =>
        {
            lock (progress)
            {
                progress.AddRange(card.Attachments.Select(a => a.Progress));
            }
        });

        await opened.Reading.AttachmentActionAsync(new MessageId(11), "2", ReadingAttachmentAction.Save, _cancellationToken);

        // 進度經由 Progress<T> 排入同步內容後才回報，動作完成時回呼不一定已經執行
        await ComposeTest.EventuallyAsync(() =>
        {
            lock (progress)
            {
                return progress.Contains(25d);
            }
        });
    }

    [Fact]
    public async Task Opening_a_dangerous_attachment_asks_first_and_shows_its_real_extension()
    {
        Thread(1, [Message(11, Alice, attachments: [new AttachmentInfo("invoice\u202Efdp.exe", 1, "application/octet-stream") { Section = "2" }])]);
        _bodies.Available(11);
        using Opened opened = await OpenAsync(1);

        Task open = opened.Reading.AttachmentActionAsync(new MessageId(11), "2", ReadingAttachmentAction.Open, _cancellationToken);

        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> answer) = Assert.Single(_confirmations.Shown);
        Assert.Equal("這個附件可能有危險", dialog.Title);
        Assert.Contains(".exe", dialog.Message, StringComparison.Ordinal);
        Assert.Null(dialog.DontAskAgainText);
        answer.SetResult(new ConfirmationResult(ConfirmationChoice.Cancel, false));
        await open;

        Assert.Empty(_files.Opened);
        Assert.Empty(_files.Written);
    }

    [Fact]
    public async Task A_safe_attachment_is_downloaded_into_the_open_cache_and_handed_to_the_system()
    {
        Thread(1, [Message(11, Alice, attachments: [new AttachmentInfo("報告.pdf", 1, "application/pdf") { Section = "2" }])]);
        _bodies.Available(11);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.AttachmentActionAsync(new MessageId(11), "2", ReadingAttachmentAction.Open, _cancellationToken);

        Assert.Empty(_confirmations.Shown);
        Assert.Equal(1, _files.OpenFoldersCreated);
        Assert.Equal([("open", "報告.pdf")], _files.Written.Select(entry => (entry.Folder, entry.Name)));
        Assert.Equal(["open/報告.pdf"], _files.Opened);
    }

    [Fact]
    public async Task A_data_change_reloads_the_thread_and_keeps_the_expansion_the_user_chose()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice), Message(13, Alice)]);
        _bodies.Available(11);
        _bodies.Available(12);
        _bodies.Available(13);
        using Opened opened = await OpenAsync(1);
        await opened.Reading.SetExpandedAsync(new MessageId(11), expanded: true, _cancellationToken);
        Assert.Equal([true, false, true], Cards(opened).Select(card => card.Expanded));

        Thread(1, [Message(11, Alice), Message(12, Alice), Message(13, Alice), Message(14, Bob)]);
        _bodies.Available(14);
        _watcher.Notify(T(1));
        _time.Advance(ReadingViewModel.RefreshDelay);
        await opened.Reading.CurrentLoad;

        Assert.Equal([11, 12, 13, 14], Cards(opened).Select(card => card.Message.Value));
        Assert.Equal([true, false, false, true], Cards(opened).Select(card => card.Expanded));
    }

    [Fact]
    public async Task A_message_removed_from_the_thread_loses_its_card()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice)]);
        _bodies.Available(11);
        _bodies.Available(12);
        var removed = new List<MessageId>();
        using Opened opened = await OpenAsync(1, removedCard: removed.Add);

        Thread(1, [Message(11, Alice)]);
        _watcher.Notify(T(1));
        _time.Advance(ReadingViewModel.RefreshDelay);
        await opened.Reading.CurrentLoad;

        Assert.Equal([new MessageId(12)], removed);
        Assert.Equal([11], Cards(opened).Select(card => card.Message.Value));
    }

    [Fact]
    public async Task Showing_original_colours_renders_every_expanded_message_again()
    {
        Thread(1, [Message(11, Alice)]);
        _bodies.Available(11);
        using Opened opened = await OpenAsync(1);
        Assert.False(_renderer.Requests[^1].Context.ShowOriginalColors);

        opened.Reading.ToggleOriginalColors();
        await opened.Reading.CurrentLoad;

        Assert.True(opened.Reading.ShowOriginalColors);
        Assert.True(_renderer.Requests[^1].Context.ShowOriginalColors);
    }

    [Fact]
    public async Task Changing_the_colour_scheme_renders_every_expanded_message_again()
    {
        Thread(1, [Message(11, Alice)]);
        _bodies.Available(11);
        using Opened opened = await OpenAsync(1);

        opened.Reading.ColorScheme = ReaderColorScheme.Dark;
        await opened.Reading.CurrentLoad;

        Assert.Equal(ReaderColorScheme.Dark, _renderer.Requests[^1].Context.ColorScheme);
    }

    [Fact]
    public async Task The_card_header_shows_the_sender_recipients_and_detail_rows()
    {
        Thread(1, [new ThreadMessage(
            new MessageId(11),
            Alice,
            [Me, Bob, new EmailAddress("陳大文", "wen@example.org"), new EmailAddress(null, "extra@example.net")],
            [new EmailAddress("林美玲", "mei@example.org")],
            FixedTimeProvider.Thursday,
            IsUnread: false,
            IsDraft: false,
            [],
            BodyAvailability.Available)
        {
            ReplyTo = [new EmailAddress(null, "support@example.net")],
            Snippet = "第一行\n第二行",
            Locations = ["收件匣", "專案"],
        }]);
        _bodies.Available(11);

        using Opened opened = await OpenAsync(1);

        ReadingCard card = Card(opened, 11);
        Assert.Equal("張郁庭", card.Sender);
        Assert.Equal("yuting@example.com", card.SenderAddress);
        Assert.Equal("張", card.AvatarText);
        Assert.Equal("第一行", card.Snippet);
        Assert.Equal("寄給 我、黃柏翰、陳大文 與另外 2 人", card.Recipients);
        Assert.Equal(
            ["寄件者", "回覆至", "收件者", "副本", "日期", "所在位置"],
            card.Details.Select(row => row.Label));
        Assert.Equal("收件匣、專案", card.Details[^1].Value);
    }

    [Fact]
    public async Task A_draft_reply_is_placed_after_the_message_it_answers()
    {
        Thread(1, [
            Message(11, Alice, header: "<a@test>"),
            Message(12, Bob, header: "<b@test>"),
            Message(13, Me, draft: true, header: "<c@test>", inReplyTo: "<a@test>"),
        ]);
        _bodies.Available(11);
        _bodies.Available(12);
        _bodies.Available(13);

        using Opened opened = await OpenAsync(1);

        Assert.Equal([11, 13, 12], Cards(opened).Select(card => card.Message.Value));
    }

    [Fact]
    public async Task Two_or_more_selected_threads_show_the_batch_panel_with_count_and_accounts()
    {
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(
            [Mail.Thread(1, account: Mail.Work), Mail.Thread(2, account: Mail.Personal), Mail.Thread(3, account: Mail.Work)]);
        using (list)
        using (reading)
        {
            _workspace.Click(T(1));
            _workspace.Toggle(T(3));
            Assert.Equal(ReadingState.Batch, reading.State);
            Assert.Equal(2, reading.BatchCount);
            Assert.Equal("已選取 2 個討論串", reading.BatchTitle);
            Assert.Equal("來自 1 個帳號", reading.BatchAccountsText);

            _workspace.Toggle(T(2));
            Assert.Equal(3, reading.BatchCount);
            Assert.Equal("來自 2 個帳號", reading.BatchAccountsText);
        }
    }

    [Fact]
    public async Task Select_all_explains_that_only_loaded_threads_are_included()
    {
        _source.Data = _ => Mail.Threads(30);
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext(), pageSize: 10);
        await list.ActivateAsync(_cancellationToken);
        using (list)
        using (ReadingViewModel reading = Reading(list))
        {
            _workspace.SelectAll();

            Assert.Equal(ReadingState.Batch, reading.State);
            Assert.Equal("只包含已載入的 10 個討論串", reading.BatchScopeText);
        }
    }

    [Fact]
    public async Task A_thread_removed_by_another_source_stays_visible_with_a_notice_until_the_selection_changes()
    {
        Thread(2, [Message(21, Alice)], subject: "週會議程");
        Thread(3, [Message(31, Alice)], subject: "報價單");
        _bodies.Available(21);
        _bodies.Available(31);
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            _workspace.Click(T(2));
            await reading.CurrentLoad;

            _source.Last.Emit(Ids(1, 3), removed: [new ThreadRemoval(T(2), RemovalReason.OtherSource)]);

            Assert.Equal(ReadingState.Thread, reading.State);
            Assert.True(reading.IsRetained);
            Assert.Equal("這封郵件已不在目前的檢視", reading.RetainedNotice);
            Assert.Equal("週會議程", reading.Subject);

            _workspace.Click(T(3));
            await reading.CurrentLoad;
            Assert.False(reading.IsRetained);
            Assert.Equal("報價單", reading.Subject);
        }
    }

    [Fact]
    public async Task Content_of_a_thread_that_is_no_longer_selected_is_discarded()
    {
        Thread(1, [Message(11, Alice)], subject: "舊的");
        Thread(2, [Message(21, Alice)], subject: "新的");
        _bodies.Available(11);
        _bodies.Available(21);
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            _reader.HoldThreads = true;
            _workspace.Click(T(1));
            Task first = reading.CurrentLoad;
            _workspace.Click(T(2));
            Task second = reading.CurrentLoad;

            _reader.Release(T(2));
            await second;
            _reader.Release(T(1));
            await first;

            Assert.Equal("新的", reading.Subject);
            Assert.Equal([21], reading.Items.OfType<ReadingCardItem>().Select(item => item.Card.Message.Value));
        }
    }

    [Fact]
    public async Task Clearing_the_selection_returns_to_the_empty_state_and_stops_watching()
    {
        Thread(1, [Message(11, Alice)]);
        _bodies.Available(11);
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            _workspace.Click(T(1));
            await reading.CurrentLoad;
            Assert.Equal(1, _watcher.WatchCount);

            _workspace.Toggle(T(1));

            Assert.Equal(ReadingState.Empty, reading.State);
            Assert.Empty(reading.Items);
            Assert.Null(reading.Subject);
            Assert.Equal(0, _watcher.WatchCount);
        }
    }

    [Fact]
    public async Task Revealing_a_message_expands_it_and_asks_the_page_to_scroll_to_it_but_ignores_other_messages()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice), Message(13, Alice)]);
        var scrolled = new List<MessageId>();
        using Opened opened = await OpenAsync(1);
        opened.Reading.ScrollToCardRequested += (_, e) => scrolled.Add(e.Message);
        Assert.False(Card(opened, 11).Expanded);

        await opened.Reading.RevealMessageAsync(new MessageId(11), _cancellationToken);
        await opened.Reading.RevealMessageAsync(new MessageId(99), _cancellationToken);

        Assert.True(Card(opened, 11).Expanded);
        Assert.Equal([new MessageId(11)], scrolled);
    }

    [Fact]
    public async Task The_header_shows_the_labels_of_the_thread_except_the_current_one_with_a_name_for_assistive_technology()
    {
        MailFolder inbox = new(new FolderId(301), "INBOX", FolderRole.Inbox, IsLabel: true, default, []);
        MailFolder work = new(new FolderId(304), "Work", FolderRole.General, IsLabel: true, default, []);
        MailFolder travel = new(new FolderId(305), "Travel", FolderRole.General, IsLabel: true, default, []);
        _directory.Value = new MailboxDirectory(
            [new AccountFolders(Mail.WorkAccount, [inbox, work, travel]), new AccountFolders(Mail.PersonalAccount, [])],
            new Dictionary<MailboxViewKind, FolderCounts>());
        Thread(1, [Message(11, Alice)]);
        _reader.Threads[T(1)] = _reader.Threads[T(1)] with { Labels = [inbox.Id, work.Id, travel.Id] };
        Thread(2, [Message(21, Alice)]);

        // 目前的檢視是統一收件匣：收件匣標籤不顯示
        using Opened opened = await OpenAsync(1);

        Assert.Equal(["Work", "Travel"], opened.Reading.HeaderLabels);
        Assert.True(opened.Reading.HasHeaderLabels);
        Assert.Equal("標籤：Work、Travel", opened.Reading.HeaderLabelsName);

        _workspace.Click(T(2));
        await opened.Reading.CurrentLoad;

        Assert.Empty(opened.Reading.HeaderLabels);
        Assert.False(opened.Reading.HasHeaderLabels);
        Assert.Null(opened.Reading.HeaderLabelsName);
    }

    private static IReadOnlyList<ReadingCard> Cards(Opened opened) =>
        [.. opened.Reading.Items.OfType<ReadingCardItem>().Select(item => item.Card)];

    private static ReadingCard Card(Opened opened, long message) =>
        Cards(opened).Single(card => card.Message.Value == message);

    private static ReadingAttachment Attachment(Opened opened, long message, string section) =>
        Card(opened, message).Attachments.Single(attachment => attachment.Section == section);

    private static ThreadMessage Message(
        long id,
        EmailAddress from,
        bool unread = false,
        bool draft = false,
        bool junk = false,
        bool onlyDiscarded = false,
        BodyAvailability body = BodyAvailability.Available,
        IReadOnlyList<AttachmentInfo>? attachments = null,
        IReadOnlyList<EmailAddress>? replyTo = null,
        string? header = null,
        string? inReplyTo = null) => new(
            new MessageId(id),
            from,
            [from == Me ? Alice : Me],
            [],
            FixedTimeProvider.Thursday.AddMinutes(id - 100),
            unread,
            draft,
            attachments ?? [],
            body)
        {
            HasJunkPlacement = junk || onlyDiscarded,
            OnlyInJunkOrTrash = onlyDiscarded,
            ReplyTo = replyTo ?? [],
            MessageIdHeader = header,
            InReplyTo = inReplyTo,
            Snippet = "摘要",
        };

    /// <summary>
    /// 放一個討論串；下載完整性是「已下載」的郵件自動有一段可讀的內文，
    /// 測試只要在這之後覆寫它想指定的結果（尚未下載、遺失、不存在）即可。
    /// </summary>
    private void Thread(long id, IReadOnlyList<ThreadMessage> messages, string subject = "合約草案")
    {
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, subject, messages);
        foreach (ThreadMessage message in messages.Where(message => message.Body == BodyAvailability.Available))
        {
            _bodies.Available(message.Id.Value, $"內文 {message.Id.Value}");
        }
    }

    private ReadingViewModel Reading(ThreadListViewModel list) => new(
        _workspace,
        list,
        _reader,
        _directory,
        _bodies,
        _renderer,
        _watcher,
        _remote,
        new ConfirmationService(_confirmations),
        _files,
        _time,
        new InlineSynchronizationContext(),
        _content,
        accountStatus: _accountStatus);

    private async Task<(ThreadListViewModel List, ReadingViewModel Reading)> Create(IReadOnlyList<ThreadSummary> threads)
    {
        _source.Data = _ => threads;
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        return (list, Reading(list));
    }

    private async Task<Opened> OpenAsync(long thread, Action<ReadingCard>? changedCard = null, Action<MessageId>? removedCard = null)
    {
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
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

        if (removedCard is not null)
        {
            reading.CardRemoved += (_, e) => removedCard(e.Message);
        }

        _workspace.Click(T(thread));
        await reading.CurrentLoad;
        return new Opened(list, reading);
    }

    /// <summary>一個已經開啟討論串的閱讀區；離開範圍時一起處置。</summary>
    private sealed record Opened(ThreadListViewModel List, ReadingViewModel Reading) : IDisposable
    {
        public void Dispose()
        {
            Reading.Dispose();
            List.Dispose();
        }
    }
}
