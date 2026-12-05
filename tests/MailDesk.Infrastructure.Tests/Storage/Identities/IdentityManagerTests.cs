using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Compose;

namespace MailDesk.Infrastructure.Tests.Storage.Identities;

/// <summary>
/// 寄件身分的新增、修改、刪除與規則，以及「我的位址」改變時同一個交易中重算的討論串彙總（以從頭計算的對照核對）。
/// </summary>
public sealed class IdentityManagerTests : IAsyncDisposable
{
    private readonly ComposeFixture _fixture = new();
    private readonly StorageIdentityManager _manager;
    private int _changed;

    public IdentityManagerTests()
    {
        _manager = new StorageIdentityManager(_fixture.Storage, _fixture.Storage, new IdentityStore(_fixture.Store, _fixture.Time));
        _manager.Changed += (_, _) => _changed++;
    }

    private static CancellationToken Token => ComposeFixture.Token;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task Accounts_are_listed_with_their_identities_including_disabled_accounts()
    {
        ComposeAccount first = await _fixture.AccountAsync("me@example.com", "Me");
        ComposeAccount second = await _fixture.AccountAsync("other@example.org", "Other");
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = @id", new { id = second.Id.Value }, t.Transaction));

        IReadOnlyList<IdentityAccount> accounts = await _manager.ListAsync(Token);

        Assert.Equal([first.Id, second.Id], accounts.Select(account => account.Account));
        Assert.Equal([true, false], accounts.Select(account => account.IsEnabled));
        Assert.Equal("Other", accounts[1].DisplayName);
        Assert.True(Assert.Single(accounts[0].Identities).IsAccountIdentity);
    }

    [Fact]
    public async Task An_alias_is_added_after_the_existing_identities_with_trimmed_fields()
    {
        ComposeAccount account = await _fixture.AccountAsync();

        IdentityChangeResult result = await _manager.AddAsync(account.Id, new IdentityEdit(" sales@example.com ", " Sales ", " ", null), Token);

        Assert.Equal(IdentityChangeStatus.Saved, result.Status);
        SendingIdentity alias = (await _manager.ListAsync(Token))[0].Identities[1];
        Assert.Equal(result.Identity, alias.Id);
        Assert.Equal(("sales@example.com", "Sales", (string?)null, false, 1, 1L), (alias.Address, alias.DisplayName, alias.ReplyTo, alias.IsAccountIdentity, alias.SortOrder, alias.Version));
        Assert.Equal(1, _changed);
    }

    [Fact]
    public async Task Invalid_or_duplicate_addresses_and_unknown_signatures_are_rejected_without_writing()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        await _manager.AddAsync(account.Id, new IdentityEdit("sales@example.com", "Sales", null, null), Token);
        _changed = 0;

        Assert.Equal(IdentityChangeStatus.InvalidAddress, (await _manager.AddAsync(account.Id, new IdentityEdit("nope", string.Empty, null, null), Token)).Status);
        Assert.Equal(IdentityChangeStatus.DuplicateAddress, (await _manager.AddAsync(account.Id, new IdentityEdit("SALES@example.com", string.Empty, null, null), Token)).Status);
        Assert.Equal(IdentityChangeStatus.InvalidReplyTo, (await _manager.AddAsync(account.Id, new IdentityEdit("x@example.com", string.Empty, "bad", null), Token)).Status);
        Assert.Equal(IdentityChangeStatus.SignatureNotFound, (await _manager.AddAsync(account.Id, new IdentityEdit("x@example.com", string.Empty, null, new SignatureId(999)), Token)).Status);
        Assert.Equal(IdentityChangeStatus.NotFound, (await _manager.AddAsync(new AccountId(999), new IdentityEdit("x@example.com", string.Empty, null, null), Token)).Status);

        Assert.Equal(2, _fixture.Scalar<long>("SELECT count(*) FROM identity"));
        Assert.Equal(0, _changed);
    }

    [Fact]
    public async Task The_same_alias_address_may_exist_in_two_accounts()
    {
        ComposeAccount first = await _fixture.AccountAsync("me@example.com");
        ComposeAccount second = await _fixture.AccountAsync("other@example.org");

        Assert.True((await _manager.AddAsync(first.Id, new IdentityEdit("team@example.net", string.Empty, null, null), Token)).Succeeded);
        Assert.True((await _manager.AddAsync(second.Id, new IdentityEdit("team@example.net", string.Empty, null, null), Token)).Succeeded);
    }

    [Fact]
    public async Task The_account_identity_keeps_its_address_but_its_name_reply_address_and_signature_can_change()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        SignatureId signature = await _fixture.SignatureAsync(account.Identity, "<p>S</p>", "S");

        IdentityChangeResult locked = await _manager.UpdateAsync(account.Identity, new IdentityEdit("other@example.com", "Me", null, null), Token);
        IdentityChangeResult saved = await _manager.UpdateAsync(account.Identity, new IdentityEdit("ME@example.com", "Me Myself", "replies@example.com", signature), Token);

        Assert.Equal(IdentityChangeStatus.AccountAddressLocked, locked.Status);
        Assert.Equal(IdentityChangeStatus.Saved, saved.Status);
        SendingIdentity identity = Assert.Single((await _manager.ListAsync(Token))[0].Identities);
        Assert.Equal(("ME@example.com", "Me Myself", "replies@example.com", (SignatureId?)signature, 2L), (identity.Address, identity.DisplayName, identity.ReplyTo, identity.DefaultSignature, identity.Version));
    }

    [Fact]
    public async Task The_version_changes_only_with_the_address_name_or_reply_address()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        SignatureId signature = await _fixture.SignatureAsync(account.Identity, "<p>S</p>", "S");
        IdentityId alias = (await _manager.AddAsync(account.Id, new IdentityEdit("sales@example.com", "Sales", null, null), Token)).Identity!.Value;

        await _manager.UpdateAsync(alias, new IdentityEdit("sales@example.com", "Sales", null, signature), Token);
        Assert.Equal(1L, Version(alias));

        await _manager.UpdateAsync(alias, new IdentityEdit("sales@example.com", "Sales team", null, signature), Token);
        Assert.Equal(2L, Version(alias));

        await _manager.UpdateAsync(alias, new IdentityEdit("orders@example.com", "Sales team", "r@example.com", signature), Token);
        Assert.Equal(3L, Version(alias));
    }

    [Fact]
    public async Task The_account_identity_cannot_be_deleted()
    {
        ComposeAccount account = await _fixture.AccountAsync();

        IdentityChangeResult result = await _manager.DeleteAsync(account.Identity, Token);

        Assert.Equal(IdentityChangeStatus.AccountIdentityRequired, result.Status);
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT count(*) FROM identity"));
    }

    [Fact]
    public async Task Deleting_an_alias_moves_its_drafts_to_the_account_identity()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        IdentityId alias = (await _manager.AddAsync(account.Id, new IdentityEdit("sales@example.com", "Sales", null, null), Token)).Identity!.Value;
        DraftId draft = (await _fixture.Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token)).Draft!.Value;
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE draft SET identity_id = @alias WHERE id = @id", new { alias = alias.Value, id = draft.Value }, t.Transaction));

        IdentityChangeResult result = await _manager.DeleteAsync(alias, Token);

        Assert.Equal(IdentityChangeStatus.Saved, result.Status);
        Assert.Equal(account.Identity, (await _fixture.Service.GetAsync(draft, Token))!.Identity);
        Assert.Equal(IdentityChangeStatus.NotFound, (await _manager.DeleteAsync(alias, Token)).Status);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Adding_an_alias_recomputes_the_senders_and_recipients_of_the_account_threads()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        ThreadId thread = await MessageAsync(account, from: "sales+news@example.com", to: "bob@example.org");
        Assert.Equal(("sales+news@example.com", string.Empty), Summary(thread));

        IdentityId alias = (await _manager.AddAsync(account.Id, new IdentityEdit("sales@example.com", "Sales", null, null), Token)).Identity!.Value;

        // 以別名（等價形式）寄出的郵件是帳號本身寄出的：寄件者中沒有它，收件者是它的收件者
        Assert.Equal((string.Empty, "bob@example.org"), Summary(thread));
        _fixture.AssertConsistent();

        await _manager.UpdateAsync(alias, new IdentityEdit("orders@example.com", "Sales", null, null), Token);
        Assert.Equal(("sales+news@example.com", string.Empty), Summary(thread));
        _fixture.AssertConsistent();

        await _manager.UpdateAsync(alias, new IdentityEdit("Sales@example.com", "Sales", null, null), Token);
        Assert.Equal((string.Empty, "bob@example.org"), Summary(thread));

        await _manager.DeleteAsync(alias, Token);
        Assert.Equal(("sales+news@example.com", string.Empty), Summary(thread));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task An_alias_of_one_account_does_not_change_the_threads_of_another_account()
    {
        ComposeAccount first = await _fixture.AccountAsync("me@example.com");
        ComposeAccount second = await _fixture.AccountAsync("other@example.org");
        ThreadId thread = await MessageAsync(second, from: "sales@example.com", to: "bob@example.org");

        await _manager.AddAsync(first.Id, new IdentityEdit("sales@example.com", string.Empty, null, null), Token);

        Assert.Equal(("sales@example.com", string.Empty), Summary(thread));
        _fixture.AssertConsistent();
    }

    private long Version(IdentityId identity) => _fixture.Scalar<long>("SELECT version FROM identity WHERE id = @id", new { id = identity.Value });

    private async Task<ThreadId> MessageAsync(ComposeAccount account, string from, string to)
    {
        StoredMessage stored = await _fixture.WriteAsync(t =>
        {
            StoredMessage written = _fixture.Store.WriteMessage(t, account.Id, new IncomingMessage
            {
                MessageIdHeader = $"<{Guid.NewGuid():N}@example.net>",
                Subject = "Subject",
                Addresses = new MessageAddresses { From = [new EmailAddress(null, from)], To = [new EmailAddress(null, to)] },
                Date = ComposeFixture.Start,
                ReceivedAt = ComposeFixture.Start,
            });
            _fixture.Store.UpsertPlacement(t, written.Id, account.Inbox, 1, 1, PlacementFlagSet.Seen);
            return written;
        });
        return stored.Thread;
    }

    /// <summary>討論串的寄件者與收件者的位址，各以分號連接。</summary>
    private (string Senders, string Recipients) Summary(ThreadId thread)
    {
        (string senders, string recipients) = _fixture.Query<(string, string)>("SELECT senders, recipients FROM thread WHERE id = @id", new { id = thread.Value }).Single();
        return (Addresses(senders), Addresses(recipients));
    }

    private static string Addresses(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return string.Join(";", document.RootElement.EnumerateArray().Select(element => element.GetProperty("address").GetString()));
    }
}
