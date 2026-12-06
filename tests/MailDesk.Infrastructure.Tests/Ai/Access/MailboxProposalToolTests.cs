using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Ai.Access;

/// <summary>整理、草稿與寄送等級的工具：只以提案的入口建立提案；等級不足或作用對象被擋時不建立任何提案。</summary>
public sealed class MailboxProposalToolTests : IDisposable
{
    private const string Denied = "Not found or not permitted.";

    private readonly MailboxAccessFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Archive_threads_creates_a_proposal_and_changes_nothing()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage a = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("A"));
        StoredMessage b = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("B"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id));
        int changes = _fixture.Storage.Published.Count;

        MailboxToolResult result = await _fixture.InvokeAsync(
            MailboxToolNames.ArchiveThreads,
            $$"""{"threads":["{{T(a)}}","{{T(b)}}","{{T(a)}}"],"explanation":"Old newsletters"}""",
            session: "conversation-7");

        Assert.Equal(MailboxToolOutcome.ProposalCreated, result.Outcome);
        Assert.False(result.IsError);
        Assert.Equal(new AiProposalId(1), result.Proposal);
        Assert.Equal(2, result.ItemCount);
        Assert.Equal(
            "Created proposal p:1 for the user to confirm in MailDesk. Nothing changes until the user confirms it; use get_proposal_status to follow it.",
            result.Text);
        AiProposalRequest request = Assert.Single(_fixture.Proposals.Submitted);
        Assert.Equal(AiProposalKind.Archive, request.Kind);
        Assert.Equal([a.Thread, b.Thread], request.Threads);
        Assert.Same(NoProposalParameters.Instance, request.Parameters);
        Assert.Equal("Old newsletters", request.Explanation);
        Assert.Equal(new AiProposalOrigin(AiClientKind.Assistant, "conversation-7", "Test agent"), request.Origin);
        Assert.Equal(changes, _fixture.Storage.Published.Count);
        Assert.Equal(0, _fixture.Storage.Connection.ExecuteScalar<long>("SELECT count(*) FROM operation"));
        Assert.Equal(2, _fixture.Storage.Connection.ExecuteScalar<long>("SELECT count(*) FROM thread_folder WHERE folder_id = @inbox", new { inbox = account.Inbox.Value }));
    }

    [Theory]
    [InlineData("read", AiProposalKind.MarkRead)]
    [InlineData("unread", AiProposalKind.MarkUnread)]
    [InlineData("starred", AiProposalKind.Star)]
    [InlineData("unstarred", AiProposalKind.Unstar)]
    public async Task Mark_threads_proposes_the_matching_kind(string mark, AiProposalKind kind)
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("A"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id));

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.MarkThreads, $$"""{"threads":["{{T(mail)}}"],"mark":"{{mark}}"}""");

        Assert.Equal(MailboxToolOutcome.ProposalCreated, result.Outcome);
        Assert.Equal(kind, Assert.Single(_fixture.Proposals.Submitted).Kind);
    }

    [Fact]
    public async Task Move_threads_accepts_a_folder_of_the_same_account_that_is_not_excluded()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        ImapAccount other = await _fixture.ImapAccountAsync("other@example.net");
        FolderId projects = await _fixture.CollectionAsync(account.Id, "Projects");
        FolderId foreign = await _fixture.CollectionAsync(other.Id, "Projects");
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("A"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id, account.Trash), MailboxAccessFixture.Open(other.Id));
        long allMailView = _fixture.Storage.Connection.ExecuteScalar<long>(
            "SELECT id FROM folder WHERE account_id = @account AND role = 'all_mail'",
            new { account = account.Id.Value });

        MailboxToolResult moved = await Move(mail, MailboxToolIds.Format(projects));
        MailboxToolResult toExcluded = await Move(mail, MailboxToolIds.Format(account.Trash));
        MailboxToolResult toOtherAccount = await Move(mail, MailboxToolIds.Format(foreign));
        MailboxToolResult toView = await Move(mail, MailboxToolIds.Format(new FolderId(allMailView)));
        MailboxToolResult toMissing = await Move(mail, "f:9999");
        MailboxToolResult malformed = await Move(mail, "Projects");

        Assert.Equal(MailboxToolOutcome.ProposalCreated, moved.Outcome);
        AiProposalRequest request = Assert.Single(_fixture.Proposals.Submitted);
        Assert.Equal(AiProposalKind.Move, request.Kind);
        Assert.Equal(new MoveParameters(projects), request.Parameters);
        AssertDenied(toExcluded, toOtherAccount, toView, toMissing, malformed);
        Assert.Single(_fixture.Proposals.Submitted);

        Task<MailboxToolResult> Move(StoredMessage target, string destination) =>
            _fixture.InvokeAsync(MailboxToolNames.MoveThreads, $$"""{"threads":["{{T(target)}}"],"destination":"{{destination}}"}""");
    }

    [Fact]
    public async Task Label_threads_accepts_only_labels_of_the_same_account_that_are_not_excluded()
    {
        LabelAccount account = await _fixture.LabelAccountAsync();
        FolderId work = await _fixture.CollectionAsync(account.Id, "Work", kind: CollectionKind.Label);
        FolderId hidden = await _fixture.CollectionAsync(account.Id, "Hidden", kind: CollectionKind.Label);
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.AllMail, new TestMail("A"), [account.InboxLabel]);
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id, hidden, account.Spam, account.Trash));

        MailboxToolResult labelled = await Label($$"""["{{F(work)}}"]""", $$"""["{{F(account.InboxLabel)}}"]""");
        MailboxToolResult excludedLabel = await Label($$"""["{{F(hidden)}}"]""", "[]");
        MailboxToolResult folderAsLabel = await Label($$"""["{{F(account.AllMail)}}"]""", "[]");
        MailboxToolResult malformed = await Label("""["Work"]""", "[]");

        Assert.Equal(MailboxToolOutcome.ProposalCreated, labelled.Outcome);
        AiProposalRequest request = Assert.Single(_fixture.Proposals.Submitted);
        Assert.Equal(AiProposalKind.Label, request.Kind);
        LabelParameters parameters = Assert.IsType<LabelParameters>(request.Parameters);
        Assert.Equal([work], parameters.Add);
        Assert.Equal([account.InboxLabel], parameters.Remove);
        AssertDenied(excludedLabel, folderAsLabel, malformed);

        Task<MailboxToolResult> Label(string add, string remove) =>
            _fixture.InvokeAsync(MailboxToolNames.LabelThreads, $$"""{"threads":["{{T(mail)}}"],"add":{{add}},"remove":{{remove}}}""");
    }

    [Fact]
    public async Task Snooze_threads_proposes_the_wake_time()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("A"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id));

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.SnoozeThreads, $$"""{"threads":["{{T(mail)}}"],"until":"2026-12-10T09:00:00+08:00"}""");

        Assert.Equal(MailboxToolOutcome.ProposalCreated, result.Outcome);
        Assert.Equal(
            new SnoozeParameters(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8))),
            Assert.Single(_fixture.Proposals.Submitted).Parameters);
    }

    [Fact]
    public async Task An_organize_proposal_is_refused_when_any_thread_is_blocked()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        ImapAccount other = await _fixture.ImapAccountAsync("other@example.net");
        StoredMessage open = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Open"));
        StoredMessage junk = await _fixture.DeliverAsync(account.Id, account.Junk, new TestMail("Junk"));
        StoredMessage foreign = await _fixture.DeliverAsync(other.Id, other.Inbox, new TestMail("Foreign"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id, account.Junk));

        MailboxToolResult withJunk = await Archive(T(open), T(junk));
        MailboxToolResult withForeign = await Archive(T(open), T(foreign));
        MailboxToolResult withMissing = await Archive(T(open), "t:999999");
        MailboxToolResult withMalformed = await Archive(T(open), "thread 2");

        AssertDenied(withJunk, withForeign, withMissing, withMalformed);
        Assert.Empty(_fixture.Proposals.Submitted);

        Task<MailboxToolResult> Archive(params string[] threads) =>
            _fixture.InvokeAsync(MailboxToolNames.ArchiveThreads, "{\"threads\":[" + string.Join(',', threads.Select(t => $"\"{t}\"")) + "]}");
    }

    [Theory]
    [InlineData(MailboxToolNames.ArchiveThreads, "")]
    [InlineData(MailboxToolNames.MarkThreads, ",\"mark\":\"read\"")]
    [InlineData(MailboxToolNames.SnoozeThreads, ",\"until\":\"2027-01-01T09:00:00Z\"")]
    [InlineData(MailboxToolNames.MoveThreads, ",\"destination\":\"{inbox}\"")]
    [InlineData(MailboxToolNames.LabelThreads, ",\"add\":[\"{label}\"]")]
    public async Task Every_organize_tool_refuses_a_thread_in_an_excluded_folder(string tool, string extra)
    {
        LabelAccount account = await _fixture.LabelAccountAsync();
        FolderId work = await _fixture.CollectionAsync(account.Id, "Work", kind: CollectionKind.Label);
        StoredMessage spam = await _fixture.DeliverAsync(account.Id, account.Spam, new TestMail("Spam"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id, account.Spam, account.Trash));
        string parameters = extra.Replace("{inbox}", F(account.InboxLabel), StringComparison.Ordinal).Replace("{label}", F(work), StringComparison.Ordinal);

        MailboxToolResult result = await _fixture.InvokeAsync(tool, "{\"threads\":[\"" + T(spam) + "\"]" + parameters + "}");

        AssertDenied(result);
        Assert.Empty(_fixture.Proposals.Submitted);
    }

    [Fact]
    public async Task One_organize_proposal_cannot_span_two_accounts()
    {
        ImapAccount a = await _fixture.ImapAccountAsync("a@example.com");
        ImapAccount b = await _fixture.ImapAccountAsync("b@example.org");
        StoredMessage first = await _fixture.DeliverAsync(a.Id, a.Inbox, new TestMail("A"));
        StoredMessage second = await _fixture.DeliverAsync(b.Id, b.Inbox, new TestMail("B"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(a.Id), MailboxAccessFixture.Open(b.Id));

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.ArchiveThreads, $$"""{"threads":["{{T(first)}}","{{T(second)}}"]}""");

        AssertDenied(result);
        Assert.Empty(_fixture.Proposals.Submitted);
    }

    [Theory]
    [InlineData(MailboxAccessLevel.ReadOnly, MailboxToolNames.ArchiveThreads)]
    [InlineData(MailboxAccessLevel.Organize, MailboxToolNames.CreateDraft)]
    [InlineData(MailboxAccessLevel.Organize, MailboxToolNames.CreateReplyDraft)]
    [InlineData(MailboxAccessLevel.Draft, MailboxToolNames.RequestSend)]
    public async Task A_proposal_above_the_grant_level_is_denied_without_a_proposal(MailboxAccessLevel level, string tool)
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("A"));
        _fixture.Grant(level, MailboxAccessFixture.Open(account.Id));
        string arguments = tool switch
        {
            MailboxToolNames.ArchiveThreads => $$"""{"threads":["{{T(mail)}}"]}""",
            MailboxToolNames.CreateReplyDraft => $$"""{"message":"{{MailboxToolIds.Format(mail.Id)}}","body":"Thanks"}""",
            _ => $$"""{"account":"{{MailboxToolIds.Format(account.Id)}}","to":["bob@example.org"],"subject":"Hi","body":"Hello"}""",
        };

        MailboxToolResult result = await _fixture.InvokeAsync(tool, arguments);

        AssertDenied(result);
        Assert.Empty(_fixture.Proposals.Submitted);
    }

    [Theory]
    [InlineData(MailboxToolNames.CreateDraft, AiProposalKind.CreateDraft, MailboxAccessLevel.Draft)]
    [InlineData(MailboxToolNames.RequestSend, AiProposalKind.RequestSend, MailboxAccessLevel.Send)]
    public async Task A_draft_or_send_request_becomes_a_proposal_with_the_draft_fields(string tool, AiProposalKind kind, MailboxAccessLevel level)
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        _fixture.Grant(level, MailboxAccessFixture.Open(account.Id));

        MailboxToolResult result = await _fixture.InvokeAsync(
            tool,
            $$"""{"account":"{{MailboxToolIds.Format(account.Id)}}","to":[" bob@example.org ","BOB@example.org"],"cc":["carol@example.net"],"subject":"Lunch","body":"Shall we meet at noon?\nBob"}""");

        Assert.Equal(MailboxToolOutcome.ProposalCreated, result.Outcome);
        AiProposalRequest request = Assert.Single(_fixture.Proposals.Submitted);
        Assert.Equal(kind, request.Kind);
        Assert.Empty(request.Threads);
        DraftParameters draft = Assert.IsType<DraftParameters>(request.Parameters);
        Assert.Equal(account.Id, draft.Account);
        Assert.Equal(["bob@example.org"], draft.To);
        Assert.Equal(["carol@example.net"], draft.Cc);
        Assert.Empty(draft.Bcc);
        Assert.Equal("Lunch", draft.Subject);
        Assert.Equal("Shall we meet at noon?\nBob", draft.Body);
        Assert.Equal(0, _fixture.Storage.Connection.ExecuteScalar<long>("SELECT count(*) FROM draft"));
        Assert.Equal(0, _fixture.Storage.Connection.ExecuteScalar<long>("SELECT count(*) FROM submission"));
    }

    [Fact]
    public async Task A_draft_for_an_account_outside_the_grant_is_denied()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        ImapAccount other = await _fixture.ImapAccountAsync("other@example.net");
        _fixture.Grant(MailboxAccessLevel.Send, MailboxAccessFixture.Open(account.Id));

        MailboxToolResult foreign = await Draft(MailboxToolIds.Format(other.Id));
        MailboxToolResult missing = await Draft("a:999");
        MailboxToolResult malformed = await Draft("me@example.com");

        AssertDenied(foreign, missing, malformed);
        Assert.Empty(_fixture.Proposals.Submitted);

        Task<MailboxToolResult> Draft(string accountId) =>
            _fixture.InvokeAsync(MailboxToolNames.RequestSend, $$"""{"account":"{{accountId}}","to":["bob@example.org"],"subject":"Hi","body":"Hello"}""");
    }

    [Fact]
    public async Task A_reply_draft_is_proposed_only_for_a_message_in_an_accessible_thread()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage open = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Question"));
        StoredMessage junk = await _fixture.DeliverAsync(account.Id, account.Junk, new TestMail("Prize"));
        _fixture.Grant(MailboxAccessLevel.Draft, MailboxAccessFixture.Open(account.Id, account.Junk));

        MailboxToolResult replied = await Reply(MailboxToolIds.Format(open.Id), "true");
        MailboxToolResult blocked = await Reply(MailboxToolIds.Format(junk.Id), "false");
        MailboxToolResult missing = await Reply("m:123", "false");

        Assert.Equal(MailboxToolOutcome.ProposalCreated, replied.Outcome);
        AiProposalRequest request = Assert.Single(_fixture.Proposals.Submitted);
        Assert.Equal(AiProposalKind.CreateReplyDraft, request.Kind);
        Assert.Equal(new ReplyDraftParameters(open.Id, true, "Thanks, I will reply soon."), request.Parameters);
        AssertDenied(blocked, missing);
        Assert.Single(_fixture.Proposals.Submitted);

        Task<MailboxToolResult> Reply(string message, string replyAll) =>
            _fixture.InvokeAsync(MailboxToolNames.CreateReplyDraft, $$"""{"message":"{{message}}","reply_all":{{replyAll}},"body":"Thanks, I will reply soon."}""");
    }

    [Fact]
    public async Task The_mcp_client_uses_its_own_grant_for_proposals()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("A"));
        _fixture.Grant(AiClientKind.Assistant, MailboxAccessLevel.Send, MailboxAccessFixture.Open(account.Id));
        _fixture.Grant(AiClientKind.Mcp, MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id));

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.ArchiveThreads, $$"""{"threads":["{{T(mail)}}"]}""", AiClientKind.Mcp, "mcp-session");

        AssertDenied(result);
        Assert.Empty(_fixture.Proposals.Submitted);
    }

    private static string T(StoredMessage message) => MailboxToolIds.Format(message.Thread);

    private static string F(FolderId folder) => MailboxToolIds.Format(folder);

    private static void AssertDenied(params MailboxToolResult[] results)
    {
        foreach (MailboxToolResult result in results)
        {
            Assert.Equal(MailboxToolOutcome.Denied, result.Outcome);
            Assert.Equal(Denied, result.Text);
            Assert.Null(result.Proposal);
        }
    }
}
