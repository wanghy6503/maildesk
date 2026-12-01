using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>旗標與關鍵字：加入、移除、取代，靜默與非靜默的差別，以及 UNCHANGEDSINCE 條件式儲存遇到競爭時的結果。</summary>
public sealed class ImapFlagTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Add_remove_and_set_flags_and_keywords_are_stored_on_the_server()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 1, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        UniqueId uid = uids[0];

        await client.Inbox.AddFlagsAsync(uid, MessageFlags.Seen | MessageFlags.Flagged, new HashSet<string>(["$Project"]), true, _cancellationToken);
        await client.Inbox.RemoveFlagsAsync(uid, MessageFlags.Flagged, true, _cancellationToken);
        (MessageFlags Flags, string[] Keywords) afterRemove = await ReadAsync(client, uid);
        await client.Inbox.SetFlagsAsync(uid, MessageFlags.Answered, new HashSet<string>(["$Forwarded"]), true, _cancellationToken);
        (MessageFlags Flags, string[] Keywords) afterSet = await ReadAsync(client, uid);

        Assert.Equal(MessageFlags.Seen, afterRemove.Flags);
        Assert.Equal(["$Project"], afterRemove.Keywords);
        Assert.Equal(MessageFlags.Answered, afterSet.Flags);
        Assert.Equal(["$Forwarded"], afterSet.Keywords);
        Assert.Equal(
            [
                $"UID STORE {uid} +FLAGS.SILENT (\\Flagged \\Seen $Project)",
                $"UID STORE {uid} -FLAGS.SILENT (\\Flagged)",
                $"UID STORE {uid} FLAGS.SILENT (\\Answered $Forwarded)",
            ],
            proxy.Transcript.ClientCommands().Where(c => c.StartsWith("UID STORE", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Non_silent_store_reports_the_new_flags_through_the_event_and_silent_store_only_the_modseq()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 2, _cancellationToken);
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        var flags = new List<string>();
        var modSeqs = new List<UniqueId?>();
        client.Inbox.MessageFlagsChanged += (_, e) => flags.Add($"{e.UniqueId} {e.Flags}");
        client.Inbox.ModSeqChanged += (_, e) => modSeqs.Add(e.UniqueId);

        await client.Inbox.AddFlagsAsync(uids[0], MessageFlags.Seen, false, _cancellationToken);
        await client.Inbox.AddFlagsAsync(uids[1], MessageFlags.Seen, true, _cancellationToken);

        // Dovecot 對 .SILENT 仍回傳帶 UID 與 MODSEQ 的 FETCH，所以靜默儲存也能取得新的 mod-sequence
        Assert.Equal([$"{uids[0]} Seen, Recent"], flags);
        Assert.Equal([uids[0], uids[1]], modSeqs);
    }

    [Fact]
    public async Task Conditional_store_skips_messages_modified_by_another_client_and_returns_their_uids()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);

        // 先讓 Dovecot 啟用這個信箱的 mod-sequence，否則第一次開啟時 MailKit 認為資料夾不支援 UNCHANGEDSINCE
        await account.StateAsync("INBOX", _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        IList<IMessageSummary> known = await client.Inbox.FetchAsync([.. uids], MessageSummaryItems.UniqueId | MessageSummaryItems.ModSeq, _cancellationToken);
        ulong unchangedSince = known.Max(s => s.ModSeq!.Value);

        // 另一個用戶端在這之間改了第二封
        await using (ImapSeeder other = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await other.AddFlagsAsync("INBOX", [uids[1]], MessageFlags.Flagged, _cancellationToken);
        }

        IList<UniqueId> notUpdated = await client.Inbox.AddFlagsAsync([.. uids], unchangedSince, MessageFlags.Seen, true, _cancellationToken);

        Assert.Equal([uids[1]], notUpdated);
        Assert.Contains($"UID STORE 1:3 (UNCHANGEDSINCE {unchangedSince}) +FLAGS.SILENT (\\Seen)", proxy.Transcript.ClientCommands());
        Assert.Contains(proxy.Transcript.Entries, e => e.Text.Contains("[MODIFIED 2]", StringComparison.Ordinal));
        FolderState server = await account.StateAsync("INBOX", _cancellationToken);
        Assert.Equal(
            [MessageFlags.Seen, MessageFlags.Flagged, MessageFlags.Seen],
            server.Messages.Select(m => m.Flags));
    }

    [Fact]
    public async Task Store_request_completion_callback_receives_the_updated_and_the_skipped_uids()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 2, _cancellationToken);
        await account.StateAsync("INBOX", _cancellationToken);
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        IList<IMessageSummary> known = await client.Inbox.FetchAsync([.. uids], MessageSummaryItems.UniqueId | MessageSummaryItems.ModSeq, _cancellationToken);
        await using (ImapSeeder other = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await other.AddFlagsAsync("INBOX", [uids[0]], MessageFlags.Flagged, _cancellationToken);
        }

        var request = new RecordingStoreRequest(MessageFlags.Seen) { Silent = true, UnchangedSince = known.Max(s => s.ModSeq!.Value) };
        IList<UniqueId> notUpdated = await client.Inbox.StoreAsync([.. uids], request, _cancellationToken);

        Assert.Equal([uids[0]], notUpdated);
        Assert.Equal([$"started {uids[0]},{uids[1]}", $"completed {uids[0]},{uids[1]} unmodified {uids[0]}"], request.Log);
    }

    private async Task<(MessageFlags Flags, string[] Keywords)> ReadAsync(ImapClient client, UniqueId uid)
    {
        IMessageSummary summary = (await client.Inbox.FetchAsync([uid], MessageSummaryItems.Flags, _cancellationToken)).Single();
        return ((summary.Flags ?? MessageFlags.None) & ~MessageFlags.Recent, [.. summary.Keywords]);
    }

    private sealed class RecordingStoreRequest(MessageFlags flags) : StoreFlagsRequest(StoreAction.Add, flags)
    {
        public List<string> Log { get; } = [];

        public override void OnStarted(IMailFolder folder, IList<UniqueId> uids) => Log.Add($"started {string.Join(',', uids)}");

        public override void OnCompleted(IMailFolder folder, IList<UniqueId> uids, IList<UniqueId> unmodified) =>
            Log.Add($"completed {string.Join(',', uids)} unmodified {string.Join(',', unmodified)}");
    }
}
