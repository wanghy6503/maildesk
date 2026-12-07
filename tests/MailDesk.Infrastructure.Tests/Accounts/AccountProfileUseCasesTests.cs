using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Accounts;

/// <summary>
/// 帳號的設定：改名、識別色、排列順序與設定資料的讀取；以及重新設定一個既有的帳號（即使它的設定無法使用、或主機改變了，
/// 仍然取代那個帳號的設定，而不是新增另一個帳號）。
/// </summary>
public sealed class AccountProfileUseCasesTests : IAsyncLifetime
{
    private readonly AccountUseCaseHarness _harness = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task Renaming_trims_the_name_allows_an_empty_one_and_leaves_the_sender_name_alone()
    {
        AccountId account = await _harness.Mail.AddAccountAsync("user@example.com");

        Assert.True(await _harness.UseCases.RenameAsync(account, "  Work  ", Token));
        Assert.Equal("Work", _harness.AccountRow(account).DisplayName);
        Assert.Equal("Me", _harness.Mail.Scalar<string>("SELECT display_name FROM identity WHERE account_id = @Id AND is_account = 1", new { Id = account.Value }));

        Assert.True(await _harness.UseCases.RenameAsync(account, " ", Token));
        Assert.Equal(string.Empty, _harness.AccountRow(account).DisplayName);
    }

    [Fact]
    public async Task Renaming_refuses_a_local_archive_and_a_missing_account()
    {
        LocalArchiveAccount archive = await _harness.Mail.WriteAsync(t => _harness.Mail.Store.EnsureLocalArchive(t, "Archive", "Imported"));

        Assert.False(await _harness.UseCases.RenameAsync(archive.Account, "Other", Token));
        Assert.False(await _harness.UseCases.RenameAsync(new AccountId(999), "Other", Token));
        Assert.Equal("Archive", _harness.Mail.Scalar<string>("SELECT display_name FROM account WHERE id = @Id", new { Id = archive.Account.Value }));
    }

    [Fact]
    public async Task The_identity_color_is_one_to_eight_and_a_missing_account_changes_nothing()
    {
        AccountId account = await _harness.Mail.AddAccountAsync("user@example.com");

        Assert.True(await _harness.UseCases.SetIdentityColorAsync(account, 7, Token));
        Assert.Equal(7L, _harness.Mail.Scalar<long>("SELECT identity_color FROM account WHERE id = @Id", new { Id = account.Value }));
        Assert.False(await _harness.UseCases.SetIdentityColorAsync(new AccountId(999), 3, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _harness.UseCases.SetIdentityColorAsync(account, 0, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _harness.UseCases.SetIdentityColorAsync(account, 9, Token));
    }

    [Fact]
    public async Task Reordering_changes_the_folder_pane_order_and_notifies_it()
    {
        AccountId first = await _harness.Mail.AddAccountAsync("first@example.com");
        AccountId second = await _harness.Mail.AddAccountAsync("second@example.com");
        AccountId third = await _harness.Mail.AddAccountAsync("third@example.com");
        var time = new ManualTimeProvider(MailFixture.Start);
        using var directory = new StorageMailboxDirectory(_harness.Mail.Storage, _harness.Mail.Storage, time, NullLogger<StorageMailboxDirectory>.Instance);
        int notifications = 0;
        directory.Changed += (_, _) => notifications++;

        // 只列出要排在最前面的帳號；不存在與重複的帳號略過，其餘依原本的順序接在後面
        await _harness.UseCases.ReorderAsync([third, new AccountId(999), first, third], Token);
        time.Advance(StorageMailboxDirectory.MaxDelay);

        Assert.Equal(1, notifications);
        Assert.Equal([third, first, second], (await directory.GetAsync(Token)).Accounts.Select(entry => entry.Account.Id));
        Assert.Equal([third, first, second], (await new AccountProfileReader(_harness.Mail.Storage).ListAsync(Token)).Select(profile => profile.Id));
        Assert.Equal([0L, 1L, 2L], _harness.Mail.Query<long>("SELECT sort_order FROM account ORDER BY sort_order"));
    }

    [Fact]
    public async Task The_profiles_carry_the_names_colors_and_the_switches_in_the_folder_pane_order()
    {
        AccountId account = await _harness.Mail.AddAccountAsync("user@example.com");
        LocalArchiveAccount archive = await _harness.Mail.WriteAsync(t => _harness.Mail.Store.EnsureLocalArchive(t, "Archive", "Imported"));
        _harness.Mail.Connection.Execute("UPDATE account SET enabled = 0, sending_paused = 1 WHERE id = @Id", new { Id = account.Value });

        IReadOnlyList<AccountProfile> profiles = await new AccountProfileReader(_harness.Mail.Storage).ListAsync(Token);

        Assert.Equal(2, profiles.Count);
        Assert.Equal(new AccountProfile(account, "Me", "user@example.com", profiles[0].IdentityColor, false, false, true), profiles[0]);
        Assert.Equal((archive.Account, "Archive", string.Empty, true, true, false), (profiles[1].Id, profiles[1].DisplayName, profiles[1].Address, profiles[1].IsLocalArchive, profiles[1].Enabled, profiles[1].SendingPaused));
    }

    [Fact]
    public async Task Reconfiguring_an_account_whose_settings_cannot_be_used_replaces_them_instead_of_adding_another_account()
    {
        AccountId account = await _harness.Mail.AddAccountAsync("User@Example.com");

        AccountSetupResult result = await _harness.UseCases.AddPasswordAccountAsync(
            AccountUseCaseHarness.PasswordRequest() with { ReplacesAccount = account },
            AccountUseCaseHarness.Password,
            Token);

        Assert.Equal(AccountSetupOutcome.Reconnected, result.Outcome);
        Assert.Equal(account, result.Account);
        Assert.Equal(1, _harness.AccountCount());
        AccountConnectionSettings settings = await _harness.SettingsOfAsync(account);
        Assert.Equal(AccountUseCaseHarness.Password, _harness.Secrets.ValueOf(settings.Incoming.Secret));
        Assert.Equal("Me", _harness.AccountRow(account).DisplayName);
        Assert.Equal([$"settings:{account.Value}"], _harness.Sync.Calls);
    }

    [Fact]
    public async Task Reconfiguring_with_another_incoming_host_keeps_the_same_account_and_deletes_its_old_secret()
    {
        (AccountId account, SecretId oldSecret) = await _harness.SeedPasswordAccountAsync("user@example.com", host: "mail.example.org");

        AccountSetupResult result = await _harness.UseCases.AddPasswordAccountAsync(
            AccountUseCaseHarness.PasswordRequest() with { ReplacesAccount = account },
            "fictional-password-2",
            Token);

        Assert.Equal(AccountSetupOutcome.Reconnected, result.Outcome);
        Assert.Equal(1, _harness.AccountCount());
        AccountConnectionSettings settings = await _harness.SettingsOfAsync(account);
        Assert.Equal("imap.example.com", settings.Incoming.Host);
        Assert.Null(_harness.Secrets.ValueOf(oldSecret));
    }

    [Fact]
    public async Task Reconfiguring_cannot_change_the_address_or_reach_a_missing_account()
    {
        (AccountId account, _) = await _harness.SeedPasswordAccountAsync("user@example.com");

        await Assert.ThrowsAsync<ArgumentException>(() => _harness.UseCases.AddPasswordAccountAsync(
            AccountUseCaseHarness.PasswordRequest("other@example.com") with { ReplacesAccount = account },
            AccountUseCaseHarness.Password,
            Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _harness.UseCases.AddPasswordAccountAsync(
            AccountUseCaseHarness.PasswordRequest() with { ReplacesAccount = new AccountId(999) },
            AccountUseCaseHarness.Password,
            Token));

        Assert.Single(_harness.AddedSecrets);
        Assert.Empty(_harness.Check.Checked);
        Assert.Equal(1, _harness.AccountCount());
    }

    [Fact]
    public async Task Reconfiguring_an_oauth_account_as_another_account_writes_nothing()
    {
        await _harness.ImportGoogleClientAsync();
        AccountId account = await _harness.Mail.AddAccountAsync("someone@example.com");
        _harness.OAuth.Google.Address = "someone-else@example.com";
        IReadOnlyDictionary<SecretId, string> before = _harness.Secrets.Values;

        AccountSetupResult result = await _harness.WithBrowserAsync(
            _harness.OAuth.Google,
            () => _harness.UseCases.AddOAuthAccountAsync(new OAuthAccountRequest(MailProviders.Google, string.Empty) { ReplacesAccount = account }, cancellationToken: Token));

        Assert.Equal(AccountSetupOutcome.OAuthSignInFailed, result.Outcome);
        Assert.Equal(OAuthSignInOutcome.WrongAccount, result.OAuthSignIn?.Outcome);
        Assert.Equal(before, _harness.Secrets.Values);
        Assert.Equal(1, _harness.AccountCount());
        Assert.Empty(_harness.Sync.Calls);
    }

    [Fact]
    public async Task Reconfiguring_an_oauth_account_signs_in_as_that_account_and_replaces_its_settings()
    {
        await _harness.ImportGoogleClientAsync();
        AccountId account = await _harness.Mail.AddAccountAsync("someone@example.com");
        _harness.OAuth.Google.Address = "Someone@example.com";

        AccountSetupResult result = await _harness.WithBrowserAsync(
            _harness.OAuth.Google,
            () => _harness.UseCases.AddOAuthAccountAsync(new OAuthAccountRequest(MailProviders.Google, string.Empty) { ReplacesAccount = account }, cancellationToken: Token));

        Assert.Equal(AccountSetupOutcome.Reconnected, result.Outcome);
        Assert.Equal(account, result.Account);
        Assert.Equal(1, _harness.AccountCount());
        AccountConnectionSettings settings = await _harness.SettingsOfAsync(account);
        Assert.Equal(MailProviders.Google.Incoming.Host, settings.Incoming.Host);
        Assert.Equal([$"settings:{account.Value}"], _harness.Sync.Calls);
    }
}
