using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Drafts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Drafts;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading;

/// <summary>
/// 閱讀區卡片上的動作：有焦點的卡片決定逐封命令的作用對象、一般郵件卡片的回覆、全部回覆、轉寄與「更多」經由命令系統執行，
/// 草稿卡片的繼續編輯與捨棄（本機草稿與其他用戶端建立的伺服器草稿），以及衝突副本的標示。
/// </summary>
public sealed class ReadingCardActionsTests : IDisposable
{
    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FakeRenderer _renderer = new();
    private readonly FakeWatcher _watcher = new();
    private readonly FakeContentService _content = new();
    private readonly ManualTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly FakeDraftService _drafts = new();
    private readonly FakeComposeLauncher _launcher = new();
    private readonly FakeMessageCommands _commands = new();
    private readonly FakeTime _toastTime = new();
    private readonly ToastService _toasts;
    private readonly List<Exception> _failures = [];

    public ReadingCardActionsTests()
    {
        _toasts = FeedbackTest.Create(() => new ToastService(_toastTime, new RecordingAnnouncer()));
    }

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task A_local_draft_is_a_draft_card_whose_body_is_never_read_or_downloaded()
    {
        _drafts.Add(31, "Re: 合約草案");
        Thread(1, [Message(11, Alice), Message(12, Me, draft: true, localDraft: 31)]);

        using Opened opened = await OpenAsync(1);

        ReadingCard draft = Card(opened, 12);
        Assert.True(draft.Draft);
        Assert.True(draft.Expanded);
        Assert.Equal(ReadingBody.None, draft.Body);
        Assert.Empty(draft.Details);
        Assert.Equal("寄給 張郁庭", draft.Recipients);
        Assert.Equal("摘要", draft.Snippet);
        Assert.Equal([new(ReadingCardAction.ContinueDraft, null), new ReadingCardActionState(ReadingCardAction.DiscardDraft, null)], draft.Actions);
        Assert.DoesNotContain(new MessageId(12), _bodies.Reads);
        Assert.DoesNotContain(_renderer.Requests, request => request.Message == new MessageId(12));
        Assert.DoesNotContain(_content.BodyRequests, request => request.Messages.Contains(new MessageId(12)));
    }

    [Fact]
    public async Task The_original_draft_and_its_conflicting_copy_are_separate_cards_that_each_open_their_own_draft()
    {
        _drafts.Add(31, "Re: 合約草案");
        _drafts.Add(32, "Re: 合約草案（另一台電腦）", conflictOf: 31);
        Thread(1, [Message(11, Alice), Message(12, Me, draft: true, localDraft: 31), Message(13, Me, draft: true, localDraft: 32)]);

        using Opened opened = await OpenAsync(1);

        Assert.Null(Card(opened, 12).Conflict);
        Assert.Equal("衝突的版本（原本的草稿：Re: 合約草案）", Card(opened, 13).Conflict);

        await opened.Reading.CardActionAsync(new MessageId(13), ReadingCardAction.ContinueDraft, _cancellationToken);
        await opened.Reading.CardActionAsync(new MessageId(12), ReadingCardAction.ContinueDraft, _cancellationToken);

        Assert.Equal([new DraftId(32), new DraftId(31)], _launcher.Opened);
    }

    [Fact]
    public async Task A_conflicting_copy_whose_original_is_gone_is_still_marked()
    {
        _drafts.Add(32, "Re: 合約草案", conflictOf: 31);
        Thread(1, [Message(11, Alice), Message(13, Me, draft: true, localDraft: 32)]);

        using Opened opened = await OpenAsync(1);

        Assert.Equal("衝突的版本", Card(opened, 13).Conflict);
    }

    [Fact]
    public async Task Discarding_a_draft_card_offers_undo_for_ten_seconds()
    {
        _drafts.Add(31, "Re: 合約草案");
        Thread(1, [Message(11, Alice), Message(12, Me, draft: true, localDraft: 31)]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.CardActionAsync(new MessageId(12), ReadingCardAction.DiscardDraft, _cancellationToken);

        Assert.Equal(["discard 31"], _drafts.Calls);
        Toast toast = Assert.IsType<Toast>(_toasts.CurrentToast);
        Assert.Equal("已捨棄草稿", toast.Message);
        Assert.Equal("復原", toast.Action?.Label);
        Assert.Equal(TimeSpan.FromSeconds(10), toast.Duration);

        await _toasts.InvokeActionAsync();

        Assert.Equal(["discard 31", "undo 31"], _drafts.Calls);
        Assert.Equal("已復原草稿", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task The_undo_toast_disappears_after_ten_seconds()
    {
        _drafts.Add(31, "Re: 合約草案");
        Thread(1, [Message(11, Alice), Message(12, Me, draft: true, localDraft: 31)]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.CardActionAsync(new MessageId(12), ReadingCardAction.DiscardDraft, _cancellationToken);
        _toastTime.Advance(9.9);
        Assert.NotNull(_toasts.CurrentToast);
        _toastTime.Advance(0.2);

        Assert.Null(_toasts.CurrentToast);
    }

    [Fact]
    public async Task An_undo_that_comes_too_late_says_the_draft_can_no_longer_be_restored()
    {
        _drafts.Add(31, "Re: 合約草案");
        _drafts.UndoResult = false;
        Thread(1, [Message(11, Alice), Message(12, Me, draft: true, localDraft: 31)]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.CardActionAsync(new MessageId(12), ReadingCardAction.DiscardDraft, _cancellationToken);
        await _toasts.InvokeActionAsync();

        Assert.Equal("草稿已無法復原", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task A_server_draft_from_another_client_is_adopted_before_it_is_opened()
    {
        Thread(1, [Message(11, Alice), Message(14, Me, draft: true)]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.CardActionAsync(new MessageId(14), ReadingCardAction.ContinueDraft, _cancellationToken);

        Assert.Equal(["adopt 14"], _drafts.Calls);
        Assert.Equal([new DraftId(800)], _launcher.Opened);
        Assert.Null(Card(opened, 14).Conflict);
    }

    [Fact]
    public async Task A_server_draft_that_cannot_be_downloaded_is_not_opened_and_the_reason_is_shown()
    {
        _drafts.AdoptResult = new DraftAdoptResult(DraftAdoptStatus.ContentUnavailable, null);
        Thread(1, [Message(11, Alice), Message(14, Me, draft: true)]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.CardActionAsync(new MessageId(14), ReadingCardAction.ContinueDraft, _cancellationToken);

        Assert.Empty(_launcher.Opened);
        Assert.Equal("需要連線下載這份草稿的內容才能編輯", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Discarding_a_server_draft_records_a_tombstone_that_undo_restores()
    {
        Thread(1, [Message(11, Alice), Message(14, Me, draft: true)]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.CardActionAsync(new MessageId(14), ReadingCardAction.DiscardDraft, _cancellationToken);
        await _toasts.InvokeActionAsync();

        Assert.Equal(["discard server 14", "undo 900"], _drafts.Calls);
    }

    [Fact]
    public async Task Without_a_compose_interface_continue_editing_is_unavailable_with_a_reason()
    {
        _drafts.Add(31, "Re: 合約草案");
        Thread(1, [Message(11, Alice), Message(12, Me, draft: true, localDraft: 31)]);

        using Opened opened = await OpenAsync(1, launcher: false);

        Assert.Equal("撰寫功能尚未提供", Card(opened, 12).Actions[0].UnavailableReason);
        await opened.Reading.CardActionAsync(new MessageId(12), ReadingCardAction.ContinueDraft, _cancellationToken);
        Assert.Equal("撰寫功能尚未提供", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Message_cards_offer_reply_reply_all_forward_and_more_with_the_command_system_availability()
    {
        _commands.Reasons[(ReadingMessageCommandIds.ReplyAll, 11)] = "這封郵件沒有其他收件者";
        Thread(1, [Message(11, Alice), Message(12, Alice)]);

        using Opened opened = await OpenAsync(1);

        Assert.Equal(
            [
                new ReadingCardActionState(ReadingCardAction.Reply, null),
                new ReadingCardActionState(ReadingCardAction.ReplyAll, "這封郵件沒有其他收件者"),
                new ReadingCardActionState(ReadingCardAction.Forward, null),
                new ReadingCardActionState(ReadingCardAction.More, null),
            ],
            Card(opened, 11).Actions);
        Assert.Null(Card(opened, 12).Actions[1].UnavailableReason);
    }

    [Fact]
    public async Task A_card_button_runs_its_command_on_that_card_and_makes_it_the_focused_message()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice), Message(13, Alice)]);
        using Opened opened = await OpenAsync(1);
        _workspace.Focus.NotifyFocused(FocusRegion.Reading, null);

        await opened.Reading.CardActionAsync(new MessageId(12), ReadingCardAction.ReplyAll, _cancellationToken);
        await opened.Reading.CardActionAsync(new MessageId(11), ReadingCardAction.More, _cancellationToken);

        Assert.Equal(["run message.replyAll 1/12", "menu 1/11"], _commands.Calls);
        Assert.Equal(new MessageId(11), opened.Reading.FocusedMessage);
        Assert.Equal(new MessageTarget(T(1), new MessageId(11)), _workspace.TargetMessage);
    }

    [Fact]
    public async Task Card_actions_that_do_not_apply_to_the_card_do_nothing()
    {
        _drafts.Add(31, "Re: 合約草案");
        Thread(1, [Message(11, Alice), Message(12, Me, draft: true, localDraft: 31)]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.CardActionAsync(new MessageId(12), ReadingCardAction.Reply, _cancellationToken);
        await opened.Reading.CardActionAsync(new MessageId(11), ReadingCardAction.DiscardDraft, _cancellationToken);
        await opened.Reading.CardActionAsync(new MessageId(99), ReadingCardAction.Reply, _cancellationToken);

        Assert.Empty(_commands.Calls);
        Assert.Empty(_drafts.Calls);
        Assert.Empty(_launcher.Opened);
    }

    [Fact]
    public async Task The_focused_card_is_the_target_of_per_message_commands_and_without_one_the_last_message_is()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice), Message(13, Alice)]);
        using Opened opened = await OpenAsync(1);
        _workspace.Focus.NotifyFocused(FocusRegion.Reading, null);

        Assert.Equal(new MessageTarget(T(1), null), _workspace.TargetMessage);
        Assert.Equal(new MessageId(13), opened.Reading.LastMessage);

        opened.Reading.SetFocusedMessage(new MessageId(12));
        Assert.Equal(new MessageTarget(T(1), new MessageId(12)), _workspace.TargetMessage);

        // 不在這個討論串中的郵件不算
        opened.Reading.SetFocusedMessage(new MessageId(99));
        Assert.Null(opened.Reading.FocusedMessage);
        Assert.Equal(new MessageTarget(T(1), null), _workspace.TargetMessage);

        opened.Reading.SetFocusedMessage(new MessageId(12));
        opened.Reading.SetFocusedMessage(null);
        Assert.Equal(new MessageTarget(T(1), null), _workspace.TargetMessage);
    }

    [Fact]
    public async Task A_command_bound_to_a_single_message_receives_the_focused_card()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice), Message(13, Alice)]);
        using Opened opened = await OpenAsync(1);
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        var received = new List<MessageTarget>();
        registry.Bind(CommandIds.MessageMarkUnread, target => received.Add((MessageTarget)target!.Items[0]));
        var dispatcher = new CommandDispatcher(registry, new WorkspaceTargets(_workspace));

        _workspace.Focus.NotifyFocused(FocusRegion.Reading, null);
        opened.Reading.SetFocusedMessage(new MessageId(12));
        dispatcher.Execute(CommandIds.MessageMarkUnread);

        // 焦點回到清單時不再是閱讀區的卡片
        _workspace.Focus.NotifyFocused(FocusRegion.List, null);
        dispatcher.Execute(CommandIds.MessageMarkUnread);

        Assert.Equal([new MessageTarget(T(1), new MessageId(12)), new MessageTarget(T(1), null)], received);
    }

    [Fact]
    public async Task The_focused_message_is_forgotten_when_its_card_disappears_or_another_thread_is_shown()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice), Message(13, Alice)]);
        Thread(2, [Message(21, Alice)]);
        using Opened opened = await OpenAsync(1);
        _workspace.Focus.NotifyFocused(FocusRegion.Reading, null);
        opened.Reading.SetFocusedMessage(new MessageId(12));

        Thread(1, [Message(11, Alice), Message(13, Alice)]);
        _watcher.Notify(T(1));
        _time.Advance(ReadingViewModel.RefreshDelay);
        await opened.Reading.CurrentLoad;
        Assert.Null(opened.Reading.FocusedMessage);

        opened.Reading.SetFocusedMessage(new MessageId(13));
        _workspace.Click(T(2));
        await opened.Reading.CurrentLoad;
        Assert.Null(opened.Reading.FocusedMessage);
    }

    [Fact]
    public async Task Refreshing_the_actions_only_updates_the_cards_whose_availability_changed()
    {
        Thread(1, [Message(11, Alice), Message(12, Alice)]);
        var changed = new List<long>();
        using Opened opened = await OpenAsync(1, changedCard: card => changed.Add(card.Message.Value));
        changed.Clear();

        opened.Reading.RefreshCardActions();
        Assert.Empty(changed);

        _commands.Reasons[(ReadingMessageCommandIds.Forward, 12)] = "沒有帳號";
        opened.Reading.RefreshCardActions();

        Assert.Equal([12], changed);
        Assert.Equal("沒有帳號", Card(opened, 12).Actions[2].UnavailableReason);
    }

    [Fact]
    public async Task Without_executors_cards_have_no_actions()
    {
        _drafts.Add(31, "Re: 合約草案");
        Thread(1, [Message(11, Alice), Message(12, Me, draft: true, localDraft: 31)]);

        using Opened opened = await OpenAsync(1, launcher: false, attach: false);

        Assert.All(Cards(opened), card => Assert.Empty(card.Actions));
        Assert.Null(Card(opened, 12).Conflict);
    }

    private static IReadOnlyList<ReadingCard> Cards(Opened opened) =>
        [.. opened.Reading.Items.OfType<ReadingCardItem>().Select(item => item.Card)];

    private static ReadingCard Card(Opened opened, long message) =>
        Cards(opened).Single(card => card.Message.Value == message);

    private static ThreadMessage Message(long id, EmailAddress from, bool draft = false, long? localDraft = null) => new(
        new MessageId(id),
        from,
        [from == Me ? Alice : Me],
        [],
        FixedTimeProvider.Thursday.AddMinutes(id - 100),
        false,
        draft,
        [],
        BodyAvailability.Available)
    {
        Snippet = "摘要",
        Draft = localDraft is { } value ? new DraftId(value) : null,
    };

    private void Thread(long id, IReadOnlyList<ThreadMessage> messages)
    {
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, "合約草案", messages);
        foreach (ThreadMessage message in messages)
        {
            _bodies.Available(message.Id.Value, $"內文 {message.Id.Value}");
        }
    }

    private async Task<Opened> OpenAsync(long thread, Action<ReadingCard>? changedCard = null, bool launcher = true, bool attach = true)
    {
        _source.Data = _ => Mail.Threads(3);
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        var reading = new ReadingViewModel(
            _workspace,
            list,
            _reader,
            _directory,
            _bodies,
            _renderer,
            _watcher,
            new FakeRemoteContent(),
            new ConfirmationService(new RecordingConfirmationPresenter()),
            new FakeAttachmentFiles(),
            _time,
            new InlineSynchronizationContext(),
            _content);
        if (attach)
        {
            reading.MessageCommands = _commands;
            reading.DraftActions = new DraftActions(_drafts, launcher ? _launcher : null, _toasts, _failures.Add);
        }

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
        return new Opened(list, reading);
    }

    /// <summary>以工作脈絡解析作用對象的命令脈絡，與外殼相同的規則。</summary>
    private sealed class WorkspaceTargets(WorkspaceContext workspace) : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) =>
            kind == CommandTargetKind.SingleMessage && workspace.TargetMessage is { } message
                ? new CommandTarget(kind, [message])
                : null;
    }

    /// <summary>記下每次執行與開啟選單；不可用的原因由測試指定。</summary>
    private sealed class FakeMessageCommands : IReadingMessageCommands
    {
        public Dictionary<(string Command, long Message), string> Reasons { get; } = [];

        public List<string> Calls { get; } = [];

        public string? FindUnavailableReason(string commandId, ThreadId thread, MessageId message) =>
            Reasons.GetValueOrDefault((commandId, message.Value));

        public void Execute(string commandId, ThreadId thread, MessageId message) =>
            Calls.Add($"run {commandId} {thread.Value}/{message.Value}");

        public void ShowMenu(ThreadId thread, MessageId message) =>
            Calls.Add($"menu {thread.Value}/{message.Value}");
    }

    private sealed record Opened(ThreadListViewModel List, ReadingViewModel Reading) : IDisposable
    {
        public void Dispose()
        {
            Reading.Dispose();
            List.Dispose();
        }
    }
}
