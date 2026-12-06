using MailDesk.Core.Ai.Access;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Access;

/// <summary>「助手的信箱存取」分頁：以共用的編輯元件編輯助手的授權，儲存才生效，關閉前詢問未儲存的變更。</summary>
public sealed class AssistantAccessPageTests : IDisposable
{
    private readonly AiHarness _harness = new();
    private readonly GrantHarness _grants = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task The_page_edits_the_assistant_grant_and_saves_it_only_when_asked()
    {
        _grants.Grants.SetGrant(AiClientKind.Mcp, new MailboxGrant(MailboxAccessLevel.Send, [new AccountGrant(Mail.Personal, [])]));
        _grants.Grants.Saved.Clear();
        AssistantAccessPageViewModel page = await OpenAsync();

        Assert.Equal(AiSettingsPageIds.MailboxAccess, page.Id);
        Assert.Equal("助手的信箱存取", page.Title);
        Assert.Equal(AiClientKind.Assistant, page.Access.Editor.Client);
        Assert.Equal(MailboxAccessLevel.ReadOnly, page.Access.Editor.SelectedLevel.Level);
        Assert.All(page.Access.Editor.Accounts, account => Assert.False(account.IsGranted));

        page.Access.Editor.SelectedLevel = page.Access.Editor.Levels[1];
        page.Access.Editor.Accounts[0].IsGranted = true;
        await page.Access.Editor.CurrentWork;
        Assert.Empty(_grants.Grants.Saved);

        page.SaveCommand.Execute(null);

        (AiClientKind client, MailboxGrant grant) = Assert.Single(_grants.Grants.Saved);
        Assert.Equal(AiClientKind.Assistant, client);
        Assert.Equal(MailboxAccessLevel.Organize, grant.Level);
        Assert.Equal(Mail.Work, Assert.Single(grant.Accounts).Account);
        Assert.Equal("已儲存存取範圍，下一次工具呼叫就會套用。", page.Message);
        Assert.Equal(MailboxAccessLevel.Send, _grants.Grants.GetGrant(AiClientKind.Mcp).Level);
    }

    [Fact]
    public async Task Leaving_with_unsaved_changes_offers_to_save_discard_or_stay()
    {
        AssistantAccessPageViewModel page = await OpenAsync();
        page.Access.Editor.Accounts[0].IsGranted = true;
        await page.Access.Editor.CurrentWork;

        Task<bool> stay = page.ConfirmLeaveAsync();
        Assert.Equal("助手的信箱存取有尚未儲存的變更。", _harness.Dialogs.Shown[^1].Dialog.Message);
        _harness.Answer(ConfirmationChoice.Cancel);
        Assert.False(await stay);

        Task<bool> discard = page.ConfirmLeaveAsync();
        _harness.Answer(ConfirmationChoice.Secondary);
        Assert.True(await discard);
        Assert.Empty(_grants.Grants.Saved);
    }

    [Fact]
    public async Task Without_changes_leaving_asks_nothing()
    {
        _grants.Grants.SetGrant(AiClientKind.Assistant, new MailboxGrant(MailboxAccessLevel.Draft, [new AccountGrant(Mail.Work, [GrantHarness.Trash, GrantHarness.Junk])]));
        AssistantAccessPageViewModel page = await OpenAsync();

        Assert.False(page.Access.IsDirty);
        Assert.True(await page.ConfirmLeaveAsync());
        Assert.Empty(_harness.Dialogs.Shown);
    }

    private async Task<AssistantAccessPageViewModel> OpenAsync()
    {
        var page = new AssistantAccessPageViewModel(_harness.Services, _grants.Services, _harness.Context);
        await page.LoadAsync();
        return page;
    }
}
