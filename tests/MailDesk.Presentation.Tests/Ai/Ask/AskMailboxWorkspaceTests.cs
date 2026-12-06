using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Ask;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Ai.Ask;

/// <summary>
/// 助手在工作區中的模式：取代清單與閱讀區、與待寄匣和聯絡人互相取代、返回與 Esc 不動到隱藏的清單；
/// 開啟引用時回到郵件的工作區並選到那個討論串。
/// </summary>
public sealed class AskMailboxWorkspaceTests
{
    private static readonly ThreadId First = new(1);
    private static readonly ThreadId Second = new(2);
    private static readonly ThreadId Elsewhere = new(9);

    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));
    private readonly List<(MailboxView View, IReadOnlyList<ThreadId> Threads)> _shown = [];
    private readonly List<ThreadId> _openedElsewhere = [];

    [Fact]
    public void The_assistant_replaces_the_other_workspace_modes_and_they_replace_it()
    {
        var changed = new List<string?>();
        _workspace.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _workspace.ShowContacts();
        _workspace.ShowAssistant();

        Assert.True(_workspace.IsAssistantShown);
        Assert.False(_workspace.IsContactsShown);
        Assert.Contains(nameof(WorkspaceContext.IsAssistantShown), changed);
        Assert.Contains(nameof(WorkspaceContext.IsListReplaced), changed);

        _workspace.ShowOutbox();
        Assert.False(_workspace.IsAssistantShown);
        Assert.True(_workspace.IsListReplaced);

        _workspace.ShowAssistant();
        _workspace.Search("budget");
        Assert.False(_workspace.IsAssistantShown);
    }

    [Fact]
    public void Back_and_escape_leave_the_hidden_list_alone_while_the_assistant_is_shown()
    {
        _workspace.SetItems([First, Second], []);
        _workspace.SelectAll();
        _workspace.ShowAssistant();

        Assert.False(_workspace.Escape());
        Assert.False(_workspace.GoBack());
        Assert.Equal(2, _workspace.SelectionCount);
        Assert.Empty(_workspace.TargetThreads);
    }

    [Fact]
    public async Task A_cited_thread_in_the_original_view_is_selected_there()
    {
        _workspace.SetItems([First, Second], []);
        _workspace.Click(First);
        _workspace.ShowAssistant();
        var focus = new List<FocusRegion>();
        _workspace.Focus.FocusRequested += (_, target) => focus.Add(target.Region);

        await Navigation().OpenAsync(Second, AskTesting.Token);

        Assert.False(_workspace.IsAssistantShown);
        Assert.Equal(MailboxViewKind.UnifiedInbox, _workspace.CurrentView.Kind);
        Assert.Equal([Second], _workspace.SelectedThreads);
        Assert.Equal([FocusRegion.List], focus);
        Assert.Empty(_shown);
        Assert.Empty(_openedElsewhere);
    }

    [Fact]
    public async Task A_cited_thread_outside_the_original_view_is_looked_for_in_all_mail()
    {
        _workspace.SetItems([First], []);
        _workspace.ShowAssistant();
        AskMailboxNavigation navigation = Navigation((view, threads) =>
        {
            _workspace.NavigateTo(view);
            _workspace.SetItems([Elsewhere], []);
            _workspace.Click(threads[0]);
        });

        await navigation.OpenAsync(Elsewhere, AskTesting.Token);

        (MailboxView view, IReadOnlyList<ThreadId> threads) = Assert.Single(_shown);
        Assert.Equal((MailboxViewKind.AllMail, (AccountId?)null), (view.Kind, view.Account));
        Assert.Equal([Elsewhere], threads);
        Assert.Equal([Elsewhere], _workspace.SelectedThreads);
        Assert.Empty(_openedElsewhere);
    }

    [Fact]
    public async Task A_cited_thread_that_the_mail_workspace_cannot_show_opens_on_its_own()
    {
        _workspace.ShowAssistant();

        await Navigation().OpenAsync(Elsewhere, AskTesting.Token);

        Assert.Single(_shown);
        Assert.Equal([Elsewhere], _openedElsewhere);
        Assert.False(_workspace.IsAssistantShown);
    }

    private AskMailboxNavigation Navigation(Action<MailboxView, IReadOnlyList<ThreadId>>? show = null) => new(
        _workspace,
        (view, threads, _) =>
        {
            _shown.Add((view, threads));
            show?.Invoke(view, threads);
            return Task.CompletedTask;
        },
        _openedElsewhere.Add);
}
