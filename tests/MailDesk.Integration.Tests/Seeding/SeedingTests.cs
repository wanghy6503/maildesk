using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace MailDesk.Integration.Tests.Seeding;

public sealed class SeedingTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Bulk_append_returns_one_uid_per_message_in_order()
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(fixture.CreateAccount(), _cancellationToken);

        IReadOnlyList<UniqueId> uids = await seeder.AppendAsync("INBOX", 250, 1, _cancellationToken);

        Assert.Equal(Enumerable.Range(1, 250).Select(i => (uint)i), uids.Select(u => u.Id));
        FolderState state = await seeder.GetFolderStateAsync("INBOX", _cancellationToken);
        Assert.Equal(uids, state.Messages.Select(m => m.Uid));
        Assert.Equal(Enumerable.Range(1, 250).Select(seed => $"seed-{seed}@example.com"), state.Messages.Select(m => m.MessageId));
        Assert.Equal(251u, state.UidNext);
    }

    [Fact]
    public async Task Forcing_a_uidvalidity_change_changes_it_and_keeps_the_messages_and_flags()
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(fixture.CreateAccount(), _cancellationToken);
        await seeder.CreateFolderAsync("Projects", _cancellationToken);
        TestMessage[] messages =
        [
            new TestMessageBuilder(1).WithFlags(MessageFlags.Seen).Build(),
            new TestMessageBuilder(2).WithFlags(MessageFlags.Flagged).Build(),
            new TestMessageBuilder(3).Build(),
        ];
        await seeder.AppendAsync("Projects", messages, _cancellationToken);
        FolderState before = await seeder.GetFolderStateAsync("Projects", _cancellationToken);

        UidValidityChange change = await seeder.ForceUidValidityChangeAsync("Projects", _cancellationToken);

        FolderState after = await seeder.GetFolderStateAsync("Projects", _cancellationToken);
        Assert.Equal(before.UidValidity, change.OldUidValidity);
        Assert.NotEqual(change.OldUidValidity, change.NewUidValidity);
        Assert.Equal(change.NewUidValidity, after.UidValidity);
        Assert.Equal(change.NewUids, after.Messages.Select(m => m.Uid));
        Assert.Equal(
            before.Messages.Select(m => (m.MessageId, m.Flags)),
            after.Messages.Select(m => (m.MessageId, m.Flags)));
        await Assert.ThrowsAsync<NotSupportedException>(() => seeder.ForceUidValidityChangeAsync("INBOX", _cancellationToken));
    }

    [Fact]
    public async Task Folder_helpers_create_rename_and_delete_nested_folders()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);

        await seeder.CreateFolderAsync("Clients/North", _cancellationToken);
        Assert.Contains("Clients/North", await ListFoldersAsync(account));

        await seeder.RenameFolderAsync("Clients/North", "Clients/South", _cancellationToken);
        IReadOnlyList<string> renamed = await ListFoldersAsync(account);
        Assert.Contains("Clients/South", renamed);
        Assert.DoesNotContain("Clients/North", renamed);

        await seeder.DeleteFolderAsync("Clients/South", _cancellationToken);
        Assert.DoesNotContain("Clients/South", await ListFoldersAsync(account));
    }

    [Fact]
    public async Task Flag_move_and_expunge_helpers_change_the_server_state()
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(fixture.CreateAccount(), _cancellationToken);
        IReadOnlyList<UniqueId> uids = await seeder.AppendAsync("INBOX", 3, 1, _cancellationToken);

        await seeder.AddFlagsAsync("INBOX", [uids[0]], MessageFlags.Seen | MessageFlags.Flagged, _cancellationToken);
        await seeder.RemoveFlagsAsync("INBOX", [uids[0]], MessageFlags.Flagged, _cancellationToken);
        IReadOnlyList<UniqueId> moved = await seeder.MoveAsync("INBOX", [uids[1]], "Archive", _cancellationToken);
        await seeder.ExpungeAsync("INBOX", [uids[2]], _cancellationToken);

        ServerMessage remaining = Assert.Single((await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages);
        Assert.Equal(uids[0], remaining.Uid);
        Assert.Equal(MessageFlags.Seen, remaining.Flags);
        ServerMessage archived = Assert.Single((await seeder.GetFolderStateAsync("Archive", _cancellationToken)).Messages);
        Assert.Equal(moved[0], archived.Uid);
        Assert.Equal("seed-2@example.com", archived.MessageId);
    }

    [Fact]
    public void Message_builder_is_deterministic_for_a_seed()
    {
        static TestMessage Build(int seed) => new TestMessageBuilder(seed)
            .InTraditionalChinese()
            .WithHtmlBody("<p>內容</p>")
            .WithAttachment("data.bin", 1000)
            .Build();

        Assert.Equal(MimeBytes.Of(Build(5).Message), MimeBytes.Of(Build(5).Message));
        Assert.NotEqual(MimeBytes.Of(Build(5).Message), MimeBytes.Of(Build(6).Message));
    }

    [Fact]
    public void Message_builder_produces_the_requested_headers_bodies_and_attachment()
    {
        DateTimeOffset date = new(2026, 3, 2, 14, 30, 0, TimeSpan.FromHours(8));
        TestMessage built = new TestMessageBuilder(8)
            .WithSubject("專案進度回覆")
            .WithFrom("王小明", "xiaoming.wang@example.com")
            .WithTo("李小華", "xiaohua.li@example.org")
            .WithDate(date)
            .WithFlags(MessageFlags.Seen | MessageFlags.Answered)
            .WithTextBody("純文字內容")
            .WithHtmlBody("<p>HTML 內容</p>")
            .WithAttachment("報告.bin", 3000)
            .WithMessageId("reply-8@example.com")
            .WithInReplyTo("original-7@example.com")
            .WithReferences("root-1@example.com", "original-7@example.com")
            .Build();

        MimeMessage message = MimeMessage.Load(new MemoryStream(MimeBytes.Of(built.Message)), TestContext.Current.CancellationToken);
        Assert.Equal("專案進度回覆", message.Subject);
        Assert.Equal("xiaoming.wang@example.com", message.From.Mailboxes.Single().Address);
        Assert.Equal("xiaohua.li@example.org", message.To.Mailboxes.Single().Address);
        Assert.Equal(date, message.Date);
        Assert.Equal(date, built.InternalDate);
        Assert.Equal(MessageFlags.Seen | MessageFlags.Answered, built.Flags);
        Assert.Equal("純文字內容", message.TextBody);
        Assert.Equal("<p>HTML 內容</p>", message.HtmlBody);
        MimePart attachment = Assert.IsType<MimePart>(Assert.Single(message.Attachments));
        Assert.Equal("報告.bin", attachment.FileName);
        using var content = new MemoryStream();
        attachment.Content!.DecodeTo(content, TestContext.Current.CancellationToken);
        Assert.Equal(3000, content.Length);
        Assert.Equal("reply-8@example.com", message.MessageId);
        Assert.Equal("original-7@example.com", message.InReplyTo);
        Assert.Equal(["root-1@example.com", "original-7@example.com"], message.References);
    }

    [Fact]
    public async Task Traditional_chinese_message_round_trips_through_the_server()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(9).InTraditionalChinese().Build();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", [message], _cancellationToken);
        }

        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        MimeMessage fetched = await client.Inbox.GetMessageAsync(0, _cancellationToken);

        Assert.Contains(message.Message.Subject!, c => c is >= '一' and <= '鿿');
        Assert.Equal(message.Message.Subject, fetched.Subject);
        Assert.Equal(message.Message.From.Mailboxes.Single().Name, fetched.From.Mailboxes.Single().Name);
        Assert.Equal(message.Message.TextBody, fetched.TextBody);
    }

    private async Task<IReadOnlyList<string>> ListFoldersAsync(ImapTestAccount account)
    {
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        IList<IMailFolder> folders = await client.GetFoldersAsync(client.PersonalNamespaces[0], cancellationToken: _cancellationToken);
        return [.. folders.Select(f => f.FullName)];
    }
}
