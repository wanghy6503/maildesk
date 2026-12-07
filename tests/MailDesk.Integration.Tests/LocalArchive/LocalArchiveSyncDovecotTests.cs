using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Maintenance;
using MailDesk.Integration.Tests.Mime;
using MailDesk.ProtocolTesting.Imap;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.LocalArchive;

/// <summary>
/// 本機封存與有伺服器的帳號在同一個設定檔：伺服器上的刪除與搬移、多次完整同步與快取回收之後，
/// 本機封存的郵件、識別、旗標、原始內容與位置都不變，內容檔案仍在，本機副本沒有 UID；伺服器上沒有多出任何郵件，也沒有送出 APPEND。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class LocalArchiveSyncDovecotTests(DovecotFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Syncs_with_server_deletes_and_moves_and_cache_eviction_leave_the_archive_untouched()
    {
        await using LocalArchiveHarness harness = await LocalArchiveHarness.CreateAsync(fixture);
        IReadOnlyList<UniqueId> inbox;
        byte[] shared;
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Sync.Account, Token))
        {
            inbox = await seeder.AppendAsync("INBOX", 3, firstSeed: 1, Token);
            await seeder.AppendAsync("Archive", 1, firstSeed: 10, Token);
        }

        shared = (await harness.ServerAsync())[0].Bytes;

        // 第三封與收件匣的第一封是同一份原始內容（同一個內容檔案），讓快取回收那一封時本機封存的檔案必須留下
        IReadOnlyList<MessageId> archived = await harness.ImportAsync(
            ArchiveUploadDovecotTests.Eml("kept-1@example.com", "Kept one", new DateTimeOffset(2025, 1, 2, 8, 0, 0, TimeSpan.Zero)),
            ArchiveUploadDovecotTests.Eml("kept-2@example.com", "Kept two", new DateTimeOffset(2025, 1, 3, 8, 0, 0, TimeSpan.Zero)),
            shared);
        await harness.Sync.WriteAsync(t => harness.Sync.Store.SetArchiveFlag(t, archived[0], PlacementFlagSet.Flagged, true));
        await harness.StartAndSyncAsync();
        await SimulateDownloadedRawAsync(harness, shared);
        string before = await ArchiveUploadDovecotTests.ArchiveStateAsync(harness);
        string[] hashes = [.. await ArchiveHashesAsync(harness)];

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Sync.Account, Token))
        {
            await seeder.ExpungeAsync("INBOX", [inbox[1]], Token);
            await seeder.MoveAsync("INBOX", [inbox[2]], "Archive", Token);
            await seeder.AppendAsync("INBOX", 1, firstSeed: 20, Token);
        }

        for (int round = 0; round < 3; round++)
        {
            await harness.SyncNowAsync();
        }

        Assert.Equal(before, await ArchiveUploadDovecotTests.ArchiveStateAsync(harness));
        await harness.Sync.AssertConsistentAsync();

        // 快取回收：一切都已經超過回收的期限；有伺服器的郵件的內容被回收，本機封存的不受影響
        await harness.StopActorAsync();
        harness.Clock.Advance(TimeSpan.FromDays(200));
        var maintenance = new StorageMaintenance(
            harness.Sync.Writer,
            harness.Sync.Reader,
            harness.Sync.Store,
            harness.Sync.Operations,
            harness.Sync.Content,
            [new MessagePartContentSource(), new RawMessageContentSource(), new LocalArchiveContentSource()],
            harness.Clock,
            NullLogger<StorageMaintenance>.Instance);
        CollectionResult collected = await maintenance.CollectAsync(Token);
        await maintenance.CleanUpContentAsync(Token);

        Assert.True(collected.EvictedMessages >= 1, $"Evicted {collected.EvictedMessages} message(s).");
        Assert.Empty(await harness.Sync.QueryAsync<string>(
            "SELECT raw_content_hash FROM message WHERE account_id = @Account AND raw_content_hash IS NOT NULL", new { Account = harness.AccountId.Value }));
        Assert.Equal(before, await ArchiveUploadDovecotTests.ArchiveStateAsync(harness));
        Assert.All(hashes, hash => Assert.True(harness.Sync.Content.TryOpenRead(ContentHash.Parse(hash), out Stream? stream) && Close(stream), $"Content file {hash} is gone."));

        await harness.StartAndSyncAsync();
        await harness.SyncNowAsync();

        Assert.Equal(before, await ArchiveUploadDovecotTests.ArchiveStateAsync(harness));
        Assert.Equal(4, await harness.ServerMessageCountAsync());
        Assert.Equal(0, harness.Appends());
        Assert.Empty(await harness.Sync.QueryAsync<long>("SELECT id FROM operation"));
        await harness.Sync.AssertConsistentAsync();
    }

    /// <summary>
    /// 收件匣中與 <paramref name="raw"/> 相同的那一封就像已經下載了完整原始內容：它和本機封存的郵件參照同一個內容檔案。
    /// </summary>
    private static async Task SimulateDownloadedRawAsync(LocalArchiveHarness harness, byte[] raw)
    {
        StoredContent stored = await harness.Sync.Content.WriteAsync(raw, Token);
        string? header;
        using (var stream = new MemoryStream(raw))
        using (MimeKit.MimeMessage parsed = MimeKit.MimeMessage.Load(stream, Token))
        {
            header = parsed.MessageId;
        }

        long message = await harness.Sync.MessageIdOfAsync(header ?? throw new InvalidOperationException("The message has no Message-ID.")) ?? throw new InvalidOperationException("The server message was not synced.");
        await harness.Sync.WriteAsync(t => t.Connection.Execute(
            "UPDATE message SET raw_content_hash = @hash, raw_fetched_at = @now, download_state = 2 WHERE id = @id",
            new { hash = stored.Hash.Value, now = harness.Clock.GetUtcNow().ToUnixTimeMilliseconds(), id = message },
            t.Transaction));
    }

    private static Task<List<string>> ArchiveHashesAsync(LocalArchiveHarness harness) =>
        harness.Sync.QueryAsync<string>(
            """
            SELECT m.raw_content_hash FROM message m JOIN account a ON a.id = m.account_id WHERE a.kind = 'local_archive'
            UNION SELECT p.content_hash FROM message_part p JOIN message m ON m.id = p.message_id JOIN account a ON a.id = m.account_id
            WHERE a.kind = 'local_archive' AND p.content_hash IS NOT NULL
            """);

    private static bool Close(Stream? stream)
    {
        stream?.Dispose();
        return true;
    }
}
