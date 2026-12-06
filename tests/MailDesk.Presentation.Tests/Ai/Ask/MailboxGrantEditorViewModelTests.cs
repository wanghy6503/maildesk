using MailDesk.Core.Ai.Access;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Ask;

/// <summary>
/// 授權的編輯（助手與 MCP 共用）：等級、帳號、每個帳號排除的資料夾與標籤；新加入的帳號預設排除垃圾郵件與垃圾桶；
/// 既有的授權少了它們時提示並可以一鍵排除；只有保存時才改變授權。
/// </summary>
public sealed class MailboxGrantEditorViewModelTests
{
    private static readonly FolderId Inbox = new(10);
    private static readonly FolderId Projects = new(11);
    private static readonly FolderId Archive2026 = new(12);
    private static readonly FolderId Junk = new(13);
    private static readonly FolderId Trash = new(14);
    private static readonly FolderId Receipts = new(20);
    private static readonly FolderId PersonalJunk = new(21);

    private readonly FakeGrants _grants = new();
    private readonly FakeDirectory _directory = new()
    {
        Value = new MailboxDirectory(
            [
                new AccountFolders(Mail.WorkAccount,
                [
                    Folder(Inbox, "Inbox", FolderRole.Inbox),
                    Folder(Projects, "Projects", FolderRole.General, children: [Folder(Archive2026, "2026", FolderRole.General)]),
                    Folder(Junk, "Junk", FolderRole.Junk),
                    Folder(Trash, "Trash", FolderRole.Trash),
                ]),
                new AccountFolders(Mail.PersonalAccount,
                [
                    Folder(Receipts, "Receipts", FolderRole.General, label: true),
                    Folder(PersonalJunk, "Spam", FolderRole.Junk),
                ]),
            ],
            new Dictionary<MailboxViewKind, FolderCounts>()),
    };

    public MailboxGrantEditorViewModelTests()
    {
        _grants.Defaults[Mail.Work] = [Junk, Trash];
        _grants.Defaults[Mail.Personal] = [PersonalJunk];
    }

    [Fact]
    public async Task Loading_shows_the_level_every_account_and_its_folders_with_the_current_exclusions()
    {
        using CultureScope culture = CultureScope.Chinese();
        _grants.SetGrant(AiClientKind.Assistant, new MailboxGrant(MailboxAccessLevel.Draft, [new AccountGrant(Mail.Work, [Junk, Trash, Projects])]));
        MailboxGrantEditorViewModel editor = Editor();

        await editor.LoadAsync(AskTesting.Token);

        Assert.True(editor.IsLoaded);
        Assert.Equal("助手的信箱存取", editor.Heading);
        Assert.Equal(MailboxAccessLevel.Draft, editor.SelectedLevel.Level);
        Assert.Equal([MailboxAccessLevel.ReadOnly, MailboxAccessLevel.Organize, MailboxAccessLevel.Draft, MailboxAccessLevel.Send], editor.Levels.Select(level => level.Level));
        Assert.Equal([true, false], editor.Accounts.Select(account => account.IsGranted));
        MailboxGrantAccountViewModel work = editor.Accounts[0];
        Assert.Equal("青嶼科技（me@example.com）", work.Title);
        Assert.Equal(
            [("Inbox", 0, false), ("Projects", 0, true), ("2026", 1, false), ("Junk", 0, true), ("Trash", 0, true)],
            work.Folders.Select(folder => (folder.Name, folder.Depth, folder.IsExcluded)));
        Assert.Empty(work.MissingExclusions);
        Assert.Equal("標籤", editor.Accounts[1].Folders[0].Tag);
        Assert.Null(editor.AccountsEmpty);
    }

    [Fact]
    public async Task Granting_an_account_excludes_its_junk_and_trash_by_default_and_the_user_can_undo_it()
    {
        MailboxGrantEditorViewModel editor = await LoadedAsync();

        editor.Accounts[0].IsGranted = true;
        await editor.CurrentWork;

        Assert.Equal([Junk, Trash], editor.Accounts[0].Folders.Where(folder => folder.IsExcluded).Select(folder => folder.Id));
        editor.Accounts[0].Folders.Single(folder => folder.Id == Trash).IsExcluded = false;
        Assert.True(editor.Save());
        AccountGrant saved = Assert.Single(_grants.GetGrant(AiClientKind.Assistant).Accounts);
        Assert.Equal(Mail.Work, saved.Account);
        Assert.Equal([Junk], saved.ExcludedFolders);
    }

    [Fact]
    public async Task An_existing_grant_without_the_junk_or_trash_exclusion_is_flagged_and_can_be_fixed_in_one_step()
    {
        _grants.SetGrant(AiClientKind.Assistant, new MailboxGrant(MailboxAccessLevel.ReadOnly, [new AccountGrant(Mail.Work, [Junk])]));
        MailboxGrantEditorViewModel editor = await LoadedAsync();
        MailboxGrantAccountViewModel work = editor.Accounts[0];

        Assert.Equal([Trash], work.MissingExclusions);
        Assert.True(work.HasMissingExclusions);
        Assert.True(work.ExcludeMissingCommand.CanExecute(null));

        work.ExcludeMissingCommand.Execute(null);

        Assert.False(work.HasMissingExclusions);
        Assert.True(work.Folders.Single(folder => folder.Id == Trash).IsExcluded);
        Assert.Single(_grants.Saved);
        Assert.True(editor.Save());
        Assert.Equal([Junk, Trash], _grants.GetGrant(AiClientKind.Assistant).Accounts.Single().ExcludedFolders.OrderBy(folder => folder.Value));
    }

    [Fact]
    public async Task Nothing_changes_until_saved_and_saving_writes_the_level_the_accounts_and_kept_unknown_exclusions()
    {
        var gone = new FolderId(999);
        _grants.SetGrant(AiClientKind.Mcp, new MailboxGrant(MailboxAccessLevel.ReadOnly, [new AccountGrant(Mail.Work, [Junk, Trash, gone])]));
        _grants.Saved.Clear();
        MailboxGrantEditorViewModel editor = Editor(AiClientKind.Mcp);
        await editor.LoadAsync(AskTesting.Token);

        editor.SelectedLevel = editor.Levels.Single(level => level.Level == MailboxAccessLevel.Organize);
        editor.Accounts[1].IsGranted = true;
        await editor.CurrentWork;

        Assert.Empty(_grants.Saved);
        Assert.True(editor.Save());
        (AiClientKind client, MailboxGrant grant) = Assert.Single(_grants.Saved);
        Assert.Equal(AiClientKind.Mcp, client);
        Assert.Equal(MailboxAccessLevel.Organize, grant.Level);
        Assert.Equal([Mail.Work, Mail.Personal], grant.Accounts.Select(account => account.Account));
        Assert.Equal([Junk, Trash, gone], grant.Accounts[0].ExcludedFolders);
        Assert.Equal([PersonalJunk], grant.Accounts[1].ExcludedFolders);
        Assert.Empty(_grants.GetGrant(AiClientKind.Assistant).Accounts);
    }

    [Fact]
    public async Task Removing_an_account_from_the_grant_closes_it_to_the_client()
    {
        _grants.SetGrant(AiClientKind.Assistant, new MailboxGrant(MailboxAccessLevel.Send, [new AccountGrant(Mail.Work, [Junk, Trash])]));
        MailboxGrantEditorViewModel editor = await LoadedAsync();

        editor.Accounts[0].IsGranted = false;

        Assert.True(editor.Save());
        Assert.Empty(_grants.GetGrant(AiClientKind.Assistant).Accounts);
        Assert.Equal(MailboxAccessLevel.Send, _grants.GetGrant(AiClientKind.Assistant).Level);
    }

    [Fact]
    public async Task The_mcp_editor_has_its_own_heading_and_an_empty_mailbox_is_explained()
    {
        using CultureScope culture = CultureScope.Chinese();
        _directory.Value = Mail.Directory();
        MailboxGrantEditorViewModel editor = Editor(AiClientKind.Mcp);

        Assert.False(editor.Save());
        await editor.LoadAsync(AskTesting.Token);

        Assert.Equal("外部代理（MCP）的信箱存取", editor.Heading);
        Assert.Equal("還沒有任何帳號。", editor.AccountsEmpty);
    }

    private MailboxGrantEditorViewModel Editor(AiClientKind client = AiClientKind.Assistant) =>
        new(client, new MailboxGrantEditorServices(_grants, _grants, _directory));

    private async Task<MailboxGrantEditorViewModel> LoadedAsync()
    {
        MailboxGrantEditorViewModel editor = Editor();
        await editor.LoadAsync(AskTesting.Token);
        return editor;
    }

    private static MailFolder Folder(FolderId id, string name, FolderRole role, bool label = false, IReadOnlyList<MailFolder>? children = null) =>
        new(id, name, role, label, new FolderCounts(0, 0), children ?? []);
}
