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

/// <summary>以選項開啟草稿：焦點放在「傳送」（不移到內文、不寄出），以及編輯器載入文件之後保存一次（不算使用者的修改）。</summary>
public sealed class ComposeOpenOptionsTests : IDisposable
{
    private readonly ComposeHarness _harness = new(WorkAccount);
    private readonly FakeComposeHost _host = new();
    private readonly ComposeLauncher _launcher;

    public ComposeOpenOptionsTests() =>
        _launcher = new ComposeLauncher(_harness.Services, new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)), new InMemorySettingsStore(), _host);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _launcher.Dispose();

    [Fact]
    public async Task Focusing_send_starts_at_the_send_button_instead_of_the_body()
    {
        _harness.Drafts.Add(State(1, identity: WorkAccount.Id, addresses: To("a@example.com"), subject: "Hi"));

        Assert.True(await _launcher.OpenDraftAsync(new DraftId(1), new ComposeOpenOptions { FocusSend = true }, Token));

        ComposeViewModel compose = Assert.Single(_host.WindowsShown);
        Assert.True(compose.StartsAtSend);
        FakeComposeEditor editor = await AttachAsync(compose);
        Assert.Empty(editor.Focuses);
        Assert.Empty(_harness.Drafts.Saves);
    }

    [Fact]
    public async Task Without_options_the_body_still_gets_the_initial_focus()
    {
        _harness.Drafts.Add(State(1, identity: WorkAccount.Id, addresses: To("a@example.com"), subject: "Hi"));

        Assert.True(await _launcher.OpenDraftAsync(new DraftId(1), new ComposeOpenOptions(), Token));

        ComposeViewModel compose = Assert.Single(_host.WindowsShown);
        Assert.False(compose.StartsAtSend);
        FakeComposeEditor editor = await AttachAsync(compose);
        Assert.Equal([ComposeEditorFocusPosition.Start], editor.Focuses);
    }

    [Fact]
    public async Task Saving_when_loaded_saves_the_editor_content_once_without_counting_as_a_user_change()
    {
        _harness.Drafts.Add(State(1, identity: WorkAccount.Id, addresses: To("a@example.com"), subject: "Hi"));
        Assert.True(await _launcher.OpenDraftAsync(new DraftId(1), new ComposeOpenOptions { SaveWhenLoaded = true }, Token));
        ComposeViewModel compose = Assert.Single(_host.WindowsShown);

        await AttachAsync(compose);
        _harness.Time.Advance(Quiet);
        await EventuallyAsync(() => _harness.Drafts.Saves.Count > 0);
        _harness.Time.Advance(TimeSpan.FromSeconds(5));

        DraftSaveRequest saved = Assert.Single(_harness.Drafts.Saves);
        Assert.False(saved.UserModified);
    }

    [Fact]
    public async Task Focusing_send_on_a_draft_that_is_already_open_moves_the_focus_to_send()
    {
        _harness.Drafts.Add(State(1, identity: WorkAccount.Id, addresses: To("a@example.com"), subject: "Hi"));
        Assert.True(await _launcher.OpenDraftAsync(new DraftId(1), Token));
        ComposeViewModel compose = Assert.Single(_host.WindowsShown);
        var focus = new List<ComposeFocusTarget>();
        compose.FocusRequested += (_, target) => focus.Add(target);

        Assert.True(await _launcher.OpenDraftAsync(new DraftId(1), new ComposeOpenOptions { FocusSend = true }, Token));

        Assert.Equal([ComposeFocusTarget.Send], focus);
        Assert.Single(_host.WindowsShown);
        Assert.Same(compose, Assert.Single(_host.Activated));
    }

    private static async Task<FakeComposeEditor> AttachAsync(ComposeViewModel compose)
    {
        var editor = new FakeComposeEditor();
        compose.AttachEditor(editor);
        editor.RaiseReady();
        await EventuallyAsync(() => editor.Documents.Count > 0);
        return editor;
    }
}
