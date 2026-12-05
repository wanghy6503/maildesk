using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Tests.Compose.Editor;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Compose;

public sealed class ComposeLauncherTests : IDisposable
{
    private static readonly ThreadId OtherThread = new(8);

    private readonly ComposeHarness _harness = new(WorkAccount, PersonalAccount);
    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));
    private readonly InMemorySettingsStore _settings = new();
    private readonly FakeComposeHost _host = new();
    private readonly ComposeLauncher _launcher;

    public ComposeLauncherTests()
    {
        _launcher = new ComposeLauncher(_harness.Services, _workspace, _settings, _host);
        _workspace.SetItems([ReplyThread, OtherThread], []);
        _workspace.Click(ReplyThread);
    }

    private FakeDraftService Drafts => _harness.Drafts;

    public void Dispose() => _launcher.Dispose();

    [Fact]
    public async Task A_new_message_opens_in_its_own_window_with_the_view_account_and_the_default_identity()
    {
        _settings.Write(ComposePreferences.SectionName, new ComposePreferences { DefaultIdentity = PersonalAccount.Id.Value });
        Drafts.Add(State(1, identity: null));
        Drafts.CreateResult = _ => new DraftCreateResult(DraftCreateStatus.Created, new DraftId(1));

        Assert.True(await _launcher.NewMessageAsync(Work, cancellationToken: TestContext.Current.CancellationToken));

        DraftCreateRequest request = Assert.Single(Drafts.Creates);
        Assert.Equal(DraftKind.New, request.Kind);
        Assert.Equal(Work, request.ViewAccount);
        Assert.Equal(PersonalAccount.Id, request.DefaultIdentity);
        ComposeViewModel compose = Assert.Single(_host.WindowsShown);
        Assert.Empty(_host.InlineShown);
        Assert.False(compose.IsInline);
        Assert.Same(compose, _launcher.Active);
    }

    [Fact]
    public async Task A_new_message_from_a_cross_account_view_does_not_guess_the_account()
    {
        Drafts.Add(State(1, identity: null));
        Drafts.CreateResult = _ => new DraftCreateResult(DraftCreateStatus.Created, new DraftId(1));

        await _launcher.NewMessageAsync(null, cancellationToken: TestContext.Current.CancellationToken);

        DraftCreateRequest request = Assert.Single(Drafts.Creates);
        Assert.Null(request.ViewAccount);
        Assert.Null(request.DefaultIdentity);
        Assert.True(Assert.Single(_host.WindowsShown).IsIdentityRequired);
    }

    [Fact]
    public async Task A_reply_opens_inline_below_the_thread_shown_in_the_reading_pane()
    {
        Drafts.Add(State(2, DraftKind.Reply, WorkAccount.Id, To("alice@example.com"), "Re: Hi"));
        Drafts.CreateResult = _ => new DraftCreateResult(DraftCreateStatus.Created, new DraftId(2));

        Assert.True(await _launcher.StartFromMessageAsync(Source, DraftKind.Reply, TestContext.Current.CancellationToken));

        Assert.Equal(Source, Assert.Single(Drafts.Creates).Source);
        ComposeViewModel compose = Assert.Single(_host.InlineShown);
        Assert.True(compose.IsInline);
        Assert.Same(compose, _launcher.Inline);
    }

    [Fact]
    public async Task With_reply_in_new_window_set_a_reply_opens_in_its_own_window()
    {
        _settings.Write(ComposePreferences.SectionName, new ComposePreferences { ReplyInNewWindow = true });
        Drafts.Add(State(2, DraftKind.Reply, WorkAccount.Id, To("alice@example.com"), "Re: Hi"));
        Drafts.CreateResult = _ => new DraftCreateResult(DraftCreateStatus.Created, new DraftId(2));

        await _launcher.StartFromMessageAsync(Source, DraftKind.Reply, TestContext.Current.CancellationToken);

        Assert.Single(_host.WindowsShown);
        Assert.Empty(_host.InlineShown);
    }

    [Fact]
    public Task Starting_from_a_message_refuses_the_new_message_kind() =>
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _launcher.StartFromMessageAsync(Source, DraftKind.New, TestContext.Current.CancellationToken));

    [Fact]
    public async Task Opening_a_draft_that_is_already_open_activates_the_open_view_instead_of_opening_another()
    {
        Drafts.Add(State(1, identity: WorkAccount.Id));

        Task<bool> first = _launcher.OpenDraftAsync(new DraftId(1), TestContext.Current.CancellationToken);
        Task<bool> second = _launcher.OpenDraftAsync(new DraftId(1), TestContext.Current.CancellationToken);
        Assert.True(await first);
        Assert.True(await second);
        Assert.True(await _launcher.OpenDraftAsync(new DraftId(1), TestContext.Current.CancellationToken));

        ComposeViewModel compose = Assert.Single(_host.WindowsShown);
        Assert.Single(_launcher.Open);
        Assert.Contains(compose, _host.Activated);
        Assert.Single(Drafts.Opened);
    }

    [Fact]
    public async Task A_draft_that_is_no_longer_editable_is_not_opened()
    {
        Drafts.Add(State(1, identity: WorkAccount.Id) with { State = DraftState.Submitted });

        Assert.False(await _launcher.OpenDraftAsync(new DraftId(1), TestContext.Current.CancellationToken));

        Assert.Empty(_host.WindowsShown);
        Assert.Empty(_launcher.Open);
        Assert.NotNull(_harness.Toasts.CurrentToast);
    }

    [Fact]
    public async Task Pressing_reply_all_on_a_message_with_an_open_reply_saves_it_converts_it_and_reloads_it()
    {
        DraftEditState reply = Drafts.Add(State(2, DraftKind.Reply, WorkAccount.Id, To("alice@example.com"), "Re: Hi"));
        Drafts.CreateResult = _ => new DraftCreateResult(DraftCreateStatus.Created, reply.Id);
        await _launcher.StartFromMessageAsync(Source, DraftKind.Reply, TestContext.Current.CancellationToken);
        ComposeViewModel compose = _launcher.Inline!;
        compose.Subject = "Re: Hi again";
        Drafts.ReplyDrafts[Source] = reply.Id;
        Drafts.CreateResult = request =>
        {
            Assert.Single(Drafts.Saves);
            Drafts.Update(reply.Id, state => state with
            {
                Kind = DraftKind.ReplyAll,
                Revision = state.Revision + 1,
                Addresses = new DraftAddresses([new EmailAddress(null, "alice@example.com")], [new EmailAddress(null, "bob@example.com")], []),
            });
            return new DraftCreateResult(DraftCreateStatus.Reused, reply.Id);
        };

        Assert.True(await _launcher.StartFromMessageAsync(Source, DraftKind.ReplyAll, TestContext.Current.CancellationToken));

        Assert.Equal(DraftKind.ReplyAll, compose.Kind);
        Assert.Equal(["bob@example.com"], compose.Recipients.Cc.Tokens.Select(token => token.Address));
        Assert.Contains(compose, _host.Activated);
        Assert.Single(_launcher.Open);

        compose.Subject = "Re: Hi, all";
        _harness.Time.Advance(Quiet);
        Assert.Equal(2, Drafts.Saves.Count);
        Assert.Equal(3, Drafts.Saves[^1].ExpectedRevision);
        Assert.False(compose.IsAutoSaveStopped);
    }

    [Fact]
    public async Task Selecting_another_thread_saves_and_then_closes_the_inline_compose()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenInlineReplyAsync();
        editor.RaiseChanged();

        _workspace.Click(OtherThread);
        await EventuallyAsync(() => compose.IsClosed);

        Assert.Single(Drafts.Saves);
        Assert.Equal([compose.Draft], Drafts.ClosedDrafts);
        Assert.Contains(compose, _host.Removed);
        Assert.Null(_launcher.Inline);
        Assert.Empty(_launcher.Open);
    }

    [Fact]
    public async Task An_inline_compose_that_cannot_be_saved_moves_to_its_own_window_instead_of_losing_the_text()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenInlineReplyAsync();
        Drafts.SaveStatus = _ => throw new IOException("The disk is full.");
        editor.RaiseChanged();

        _workspace.Click(OtherThread);
        await EventuallyAsync(() => _host.WindowsShown.Contains(compose));

        Assert.False(compose.IsClosed);
        Assert.Null(_launcher.Inline);
        Assert.Empty(Drafts.ClosedDrafts);
    }

    [Fact]
    public async Task Popping_out_saves_and_moves_the_same_draft_to_a_window_without_closing_it()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenInlineReplyAsync();
        editor.RaiseChanged();

        Assert.True(await _launcher.PopOutAsync(compose));

        Assert.Single(Drafts.Saves);
        Assert.Empty(Drafts.ClosedDrafts);
        Assert.Contains(compose, _host.Removed);
        Assert.Same(compose, Assert.Single(_host.WindowsShown));
        Assert.False(compose.IsInline);
        Assert.Equal(1, editor.EndedDrafts);
        Assert.Null(_launcher.Inline);
        Assert.False(await _launcher.PopOutAsync(compose));
    }

    [Fact]
    public async Task Discarding_closes_the_view_and_the_undo_restores_and_reopens_the_draft()
    {
        (ComposeViewModel compose, _) = await OpenInlineReplyAsync();

        await _launcher.DiscardAsync(compose);

        Assert.True(compose.IsClosed);
        Assert.Equal([compose.Draft], Drafts.Discarded);
        Assert.Empty(_launcher.Open);
        Assert.Equal(TimeSpan.FromSeconds(10), _harness.Toasts.CurrentToast!.Duration);

        await _harness.Toasts.InvokeActionAsync();

        Assert.Equal([compose.Draft], Drafts.UndoneDiscards);
        ComposeViewModel reopened = Assert.Single(_launcher.Open);
        Assert.Equal(compose.Draft, reopened.Draft);
        Assert.NotSame(compose, reopened);
    }

    [Fact]
    public async Task Only_one_compose_is_inline_at_a_time()
    {
        (ComposeViewModel first, _) = await OpenInlineReplyAsync();
        Drafts.Add(State(3, DraftKind.Forward, WorkAccount.Id, subject: "Fwd: Hi"));

        await _launcher.OpenDraftAsync(new DraftId(3), TestContext.Current.CancellationToken);

        Assert.True(first.IsClosed);
        Assert.Equal(new DraftId(3), _launcher.Inline!.Draft);
    }

    [Fact]
    public async Task The_active_compose_follows_the_focus_and_falls_back_when_it_closes()
    {
        Drafts.Add(State(1, identity: WorkAccount.Id));
        Drafts.Add(State(4, identity: WorkAccount.Id));
        await _launcher.OpenDraftAsync(new DraftId(1), TestContext.Current.CancellationToken);
        await _launcher.OpenDraftAsync(new DraftId(4), TestContext.Current.CancellationToken);
        ComposeViewModel first = _launcher.Open[0];
        ComposeViewModel second = _launcher.Open[1];
        Assert.Same(second, _launcher.Active);

        _launcher.Activated(first);
        Assert.Same(first, _launcher.Active);

        Assert.True(await first.CloseAsync());
        Assert.Same(second, _launcher.Active);
    }

    private async Task<(ComposeViewModel Compose, FakeComposeEditor Editor)> OpenInlineReplyAsync()
    {
        Drafts.Add(State(2, DraftKind.Reply, WorkAccount.Id, To("alice@example.com"), "Re: Hi"));
        Drafts.CreateResult = _ => new DraftCreateResult(DraftCreateStatus.Created, new DraftId(2));
        await _launcher.StartFromMessageAsync(Source, DraftKind.Reply, TestContext.Current.CancellationToken);
        ComposeViewModel compose = _launcher.Inline!;
        var editor = new FakeComposeEditor();
        compose.AttachEditor(editor);
        editor.RaiseReady();
        await EventuallyAsync(() => editor.Documents.Count == 1);
        Assert.Equal(ComposeEditorFormat.Html, editor.Format);
        return (compose, editor);
    }
}
