using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Compose;

public sealed class ComposeCommandsTests : IDisposable
{
    private static readonly MessageId First = new(71);
    private static readonly MessageId Last = new(72);

    private readonly ComposeHarness _harness = new(WorkAccount, PersonalAccount);
    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));
    private readonly FakeComposeHost _host = new();
    private readonly FakeThreads _threads = new();
    private readonly ComposeLauncher _launcher;
    private readonly CommandRegistry _registry = new(WorkspaceCommands.Create());
    private readonly CommandDispatcher _dispatcher;
    private readonly ComposeContext _context;

    public ComposeCommandsTests()
    {
        _launcher = new ComposeLauncher(_harness.Services, _workspace, new InMemorySettingsStore(), _host);
        Commands = new ComposeCommands(_launcher, _workspace, _threads, _harness.Identities, send: null, files: null, _harness.Toasts, _harness.Failures.Add);
        Commands.Bind(_registry);
        _context = new ComposeContext(Commands);
        _dispatcher = new CommandDispatcher(_registry, _context);
    }

    private ComposeCommands Commands { get; }

    public void Dispose() => _launcher.Dispose();

    [Fact]
    public void Compose_and_format_commands_are_unavailable_without_an_open_compose()
    {
        using UiCultureScope culture = new("zh-TW");

        Assert.Equal("沒有開啟中的撰寫檢視", _dispatcher.GetAvailability(CommandIds.FormatBold).Reason);
        Assert.Equal("沒有開啟中的撰寫檢視", _dispatcher.GetAvailability(CommandIds.ComposeDiscard).Reason);
    }

    [Fact]
    public async Task Format_commands_reach_the_editor_of_the_active_compose_and_are_unavailable_in_plain_text()
    {
        using UiCultureScope culture = new("zh-TW");
        (ComposeViewModel html, Editor.FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id));

        Assert.True(_dispatcher.Execute(CommandIds.FormatUnderline).IsAvailable);
        await EventuallyAsync(() => editor.Commands.Count == 1);
        Assert.Equal("toggleUnderline", editor.Commands[0].Name);

        await OpenAsync(State(2, identity: WorkAccount.Id, format: DraftFormat.Plain));
        Assert.Equal("純文字格式沒有格式設定", _dispatcher.GetAvailability(CommandIds.FormatBold).Reason);

        _launcher.Activated(html);
        Assert.True(_dispatcher.GetAvailability(CommandIds.FormatBold).IsAvailable);
    }

    [Fact]
    public async Task Sending_is_unavailable_until_a_send_handler_is_provided()
    {
        using UiCultureScope culture = new("zh-TW");
        await OpenAsync(State(1, identity: WorkAccount.Id));

        Assert.Equal("寄送功能尚未提供", _dispatcher.GetAvailability(CommandIds.ComposeSend).Reason);
        Assert.Equal("寄送功能尚未提供", _dispatcher.GetAvailability(CommandIds.ComposeSendLater).Reason);
        Assert.False(_dispatcher.GetAvailability(CommandIds.ComposeInsertTemplate).IsAvailable);
    }

    [Fact]
    public async Task Pop_out_is_available_only_for_an_inline_compose()
    {
        using UiCultureScope culture = new("zh-TW");
        await OpenAsync(State(1, identity: WorkAccount.Id));

        Assert.Equal("這封郵件已經在獨立視窗中撰寫", _dispatcher.GetAvailability(CommandIds.ComposePopOut).Reason);
    }

    [Fact]
    public async Task Show_cc_and_focus_to_act_on_the_active_compose()
    {
        (ComposeViewModel compose, _) = await OpenAsync(State(1, identity: WorkAccount.Id));
        List<ComposeFocusTarget> focus = [];
        compose.FocusRequested += (_, target) => focus.Add(target);

        _dispatcher.Execute(CommandIds.ComposeShowCc);
        _dispatcher.Execute(CommandIds.ComposeFocusTo);

        Assert.True(compose.Recipients.IsCcVisible);
        Assert.Equal([ComposeFocusTarget.To], focus);
    }

    [Fact]
    public async Task Reply_all_is_unavailable_for_a_message_with_no_other_recipients()
    {
        using UiCultureScope culture = new("zh-TW");
        _threads.Add(Message(Last, from: "alice@example.com", to: ["me@example.com"]));
        var target = new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(ReplyThread, null)]);

        Assert.Null(Commands.FindUnavailableReason(CommandIds.ReplyAll, target));
        await EventuallyAsync(() => Commands.FindUnavailableReason(CommandIds.ReplyAll, target) is not null);

        Assert.Equal("這封郵件沒有其他收件者", Commands.FindUnavailableReason(CommandIds.ReplyAll, target));
        Assert.Equal("這封郵件沒有其他收件者", Commands.FindUnavailableReason(CommandIds.MessageReplyAll, target));
        Assert.Null(Commands.FindUnavailableReason(CommandIds.Reply, target));
    }

    [Fact]
    public async Task Archived_mail_cannot_be_replied_to_forwarded_or_resent_and_starting_says_why()
    {
        using UiCultureScope culture = new("zh-TW");
        _threads.LocalArchive = true;
        _threads.Add(Message(Last, from: "alice@example.com", to: ["me@example.com", "bob@example.com"]));
        var target = new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(ReplyThread, Last)]);

        Commands.FindUnavailableReason(CommandIds.Reply, target);
        await EventuallyAsync(() => Commands.FindUnavailableReason(CommandIds.Reply, target) is not null);

        string reason = "本機封存的郵件不能回覆或轉寄；先上傳到帳號";
        Assert.Equal(reason, Commands.FindUnavailableReason(CommandIds.Reply, target));
        Assert.Equal(reason, Commands.FindUnavailableReason(CommandIds.MessageForward, target));
        Assert.Equal(reason, Commands.FindUnavailableReason(CommandIds.ForwardAsAttachment, target));
        Assert.Equal(reason, Commands.FindUnavailableReason(CommandIds.MessageResend, target));
    }

    [Fact]
    public async Task Reply_all_is_available_when_the_message_has_other_recipients()
    {
        _threads.Add(Message(Last, from: "alice@example.com", to: ["me@example.com", "bob@example.com"]));
        var target = new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(ReplyThread, Last)]);
        bool changed = false;
        Commands.Changed += (_, _) => changed = true;

        Commands.FindUnavailableReason(CommandIds.ReplyAll, target);
        await EventuallyAsync(() => changed);

        Assert.Null(Commands.FindUnavailableReason(CommandIds.ReplyAll, target));
    }

    [Fact]
    public async Task Resend_is_available_only_for_a_message_sent_from_one_of_my_identities()
    {
        using UiCultureScope culture = new("zh-TW");
        _threads.Add(Message(First, from: "me@example.org", to: ["alice@example.com"]), Message(Last, from: "alice@example.com", to: ["me@example.org"]));
        var mine = new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(ReplyThread, First)]);
        var theirs = new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(ReplyThread, Last)]);

        Commands.FindUnavailableReason(CommandIds.MessageResend, mine);
        await EventuallyAsync(() => Commands.FindUnavailableReason(CommandIds.MessageResend, mine) is null && _threads.Reads > 0);
        Assert.Null(Commands.FindUnavailableReason(CommandIds.MessageResend, mine));

        Commands.FindUnavailableReason(CommandIds.MessageResend, theirs);
        await EventuallyAsync(() => Commands.FindUnavailableReason(CommandIds.MessageResend, theirs) is not null);
        Assert.Equal("只能再次寄送由你寄出的郵件", Commands.FindUnavailableReason(CommandIds.MessageResend, theirs));
    }

    [Fact]
    public async Task Asking_about_several_messages_that_refresh_on_every_change_reads_each_message_once()
    {
        _threads.Add(Message(First, from: "me@example.org", to: ["alice@example.com"]), Message(Last, from: "alice@example.com", to: ["me@example.org"]));
        var first = new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(ReplyThread, First)]);
        var last = new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(ReplyThread, Last)]);

        // 閱讀區在每次可用性改變時重新詢問每張卡片的郵件
        void AskBoth()
        {
            Commands.FindUnavailableReason(CommandIds.MessageReplyAll, first);
            Commands.FindUnavailableReason(CommandIds.MessageReplyAll, last);
        }

        Commands.Changed += (_, _) => AskBoth();
        AskBoth();
        await EventuallyAsync(() => _threads.Reads >= 2);
        int reads = _threads.Reads;
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);

        Assert.Equal(reads, _threads.Reads);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task Reply_on_a_thread_targets_its_last_visible_message_that_is_not_a_draft()
    {
        _threads.Add(
            Message(First, from: "alice@example.com", to: ["me@example.com"]),
            Message(Last, from: "alice@example.com", to: ["me@example.com"]) with { OnlyInJunkOrTrash = true },
            Message(new MessageId(73), from: "me@example.com", to: ["alice@example.com"]) with { Draft = new DraftId(9) });
        _workspace.SetItems([ReplyThread], []);
        _workspace.Click(ReplyThread);
        _workspace.Focus.NotifyFocused(FocusRegion.List, null);
        _context.Workspace = _workspace;

        Assert.True(_dispatcher.Execute(CommandIds.Reply).IsAvailable);
        await EventuallyAsync(() => _harness.Drafts.Creates.Count == 1);

        DraftCreateRequest request = _harness.Drafts.Creates[0];
        Assert.Equal(DraftKind.Reply, request.Kind);
        Assert.Equal(First, request.Source);
    }

    [Fact]
    public void Ctrl_U_underlines_while_composing_and_marks_unread_elsewhere()
    {
        CommandHarness harness = new();

        Assert.Equal(CommandIds.FormatUnderline, harness.Press("Ctrl+U", CommandScope.Compose, textInput: true).CommandId);
        Assert.Equal(CommandIds.MarkUnread, harness.Press("Ctrl+U", CommandScope.List).CommandId);
        Assert.Equal(CommandIds.Forward, harness.Press("Ctrl+Shift+F", CommandScope.Compose, textInput: true).CommandId);
        Assert.Equal(CommandIds.ComposeSend, harness.Press("Ctrl+Enter", CommandScope.Compose, textInput: true).CommandId);
        Assert.Equal(CommandIds.FormatBold, harness.Press("Ctrl+B", CommandScope.Compose, textInput: true).CommandId);
        Assert.False(harness.Press("Ctrl+B", CommandScope.List).IsHandled);
    }

    private static ThreadMessage Message(MessageId id, string from, string[] to) =>
        new(id, new EmailAddress(null, from), [.. to.Select(address => new EmailAddress(null, address))], [], new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(id.Value), false, false, [], BodyAvailability.Available)
        {
            MessageIdHeader = $"<m{id.Value}@example.com>",
        };

    private async Task<(ComposeViewModel Compose, Editor.FakeComposeEditor Editor)> OpenAsync(DraftEditState state)
    {
        _harness.Drafts.Add(state);
        Assert.True(await _launcher.OpenDraftAsync(state.Id, TestContext.Current.CancellationToken));
        ComposeViewModel compose = _launcher.Active!;
        var editor = new Editor.FakeComposeEditor();
        compose.AttachEditor(editor);
        editor.RaiseReady();
        await EventuallyAsync(() => editor.Documents.Count == 1);
        return (compose, editor);
    }

    private sealed class FakeThreads : IThreadReader
    {
        private readonly List<ThreadMessage> _messages = [];

        public int Reads { get; private set; }

        /// <summary>討論串在本機封存中。</summary>
        public bool LocalArchive { get; set; }

        public void Add(params ThreadMessage[] messages) => _messages.AddRange(messages);

        public ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken)
        {
            Reads++;
            return ValueTask.FromResult<ThreadContent?>(thread == ReplyThread ? new ThreadContent(ReplyThread, Work, "Hello", [.. _messages]) { IsLocalArchive = LocalArchive } : null);
        }

        public ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken) => ValueTask.FromResult<MessageBody?>(null);
    }

    /// <summary>作用對象取自工作脈絡、額外原因取自撰寫命令的工作脈絡。</summary>
    private sealed class ComposeContext(ComposeCommands commands) : ICommandContext
    {
        public WorkspaceContext? Workspace { get; set; }

        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) =>
            kind == CommandTargetKind.SingleMessage && Workspace?.TargetMessage is { } message ? new CommandTarget(kind, [message]) : null;

        public string? FindUnavailableReason(string commandId, CommandTarget? target) => commands.FindUnavailableReason(commandId, target);
    }
}
