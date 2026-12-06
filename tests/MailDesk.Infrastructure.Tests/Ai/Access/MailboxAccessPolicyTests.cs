using MailDesk.Core.Ai.Access;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Ai.Access;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Access;

public sealed class MailboxAccessPolicyTests : IDisposable
{
    private readonly MailboxAccessFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task No_account_is_open_until_a_grant_is_saved()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello"));

        Assert.Equal(MailboxGrant.None, _fixture.Policy.GetGrant(AiClientKind.Assistant));
        Assert.Empty(_fixture.Policy.GetGrant(AiClientKind.Mcp).Accounts);
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));
        Assert.Equal(MailboxAccessResult.Denied, await _fixture.Policy.CheckAccountAsync(AiClientKind.Assistant, MailboxAccessLevel.ReadOnly, account.Id, MailboxAccessFixture.Token));
    }

    [Theory]
    [InlineData(MailboxAccessLevel.ReadOnly, MailboxAccessLevel.ReadOnly, true)]
    [InlineData(MailboxAccessLevel.ReadOnly, MailboxAccessLevel.Organize, false)]
    [InlineData(MailboxAccessLevel.ReadOnly, MailboxAccessLevel.Draft, false)]
    [InlineData(MailboxAccessLevel.ReadOnly, MailboxAccessLevel.Send, false)]
    [InlineData(MailboxAccessLevel.Organize, MailboxAccessLevel.ReadOnly, true)]
    [InlineData(MailboxAccessLevel.Organize, MailboxAccessLevel.Organize, true)]
    [InlineData(MailboxAccessLevel.Organize, MailboxAccessLevel.Draft, false)]
    [InlineData(MailboxAccessLevel.Draft, MailboxAccessLevel.Organize, true)]
    [InlineData(MailboxAccessLevel.Draft, MailboxAccessLevel.Draft, true)]
    [InlineData(MailboxAccessLevel.Draft, MailboxAccessLevel.Send, false)]
    [InlineData(MailboxAccessLevel.Send, MailboxAccessLevel.ReadOnly, true)]
    [InlineData(MailboxAccessLevel.Send, MailboxAccessLevel.Send, true)]
    public async Task A_higher_level_includes_every_lower_level(MailboxAccessLevel granted, MailboxAccessLevel required, bool allowed)
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello"));
        _fixture.Grant(granted, MailboxAccessFixture.Open(account.Id));

        MailboxAccessResult expected = allowed ? MailboxAccessResult.Allowed : MailboxAccessResult.Denied;
        Assert.Equal(expected, await CheckAsync(required, mail.Thread));
        Assert.Equal(expected, await _fixture.Policy.CheckAccountAsync(AiClientKind.Assistant, required, account.Id, MailboxAccessFixture.Token));
    }

    [Fact]
    public async Task A_thread_of_an_account_outside_the_grant_is_denied()
    {
        ImapAccount open = await _fixture.ImapAccountAsync("me@example.com");
        ImapAccount closed = await _fixture.ImapAccountAsync("other@example.net");
        StoredMessage allowed = await _fixture.DeliverAsync(open.Id, open.Inbox, new TestMail("Open"));
        StoredMessage hidden = await _fixture.DeliverAsync(closed.Id, closed.Inbox, new TestMail("Closed"));
        _fixture.Grant(MailboxAccessLevel.Send, MailboxAccessFixture.Open(open.Id));

        Assert.Equal(MailboxAccessResult.Allowed, await CheckAsync(MailboxAccessLevel.ReadOnly, allowed.Thread));
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, hidden.Thread));
        Assert.Equal(MailboxAccessResult.Denied, await _fixture.Policy.CheckAccountAsync(AiClientKind.Assistant, MailboxAccessLevel.ReadOnly, closed.Id, MailboxAccessFixture.Token));
    }

    [Fact]
    public async Task A_thread_in_an_excluded_folder_is_denied()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        FolderId privateFolder = await _fixture.CollectionAsync(account.Id, "Private");
        StoredMessage inbox = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Visible"));
        StoredMessage excluded = await _fixture.DeliverAsync(account.Id, privateFolder, new TestMail("Secret"));
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, privateFolder));

        Assert.Equal(MailboxAccessResult.Allowed, await CheckAsync(MailboxAccessLevel.ReadOnly, inbox.Thread));
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, excluded.Thread));
    }

    [Fact]
    public async Task A_thread_with_an_excluded_label_is_denied_in_an_account_that_uses_labels()
    {
        LabelAccount account = await _fixture.LabelAccountAsync();
        FolderId privateLabel = await _fixture.CollectionAsync(account.Id, "Private", kind: CollectionKind.Label);
        StoredMessage open = await _fixture.DeliverAsync(account.Id, account.AllMail, new TestMail("Visible"), [account.InboxLabel]);
        StoredMessage labelled = await _fixture.DeliverAsync(account.Id, account.AllMail, new TestMail("Secret"), [account.InboxLabel, privateLabel]);
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, privateLabel));

        Assert.Equal(MailboxAccessResult.Allowed, await CheckAsync(MailboxAccessLevel.ReadOnly, open.Thread));
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, labelled.Thread));
    }

    [Fact]
    public async Task An_excluded_label_on_a_message_in_the_trash_still_blocks_its_thread()
    {
        // 垃圾桶中的郵件帶的標籤不是成員關係，排除仍以郵件帶的標籤判斷
        LabelAccount account = await _fixture.LabelAccountAsync();
        FolderId privateLabel = await _fixture.CollectionAsync(account.Id, "Private", kind: CollectionKind.Label);
        StoredMessage trashed = await _fixture.DeliverAsync(account.Id, account.Trash, new TestMail("Secret"), [privateLabel]);
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, privateLabel));

        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, trashed.Thread));
    }

    [Fact]
    public async Task One_message_in_an_excluded_folder_blocks_the_whole_thread()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage first = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Plan") { MessageId = "<plan@example.com>" });
        StoredMessage reply = await _fixture.DeliverAsync(account.Id, account.Junk, new TestMail("Re: Plan") { InReplyTo = "<plan@example.com>", Minute = 5 });
        Assert.Equal(first.Thread, reply.Thread);
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, account.Junk));

        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, first.Thread));
    }

    [Fact]
    public async Task Another_copy_of_a_message_in_an_excluded_folder_blocks_the_thread()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Copied"));
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, account.Junk));
        Assert.Equal(MailboxAccessResult.Allowed, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));

        await _fixture.CopyAsync(mail.Id, account.Junk);

        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));
    }

    [Fact]
    public async Task A_missing_thread_and_an_unauthorized_thread_give_the_same_result()
    {
        ImapAccount open = await _fixture.ImapAccountAsync("me@example.com");
        ImapAccount closed = await _fixture.ImapAccountAsync("other@example.net");
        StoredMessage hidden = await _fixture.DeliverAsync(closed.Id, closed.Inbox, new TestMail("Closed"));
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(open.Id));

        MailboxAccessResult missing = await CheckAsync(MailboxAccessLevel.ReadOnly, new ThreadId(987654));
        MailboxAccessResult unauthorized = await CheckAsync(MailboxAccessLevel.ReadOnly, hidden.Thread);

        Assert.Equal(MailboxAccessResult.Denied, missing);
        Assert.Equal(missing, unauthorized);
        Assert.Equal(
            await _fixture.Policy.CheckAccountAsync(AiClientKind.Assistant, MailboxAccessLevel.ReadOnly, new AccountId(987), MailboxAccessFixture.Token),
            await _fixture.Policy.CheckAccountAsync(AiClientKind.Assistant, MailboxAccessLevel.ReadOnly, closed.Id, MailboxAccessFixture.Token));
    }

    [Fact]
    public async Task One_blocked_thread_denies_the_whole_batch()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage a = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("A"));
        StoredMessage b = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("B"));
        StoredMessage junk = await _fixture.DeliverAsync(account.Id, account.Junk, new TestMail("Junk"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id, account.Junk));

        Assert.Equal(MailboxAccessResult.Allowed, await CheckAsync(MailboxAccessLevel.Organize, a.Thread, b.Thread));
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.Organize, a.Thread, junk.Thread, b.Thread));
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.Organize, a.Thread, new ThreadId(987654)));
    }

    [Fact]
    public async Task An_empty_list_is_denied()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        _fixture.Grant(MailboxAccessLevel.Send, MailboxAccessFixture.Open(account.Id));

        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly));
    }

    [Fact]
    public async Task A_grant_change_takes_effect_on_the_next_check()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello"));

        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id));
        Assert.Equal(MailboxAccessResult.Allowed, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));

        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, account.Inbox));
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));

        _fixture.Grant(MailboxAccessLevel.ReadOnly);
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));
    }

    [Fact]
    public async Task Moving_a_message_into_or_out_of_an_excluded_folder_takes_effect_immediately()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        FolderId archive = await _fixture.CollectionAsync(account.Id, "Archive", CollectionRole.Archive);
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello"));
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, account.Junk));

        await _fixture.MoveConfirmedAsync(mail.Id, account.Inbox, account.Junk);
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));

        await _fixture.MoveConfirmedAsync(mail.Id, account.Junk, archive);
        Assert.Equal(MailboxAccessResult.Allowed, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));
    }

    [Fact]
    public async Task A_move_into_an_excluded_folder_that_the_server_has_not_confirmed_already_blocks_the_thread()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello"));
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, account.Trash));

        await _fixture.MovePendingAsync(account.Id, mail.Id, account.Inbox, account.Trash);

        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));
    }

    [Fact]
    public async Task A_move_out_of_an_excluded_folder_that_the_server_has_not_confirmed_still_blocks_the_thread()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Junk, new TestMail("Hello"));
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, account.Junk));

        await _fixture.MovePendingAsync(account.Id, mail.Id, account.Junk, account.Inbox);

        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));
    }

    [Fact]
    public async Task An_excluded_label_that_the_server_has_not_confirmed_already_blocks_the_thread()
    {
        LabelAccount account = await _fixture.LabelAccountAsync();
        FolderId privateLabel = await _fixture.CollectionAsync(account.Id, "Private", kind: CollectionKind.Label);
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.AllMail, new TestMail("Hello"), [account.InboxLabel]);
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, privateLabel));

        await _fixture.LabelPendingAsync(account.Id, mail.Id, account.AllMail, privateLabel);

        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));
    }

    [Fact]
    public async Task A_new_account_grant_excludes_the_junk_and_trash_folders_by_their_roles()
    {
        ImapAccount imap = await _fixture.ImapAccountAsync();
        LabelAccount labels = await _fixture.LabelAccountAsync();

        AccountGrant imapGrant = await _fixture.Policy.CreateAccountGrantAsync(imap.Id, MailboxAccessFixture.Token);
        AccountGrant labelGrant = await _fixture.Policy.CreateAccountGrantAsync(labels.Id, MailboxAccessFixture.Token);
        AccountGrant missing = await _fixture.Policy.CreateAccountGrantAsync(new AccountId(987), MailboxAccessFixture.Token);

        Assert.Equal(imap.Id, imapGrant.Account);
        Assert.Equal([imap.Junk, imap.Trash], imapGrant.ExcludedFolders.OrderBy(f => f.Value));
        Assert.Equal([labels.Spam, labels.Trash], labelGrant.ExcludedFolders.OrderBy(f => f.Value));
        Assert.Empty(missing.ExcludedFolders);
    }

    [Fact]
    public async Task The_default_new_account_grant_keeps_junk_out_of_reach()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage junk = await _fixture.DeliverAsync(account.Id, account.Junk, new TestMail("Spam"));
        StoredMessage inbox = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Mail"));

        _fixture.Policy.SetGrant(
            AiClientKind.Mcp,
            new MailboxGrant(MailboxAccessLevel.ReadOnly, [await _fixture.Policy.CreateAccountGrantAsync(account.Id, MailboxAccessFixture.Token)]));

        Assert.Equal(MailboxAccessResult.Denied, await _fixture.Policy.CheckThreadsAsync(AiClientKind.Mcp, MailboxAccessLevel.ReadOnly, [junk.Thread], MailboxAccessFixture.Token));
        Assert.Equal(MailboxAccessResult.Allowed, await _fixture.Policy.CheckThreadsAsync(AiClientKind.Mcp, MailboxAccessLevel.ReadOnly, [inbox.Thread], MailboxAccessFixture.Token));
    }

    [Fact]
    public async Task The_two_clients_have_independent_grants()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello"));
        _fixture.Grant(AiClientKind.Mcp, MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id));

        Assert.Equal(MailboxAccessResult.Allowed, await _fixture.Policy.CheckThreadsAsync(AiClientKind.Mcp, MailboxAccessLevel.Organize, [mail.Thread], MailboxAccessFixture.Token));
        Assert.Equal(MailboxAccessResult.Denied, await CheckAsync(MailboxAccessLevel.ReadOnly, mail.Thread));
        Assert.Equal(MailboxGrant.None, _fixture.Policy.GetGrant(AiClientKind.Assistant));
    }

    [Fact]
    public void A_saved_grant_is_read_back_by_another_policy_over_the_same_settings()
    {
        var grant = new MailboxGrant(MailboxAccessLevel.Draft, [new AccountGrant(new AccountId(3), [new FolderId(8), new FolderId(9)]), new AccountGrant(new AccountId(4), [])]);
        _fixture.Policy.SetGrant(AiClientKind.Assistant, grant);

        var other = new MailboxAccessPolicy(_fixture.Settings, _fixture.Storage, NullLogger<MailboxAccessPolicy>.Instance);
        MailboxGrant read = other.GetGrant(AiClientKind.Assistant);

        Assert.Equal(MailboxAccessLevel.Draft, read.Level);
        Assert.Equal([3L, 4L], read.Accounts.Select(a => a.Account.Value));
        Assert.Equal([8L, 9L], read.Accounts[0].ExcludedFolders.Select(f => f.Value));
        Assert.Empty(read.Accounts[1].ExcludedFolders);
        Assert.Equal(MailboxGrant.None, other.GetGrant(AiClientKind.Mcp));
    }

    [Theory]
    [InlineData("""{"assistant":{"level":"everything","accounts":[{"account":1,"excludedFolders":[]}]}}""")]
    [InlineData("""{"assistant":{"level":"send","accounts":[{"account":1,"excludedFolders":[]},{"account":1,"excludedFolders":[]}]}}""")]
    [InlineData("""{"assistant":{"level":"send","accounts":[{"account":-1,"excludedFolders":[]}]}}""")]
    [InlineData("""{"assistant":{"level":"send","accounts":[{"account":1}]}}""")]
    [InlineData("""{"assistant":{"level":"send","accounts":[{"account":1,"excludedFolders":[0]}]}}""")]
    [InlineData("""{"assistant":{"level":"send","accounts":[null]}}""")]
    [InlineData("""{"assistant":{"level":"send"}}""")]
    [InlineData("""{"assistant":{"accounts":[{"account":1,"excludedFolders":[]}]}}""")]
    [InlineData("""{"assistant":{"level":3,"accounts":[{"account":1,"excludedFolders":[]}]}}""")]
    [InlineData("""{"assistant":"send"}""")]
    public void A_stored_grant_that_cannot_be_trusted_opens_no_account(string section)
    {
        _fixture.Settings.Put(MailboxAccessPolicy.SectionName, section);

        Assert.Equal(MailboxGrant.None, _fixture.Policy.GetGrant(AiClientKind.Assistant));
    }

    [Fact]
    public void An_invalid_grant_is_rejected_and_not_saved()
    {
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(new AccountId(1)));

        Assert.Throws<ArgumentException>(() => _fixture.Policy.SetGrant(
            AiClientKind.Assistant,
            new MailboxGrant(MailboxAccessLevel.Send, [MailboxAccessFixture.Open(new AccountId(2)), MailboxAccessFixture.Open(new AccountId(2))])));
        Assert.Throws<ArgumentException>(() => _fixture.Policy.SetGrant(
            AiClientKind.Assistant,
            new MailboxGrant((MailboxAccessLevel)9, [MailboxAccessFixture.Open(new AccountId(2))])));
        Assert.Throws<ArgumentException>(() => _fixture.Policy.SetGrant(
            AiClientKind.Assistant,
            new MailboxGrant(MailboxAccessLevel.Send, [MailboxAccessFixture.Open(new AccountId(0))])));

        MailboxGrant kept = _fixture.Policy.GetGrant(AiClientKind.Assistant);
        Assert.Equal(MailboxAccessLevel.ReadOnly, kept.Level);
        Assert.Equal([1L], kept.Accounts.Select(a => a.Account.Value));
    }

    [Fact]
    public async Task A_removed_account_in_the_grant_opens_nothing()
    {
        _fixture.Grant(MailboxAccessLevel.Send, MailboxAccessFixture.Open(new AccountId(42)));

        Assert.Equal(MailboxAccessResult.Denied, await _fixture.Policy.CheckAccountAsync(AiClientKind.Assistant, MailboxAccessLevel.ReadOnly, new AccountId(42), MailboxAccessFixture.Token));
    }

    private Task<MailboxAccessResult> CheckAsync(MailboxAccessLevel required, params ThreadId[] threads) =>
        _fixture.Policy.CheckThreadsAsync(AiClientKind.Assistant, required, threads, MailboxAccessFixture.Token).AsTask();
}
