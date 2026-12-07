using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Settings.Pages;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Settings.Pages;

/// <summary>「撰寫與寄送」頁：每個選擇立即以撰寫與寄送的讀寫方法保存；預設寄件身分列出所有身分；管理視窗開在指定的頁。</summary>
public sealed class ComposePageTests
{
    private static readonly SettingsCenterPageContext Context = new(() => null, (_, _) => { }, CancellationToken.None);

    private readonly InMemorySettingsStore _store = new();
    private readonly FakeIdentities _identities = new();
    private readonly RecordingManagement _management = new();

    [Fact]
    public void Each_choice_is_saved_at_once_and_read_back_by_compose_and_sending()
    {
        using var page = new ComposePage(_store, _identities, _management, Context);

        page.ReplyInNewWindow = true;
        page.SelectedFormat = page.Formats.Single(option => option.Value == DraftFormat.Plain);
        page.Spellcheck = false;
        page.SelectedUndo = page.UndoChoices.Single(option => option.Value == 20);

        ComposePreferences saved = ComposePreferences.Read(_store);
        Assert.True(saved.ReplyInNewWindow);
        Assert.Equal(DraftFormat.Plain, saved.Format);
        Assert.False(saved.Spellcheck);
        Assert.Equal(20, SendingPreferences.Read(_store).EffectiveUndoSeconds);
        Assert.Equal(DraftFormat.Plain, page.SelectedFormat.Value);
        Assert.Equal(20, page.SelectedUndo.Value);
    }

    [Fact]
    public async Task The_default_sender_lists_every_identity_after_loading_and_saves_the_chosen_one()
    {
        _identities.Items.Add(Identity(1, "me@example.com", "Me"));
        _identities.Items.Add(Identity(2, "alias@example.org", string.Empty));
        using var page = new ComposePage(_store, _identities, _management, Context);
        Assert.Single(page.IdentityChoices);
        Assert.Null(page.SelectedIdentity.Value);

        await page.LoadAsync();

        Assert.Equal([null, 1L, 2L], page.IdentityChoices.Select(option => option.Value));
        Assert.Contains("me@example.com", page.IdentityChoices[1].Text, StringComparison.Ordinal);
        Assert.Equal("alias@example.org", page.IdentityChoices[2].Text);

        page.SelectedIdentity = page.IdentityChoices[2];
        Assert.Equal(2, ComposePreferences.Read(_store).DefaultIdentity);

        page.SelectedIdentity = page.IdentityChoices[0];
        Assert.Null(ComposePreferences.Read(_store).DefaultIdentity);
    }

    [Fact]
    public void A_saved_identity_that_no_longer_exists_shows_as_none()
    {
        ComposePreferences.Save(_store, ComposePreferences.Default with { DefaultIdentity = 99 });
        using var page = new ComposePage(_store, _identities, _management, Context);

        Assert.Null(page.SelectedIdentity.Value);
    }

    [Fact]
    public void The_management_buttons_open_the_management_window_on_their_page()
    {
        using var page = new ComposePage(_store, _identities, _management, Context);

        page.ManageIdentitiesCommand.Execute(null);
        page.ManageSignaturesCommand.Execute(null);
        page.ManageTemplatesCommand.Execute(null);

        Assert.Equal([ComposeManagementPage.Identities, ComposeManagementPage.Signatures, ComposeManagementPage.Templates], _management.Opened);
    }

    [Fact]
    public async Task With_sample_data_identities_and_management_are_unavailable_and_say_so()
    {
        using var page = new ComposePage(_store, null, null, Context);
        await page.LoadAsync();

        Assert.False(page.IdentitiesAvailable);
        Assert.False(page.ManagementAvailable);
        Assert.Equal(SettingsPage.SampleDataUnavailableText, page.SampleDataNote);
        Assert.False(page.ManageIdentitiesCommand.CanExecute(null));

        // 不依賴帳號的偏好仍可以設定
        page.Spellcheck = false;
        Assert.False(ComposePreferences.Read(_store).Spellcheck);
    }

    [Fact]
    public async Task A_failed_identity_list_is_explained_on_the_page()
    {
        _identities.Failure = new InvalidOperationException("The database is unavailable.");
        List<Exception> failures = [];
        using var page = new ComposePage(_store, _identities, _management, Context, failures.Add);

        await page.LoadAsync();

        Assert.NotNull(page.Message);
        Assert.Single(failures);
    }

    private static SendingIdentity Identity(long id, string address, string name) =>
        new(new IdentityId(id), new AccountId(1), address, name, null, null, id == 1, (int)id, 1);

    private sealed class FakeIdentities : IIdentityDirectory
    {
        public List<SendingIdentity> Items { get; } = [];

        public Exception? Failure { get; set; }

        public Task<IReadOnlyList<SendingIdentity>> ListAsync(CancellationToken cancellationToken = default) =>
            Failure is { } failure ? Task.FromException<IReadOnlyList<SendingIdentity>>(failure) : Task.FromResult<IReadOnlyList<SendingIdentity>>([.. Items]);
    }

    private sealed class RecordingManagement : IComposeManagementLauncher
    {
        public List<ComposeManagementPage> Opened { get; } = [];

        public void Open(ComposeManagementPage page, AccountId? account = null, ComposeViewModel? draft = null, bool createTemplateFromDraft = false) =>
            Opened.Add(page);
    }
}
