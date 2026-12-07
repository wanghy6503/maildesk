using MailDesk.Core.Accounts;
using MailDesk.Core.Backup;
using MailDesk.Core.Operations;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Signatures;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Operations;
using MailDesk.ProtocolTesting.Messages;
using MailKit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Restore;

/// <summary>
/// 同一份備份以產品的備份與還原服務還原兩次（兩個新的設定檔資料夾）：原來的設定檔在備份時留有待執行的郵件操作（旗標與搬移）、
/// 待上傳的草稿、待送出與排程中的寄送，以及啟用中的規則與 MCP 伺服器的設定。兩個還原的設定檔同時啟動同步、寄送與規則，
/// 經過兩輪同步的時間並各自重新啟動一次之後，IMAP 伺服器沒有收到任何命令、郵件與旗標沒有變化，SMTP 收到 0 封；
/// 兩份還原的資料庫中寄送都是需要處理（還原）、郵件操作仍在等待。設定檔原樣還原（MCP 的權杖參照保留），機密不在還原的資料夾中。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class RestoreTwiceDovecotTests(DovecotFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Restoring_the_same_backup_twice_changes_nothing_on_the_server_and_sends_nothing()
    {
        await using RestoreHarness original = await RestoreHarness.CreateAsync(fixture);
        await original.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), Token);
        await original.Rules.CreateAsync(original.AccountId, RestoreRules.ArchiveEverything, Token);
        original.Sync.StartActor();
        await original.Sync.WaitForSyncedAsync();
        await original.Sync.StopActorAsync();
        long flag = await original.Sync.SetFlagAsync("INBOX", MailFlagKind.Seen, true, "seed-1@example.com");
        long move = await original.Sync.MoveAsync("INBOX", "Archive", "seed-2@example.com");
        await original.CreateDraftAsync("Unfinished draft");
        (SubmissionId queued, _) = await original.FreezeAsync("Queued before the backup");
        (SubmissionId scheduled, _) = await original.FreezeAsync("Scheduled before the backup", original.Clock.GetUtcNow().AddMinutes(30));

        // 設定檔中啟用 MCP 伺服器並參照機密儲存中的權杖；機密本身只在原來的設定檔
        ProfileLayout profile = ProfileLayout.Resolve(original.Sync.Root);
        string settings = """{"mcpServer":{"enabled":true,"port":0,"tokenSecret":""" + "\"" + SecretId.New().Value + "\"}}";
        await File.WriteAllTextAsync(profile.SettingsFile, settings, Token);
        Directory.CreateDirectory(profile.SecretsDirectory);
        await File.WriteAllTextAsync(Path.Combine(profile.SecretsDirectory, "token.bin"), "not a real secret", Token);

        string scratch = Path.Combine(Path.GetTempPath(), "maildesk-restore-twice", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        RestoreHarness? first = null;
        RestoreHarness? second = null;
        try
        {
            string backupFile = Path.Combine(scratch, "profile.mdbackup");
            await Backup(profile, original).CreateAsync(BackupScope.UserData, backupFile, cancellationToken: Token);

            IReadOnlyList<(string?, MessageFlags)> inbox = await original.ServerFolderAsync("INBOX");
            int commandsBefore = original.Commands().Count;

            var restore = new RestoreService(profile, original.Sync.Reader, localArchive: null, original.Clock, NullLoggerFactory.Instance);
            RestoredProfile firstFolder = await restore.RestoreToNewFolderAsync(backupFile, Path.Combine(scratch, "first"), cancellationToken: Token);
            RestoredProfile secondFolder = await restore.RestoreToNewFolderAsync(backupFile, Path.Combine(scratch, "second"), cancellationToken: Token);

            foreach (RestoredProfile restored in (RestoredProfile[])[firstFolder, secondFolder])
            {
                ProfileLayout layout = ProfileLayout.Resolve(restored.ProfileDirectory);
                Assert.Equal(settings, await File.ReadAllTextAsync(layout.SettingsFile, Token));
                Assert.False(Directory.Exists(layout.SecretsDirectory), "Secrets must never be restored.");
            }

            first = await RestoreHarness.OpenRestoredAsync(fixture, firstFolder.ProfileDirectory, original.Account);
            second = await RestoreHarness.OpenRestoredAsync(fixture, secondFolder.ProfileDirectory, original.Account);
            RestoreHarness[] copies = [first, second];

            // 兩個還原的設定檔同時啟動，經過兩輪同步的時間，各自重新啟動一次再經過兩輪
            foreach (RestoreHarness copy in copies)
            {
                await copy.StartRestoredAsync();
            }

            foreach (RestoreHarness copy in copies)
            {
                await copy.PassTwoSyncRoundsAsync();
                Assert.Equal(AccountSyncState.RestoreHeld, copy.SupervisedStatus?.State);
                await copy.StopRestoredAsync();
                await copy.StartRestoredAsync();
                Assert.True(copy.Hold!.IsHeld);
            }

            foreach (RestoreHarness copy in copies)
            {
                await copy.PassTwoSyncRoundsAsync();
                Assert.Equal(AccountSyncState.RestoreHeld, copy.SupervisedStatus?.State);
            }

            await Task.Delay(500, Token);

            Assert.Equal(commandsBefore, original.Commands().Count);
            Assert.Equal(inbox, await original.ServerFolderAsync("INBOX"));
            Assert.Empty(await original.ServerFolderAsync("Archive"));
            Assert.Empty(await original.ServerFolderAsync("Drafts"));
            Assert.Empty(original.Smtp.Messages);
            foreach (RestoreHarness copy in copies)
            {
                Assert.Empty(copy.Smtp.Messages);
                Assert.Empty(copy.Commands());
                Assert.Equal(("attention", "restored"), await copy.SubmissionStateAsync(queued));
                Assert.Equal(("attention", "restored"), await copy.SubmissionStateAsync(scheduled));
                Assert.Equal(OperationState.Pending, (await copy.Sync.SnapshotAsync(flag)).State);
                Assert.Equal(OperationState.Pending, (await copy.Sync.SnapshotAsync(move)).State);
            }
        }
        finally
        {
            if (second is not null)
            {
                await second.DisposeAsync();
            }

            if (first is not null)
            {
                await first.DisposeAsync();
            }

            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(scratch, recursive: true);
            }
            catch (IOException)
            {
                // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
            }
        }
    }

    /// <summary>以產品登錄的所有內容參照來源備份原來的設定檔。</summary>
    private static BackupService Backup(ProfileLayout profile, RestoreHarness original) =>
        new(
            profile,
            original.Connections,
            original.Sync.Reader,
            original.Sync.Content,
            [
                new MessagePartContentSource(),
                new RawMessageContentSource(),
                new DerivedContentReferenceSource(),
                new SubmissionContentSource(),
                new DraftAttachmentContentSource(),
                new ComposeAssetContentSource(),
            ],
            localArchive: null,
            original.Clock,
            "1.0.0-test",
            NullLogger<BackupService>.Instance);
}
