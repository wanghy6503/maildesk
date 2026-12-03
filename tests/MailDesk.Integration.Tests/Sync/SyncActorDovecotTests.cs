using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailKit;

namespace MailDesk.Integration.Tests.Sync;

/// <summary>
/// 同步執行者在真實的 IMAP 伺服器上：初次同步、其他用戶端造成的變化、能力退回的路徑、世代改變，以及中途停止後從檢查點繼續。
/// 每個測試最後以直接連到伺服器的比對工具確認資料庫與伺服器一致，並確認整個同步期間只送出讀取類的命令。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class SyncActorDovecotTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Initial_sync_of_several_folders_beyond_one_backfill_segment_matches_the_server()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.CreateFolderAsync("Clients/North", _cancellationToken);
            await seeder.AppendAsync("INBOX", 1600, firstSeed: 1, _cancellationToken);
            await seeder.AppendAsync("Archive", 40, firstSeed: 5000, _cancellationToken);
            await seeder.AppendAsync("Sent", [.. Enumerable.Range(6000, 5).Select(seed => new TestMessageBuilder(seed).WithFlags(MessageFlags.Seen | MessageFlags.Answered).Build())], _cancellationToken);
            await seeder.AppendAsync("Clients/North", [.. Enumerable.Range(7000, 3).Select(seed => new TestMessageBuilder(seed).WithFlags(MessageFlags.Flagged).Build())], _cancellationToken);
            IReadOnlyList<UniqueId> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages.Select(m => m.Uid).ToList();
            await seeder.AddFlagsAsync("INBOX", [.. inbox.Where((_, index) => index % 3 == 0)], MessageFlags.Seen, _cancellationToken);
        }

        harness.StartActor();
        AccountSyncStatus status = await harness.WaitForSyncedAsync();

        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
        Assert.Empty(status.FailingFolders);
        Assert.Null(status.Error);

        // 進度：資料夾、目前的步驟、已處理數與估計總數
        Assert.Contains(harness.Statuses, s => s.Activity is { Kind: SyncActivityKind.ListingFolders });
        Assert.Contains(harness.Statuses, s => s.Activity is { Kind: SyncActivityKind.SyncingFolder, Step: SyncStepPurpose.Backfill, Processed: > 0, EstimatedTotal: > 0 });

        // 回補都已完成：每個資料夾的已同步範圍從 UID 1 開始，各自的資料夾都有檢查點
        List<(string Path, long Min)> checkpoints = await harness.QueryAsync<(string, long)>(
            "SELECT f.path, s.synced_min_uid FROM folder_sync s JOIN folder f ON f.id = s.folder_id ORDER BY f.path");
        Assert.Superset(new HashSet<string> { "Archive", "Clients/North", "Drafts", "INBOX", "Junk", "Sent", "Trash" }, checkpoints.Select(c => c.Path).ToHashSet());
        Assert.All(checkpoints, checkpoint => Assert.Equal(1, checkpoint.Min));
        Assert.Equal(1648, (await harness.QueryAsync<long>("SELECT count(*) FROM message WHERE orphaned_at IS NULL")).Single());

        // 收件者歷史由交易參與者在同一個交易中計算
        Assert.NotEmpty(await harness.QueryAsync<string>("SELECT address FROM recipient"));
    }

    [Fact]
    public async Task New_mail_flag_changes_deletions_and_moves_by_another_client_are_reflected_and_moved_mail_keeps_its_identifier()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(20, firstSeed: 1), _cancellationToken);
        await harness.Account.SeedAsync("Archive", TestMessageBuilder.CreateMany(5, firstSeed: 100), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        long movedId = (await harness.MessageIdOfAsync("seed-3@example.com"))!.Value;
        long secondMovedId = (await harness.MessageIdOfAsync("seed-4@example.com"))!.Value;

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            UniqueId Uid(string messageId) => inbox.Single(m => m.MessageId == messageId).Uid;
            await seeder.AppendAsync("INBOX", 3, firstSeed: 200, _cancellationToken);
            await seeder.AddFlagsAsync("INBOX", [Uid("seed-1@example.com"), Uid("seed-10@example.com")], MessageFlags.Seen | MessageFlags.Flagged, _cancellationToken);
            await seeder.ExpungeAsync("INBOX", [Uid("seed-5@example.com"), Uid("seed-6@example.com")], _cancellationToken);
            await seeder.MoveAsync("INBOX", [Uid("seed-3@example.com"), Uid("seed-4@example.com")], "Archive", _cancellationToken);
        }

        await harness.SyncNowAsync();

        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();

        // 搬移的郵件在目的資料夾被看到：識別碼不變，不是孤兒
        Assert.Equal(movedId, await harness.MessageIdOfAsync("seed-3@example.com"));
        Assert.Equal(secondMovedId, await harness.MessageIdOfAsync("seed-4@example.com"));
        FolderId archive = await harness.FolderAsync("Archive");
        Assert.Equal(
            [archive.Value, archive.Value],
            await harness.QueryAsync<long>("SELECT p.folder_id FROM placement p WHERE p.message_id IN @Ids", new { Ids = new[] { movedId, secondMovedId } }));
        Assert.Equal(2, (await harness.QueryAsync<long>("SELECT count(*) FROM message WHERE orphaned_at IS NOT NULL")).Single());
        Assert.Equal(
            ["seed-5@example.com", "seed-6@example.com"],
            await harness.QueryAsync<string>("SELECT header_message_id FROM message WHERE orphaned_at IS NOT NULL ORDER BY header_message_id"));
    }

    [Theory]
    [InlineData("QRESYNC")]
    [InlineData("QRESYNC", "CONDSTORE")]
    public async Task With_qresync_or_also_condstore_hidden_new_mail_deletions_and_flag_changes_are_still_captured(params string[] hidden)
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock, hideCapabilities: hidden);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(30, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            await seeder.AppendAsync("INBOX", 2, firstSeed: 300, _cancellationToken);
            await seeder.AddFlagsAsync("INBOX", [inbox[0].Uid, inbox[29].Uid], MessageFlags.Flagged | MessageFlags.Seen, _cancellationToken);
            await seeder.RemoveFlagsAsync("INBOX", [inbox[0].Uid], MessageFlags.Seen, _cancellationToken);
            await seeder.ExpungeAsync("INBOX", [inbox[10].Uid, inbox[20].Uid], _cancellationToken);
        }

        // 兩者皆無時旗標的變更由淺掃取得，淺掃的間隔是 2 分鐘
        clock.Advance(TimeSpan.FromMinutes(3));
        await harness.SyncNowAsync();

        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
        IReadOnlyList<string> commands = harness.Proxy.Transcript.ClientCommands();
        Assert.DoesNotContain(commands, command => command.Contains("VANISHED", StringComparison.Ordinal));
        if (hidden.Contains("CONDSTORE"))
        {
            Assert.DoesNotContain(commands, command => command.Contains("CHANGEDSINCE", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(commands, command => command.Contains("CHANGEDSINCE", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Recreating_a_folder_removes_the_old_generation_and_messages_return_with_the_same_identifier_and_downloaded_content()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("Archive", TestMessageBuilder.CreateMany(10, firstSeed: 1), _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        FolderId archive = await harness.FolderAsync("Archive");
        uint oldValidity = (uint)(await harness.QueryAsync<long>("SELECT uid_validity FROM folder_sync WHERE folder_id = @Id", new { Id = archive.Value })).Single();
        Dictionary<string, long> before = (await harness.QueryAsync<(string, long)>("SELECT header_message_id, id FROM message")).ToDictionary(r => r.Item1, r => r.Item2);

        // 模擬內文已經下載：一封郵件的內文部分有內容檔案
        long downloaded = before["seed-4@example.com"];
        string section = (await harness.QueryAsync<string>("SELECT section FROM message_part WHERE message_id = @Id AND role = 'body'", new { Id = downloaded })).First();
        StoredContent content = await harness.Content.WriteAsync("downloaded body"u8.ToArray(), _cancellationToken);
        await harness.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => harness.Store.WritePartContent(transaction, new MessageId(downloaded), section, content.Hash.Value, content.Length),
            _cancellationToken);

        UidValidityChange change;
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            change = await seeder.ForceUidValidityChangeAsync("Archive", _cancellationToken);
        }

        Assert.NotEqual(change.OldUidValidity, change.NewUidValidity);
        Assert.Equal(oldValidity, change.OldUidValidity);
        await harness.SyncNowAsync();

        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
        Assert.Equal(change.NewUidValidity, (uint)(await harness.QueryAsync<long>("SELECT uid_validity FROM folder_sync WHERE folder_id = @Id", new { Id = archive.Value })).Single());
        Assert.Empty(await harness.QueryAsync<long>("SELECT id FROM placement WHERE uid_validity = @Old", new { Old = (long)oldValidity }));
        Dictionary<string, long> after = (await harness.QueryAsync<(string, long)>("SELECT header_message_id, id FROM message")).ToDictionary(r => r.Item1, r => r.Item2);
        Assert.Equal(before, after);
        Assert.Equal(content.Hash.Value, (await harness.QueryAsync<string>("SELECT content_hash FROM message_part WHERE message_id = @Id AND section = @Section", new { Id = downloaded, Section = section })).Single());
        Assert.Empty(await harness.QueryAsync<long>("SELECT id FROM message WHERE orphaned_at IS NOT NULL"));
    }

    [Fact]
    public async Task Stopping_between_steps_and_restarting_continues_from_the_checkpoint_and_counts_recipients_once()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2500, firstSeed: 1), _cancellationToken);
        await account.SeedAsync("Archive", TestMessageBuilder.CreateMany(300, firstSeed: 10_000), _cancellationToken);

        List<(string, string?, long, long, long)> interrupted;
        await using (SyncHarness harness = await SyncHarness.CreateAsync(fixture, account: account))
        {
            harness.StartActor();
            await harness.WaitUntilAsync(
                async () => (await harness.QueryAsync<long>("SELECT count(*) FROM placement")).Single() >= 300,
                "part of the initial sync");
            await harness.StopActorAsync();
            long written = (await harness.QueryAsync<long>("SELECT count(*) FROM placement")).Single();
            Assert.True(written < 2800, $"The first run should stop before the whole sync; it wrote {written} copies.");

            // 重新啟動：記憶體中的狀態重新開始，從資料庫的檢查點繼續
            harness.StartActor();
            await harness.WaitForAsync(
                status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt is not null,
                "the restarted sync");
            await harness.AssertConsistentAsync();
            harness.AssertOnlyReadCommands();
            interrupted = await RecipientsAsync(harness);
        }

        // 不中斷地同步同一個信箱，收件者歷史必須完全相同：重新處理的郵件沒有重複計算
        await using (SyncHarness clean = await SyncHarness.CreateAsync(fixture, account: account))
        {
            clean.StartActor();
            await clean.WaitForSyncedAsync();
            Assert.Equal(await RecipientsAsync(clean), interrupted);
        }
    }

    private static Task<List<(string, string?, long, long, long)>> RecipientsAsync(SyncHarness harness) =>
        harness.QueryAsync<(string, string?, long, long, long)>(
            "SELECT address, display_name, sent_count, received_count, last_seen_at FROM recipient ORDER BY address");
}
