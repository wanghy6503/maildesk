using System.ComponentModel;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai;

/// <summary>AI 管理視窗：分頁依預留的順序排列（與登錄的先後無關）、依識別碼切換、讀取每一頁、關閉前逐頁詢問、釋放分頁。</summary>
public sealed class AiSettingsViewModelTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void Pages_are_ordered_by_their_reserved_position_regardless_of_registration_order()
    {
        using AiSettingsViewModel settings = new(
        [
            Page(AiSettingsPageIds.Audit),
            Page(AiSettingsPageIds.Mcp),
            Page(AiSettingsPageIds.Providers),
            Page(AiSettingsPageIds.MailboxAccess),
            Page(AiSettingsPageIds.DataSharing),
            Page(AiSettingsPageIds.Features),
        ]);

        Assert.Equal(
            [AiSettingsPageIds.Providers, AiSettingsPageIds.Features, AiSettingsPageIds.DataSharing, AiSettingsPageIds.MailboxAccess, AiSettingsPageIds.Mcp, AiSettingsPageIds.Audit],
            settings.Pages.Select(page => page.Id));
        Assert.Equal(AiSettingsPageIds.Providers, settings.SelectedPage!.Id);
        Assert.Equal("AI 設定", settings.Title);
    }

    [Fact]
    public async Task Loading_reads_every_page_and_selects_the_requested_one()
    {
        var pages = new List<FakePage>();
        using AiSettingsViewModel settings = new([Page(AiSettingsPageIds.Providers, pages), Page(AiSettingsPageIds.Features, pages)]);

        await settings.LoadAsync(AiSettingsPageIds.Features);

        Assert.All(pages, page => Assert.Equal(1, page.Loads));
        Assert.Equal(AiSettingsPageIds.Features, settings.SelectedPage!.Id);

        settings.ShowPage("unknown");
        Assert.Equal(AiSettingsPageIds.Features, settings.SelectedPage.Id);
    }

    [Fact]
    public async Task A_page_can_switch_to_another_page_through_its_context()
    {
        var pages = new List<FakePage>();
        using AiSettingsViewModel settings = new([Page(AiSettingsPageIds.Providers, pages), Page(AiSettingsPageIds.Features, pages)]);
        await settings.LoadAsync();

        pages[1].Context.ShowPage(AiSettingsPageIds.Providers);

        Assert.Equal(AiSettingsPageIds.Providers, settings.SelectedPage!.Id);
    }

    [Fact]
    public async Task Closing_asks_each_page_and_a_page_that_refuses_is_shown()
    {
        var pages = new List<FakePage>();
        using AiSettingsViewModel settings = new([Page(AiSettingsPageIds.Providers, pages), Page(AiSettingsPageIds.Features, pages)]);
        pages[1].CanLeave = false;

        Assert.False(await settings.ConfirmCloseAsync());
        Assert.Equal(AiSettingsPageIds.Features, settings.SelectedPage!.Id);

        pages[1].CanLeave = true;
        Assert.True(await settings.ConfirmCloseAsync());
        Assert.All(pages, page => Assert.Equal(2, page.LeaveRequests));
    }

    [Fact]
    public void Disposing_releases_every_page_and_cancels_their_work()
    {
        var pages = new List<FakePage>();
        AiSettingsViewModel settings = new([Page(AiSettingsPageIds.Providers, pages), Page(AiSettingsPageIds.Features, pages)]);
        CancellationToken lifetime = pages[0].Context.Lifetime;

        settings.Dispose();

        Assert.All(pages, page => Assert.True(page.Disposed));
        Assert.True(lifetime.IsCancellationRequested);
    }

    private static AiSettingsPageFactory Page(string id, List<FakePage>? created = null) => context =>
    {
        var page = new FakePage(id, context);
        created?.Add(page);
        return page;
    };

    private sealed class FakePage(string id, AiSettingsPageContext context) : IAiSettingsPage
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public string Id { get; } = id;

        public string Title => Id;

        public AiSettingsPageContext Context { get; } = context;

        public int Loads { get; private set; }

        public int LeaveRequests { get; private set; }

        public bool CanLeave { get; set; } = true;

        public bool Disposed { get; private set; }

        public Task LoadAsync()
        {
            Loads++;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Loads)));
            return Task.CompletedTask;
        }

        public Task<bool> ConfirmLeaveAsync()
        {
            LeaveRequests++;
            return Task.FromResult(CanLeave);
        }

        public void Dispose() => Disposed = true;
    }
}
