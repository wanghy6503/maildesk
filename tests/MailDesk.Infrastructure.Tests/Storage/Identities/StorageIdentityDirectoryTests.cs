using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Identities;

public sealed class StorageIdentityDirectoryTests : IDisposable
{
    private readonly MailFixture _mail = new();
    private readonly StorageIdentityDirectory _directory;

    public StorageIdentityDirectoryTests() => _directory = new StorageIdentityDirectory(_mail.Storage);

    public void Dispose() => _mail.Dispose();

    [Fact]
    public async Task Without_accounts_there_are_no_identities()
    {
        Assert.Empty(await _directory.ListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Every_account_has_its_account_identity_with_the_mailbox_address()
    {
        AccountId account = await _mail.AddAccountAsync("me@example.com");

        SendingIdentity identity = Assert.Single(await _directory.ListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(account, identity.Account);
        Assert.Equal("me@example.com", identity.Address);
        Assert.True(identity.IsAccountIdentity);
        Assert.Null(identity.DefaultSignature);
    }

    [Fact]
    public async Task Identities_are_listed_by_account_order_and_then_by_identity_order()
    {
        AccountId first = await _mail.AddAccountAsync("first@example.com");
        AccountId second = await _mail.AddAccountAsync("second@example.org");
        await AddAliasAsync(second, "zeta@example.org", "Zeta", sortOrder: 5);
        await AddAliasAsync(first, "alias@example.com", "Alias", sortOrder: -1, replyTo: "replies@example.com");

        IReadOnlyList<SendingIdentity> identities = await _directory.ListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["alias@example.com", "first@example.com", "second@example.org", "zeta@example.org"], identities.Select(identity => identity.Address));
        Assert.Equal([first, first, second, second], identities.Select(identity => identity.Account));
        SendingIdentity alias = identities[0];
        Assert.False(alias.IsAccountIdentity);
        Assert.Equal("Alias", alias.DisplayName);
        Assert.Equal("replies@example.com", alias.ReplyTo);
    }

    [Fact]
    public async Task The_default_signature_of_an_identity_is_reported()
    {
        AccountId account = await _mail.AddAccountAsync();
        long signature = await _mail.WriteAsync(t => t.Connection.ExecuteScalar<long>(
            "INSERT INTO signature (name, document, html, text, created_at, updated_at) VALUES ('Default', '{}', '<p>Hi</p>', 'Hi', 0, 0) RETURNING id",
            transaction: t.Transaction));
        await _mail.WriteAsync(t => t.Connection.Execute(
            "UPDATE identity SET signature_id = @signature WHERE account_id = @account",
            new { signature, account = account.Value },
            t.Transaction));

        SendingIdentity identity = Assert.Single(await _directory.ListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(new SignatureId(signature), identity.DefaultSignature);
    }

    [Fact]
    public async Task Identities_of_disabled_accounts_are_not_listed_because_they_cannot_send()
    {
        AccountId enabled = await _mail.AddAccountAsync("on@example.com");
        AccountId disabled = await _mail.AddAccountAsync("off@example.com");
        await _mail.WriteAsync(t => t.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = @id", new { id = disabled.Value }, t.Transaction));

        SendingIdentity identity = Assert.Single(await _directory.ListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(enabled, identity.Account);
    }

    private Task<int> AddAliasAsync(AccountId account, string address, string name, int sortOrder, string? replyTo = null) =>
        _mail.WriteAsync(t => t.Connection.Execute(
            "INSERT INTO identity (account_id, address, display_name, reply_to, sort_order, created_at) VALUES (@account, @address, @name, @replyTo, @sortOrder, 0)",
            new { account = account.Value, address, name, replyTo, sortOrder },
            t.Transaction));
}
