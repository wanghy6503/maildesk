using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Compose.Sync;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.OperationCrashHost;

/// <summary>
/// 草稿的情境：同步執行者帶著草稿同步（只在這些情境）。同步完成後寫入一份草稿，等它上傳、新副本也被同步確認之後保存下一個修訂，
/// 上傳那個修訂的途中由測試的代理或暫停的交易參與者決定終止的時機；重新啟動的情境執行到草稿同步完成。
/// </summary>
internal static partial class Program
{
    /// <summary>
    /// 記下新副本的交易：草稿以目前的修訂同步。暫停在保存下一個修訂的交易中才啟用，之後第一個符合的交易就是新修訂的繫結
    /// （保存讓修訂大於已同步的修訂，只有繫結會讓兩者再次相等）。
    /// </summary>
    private const string DraftBoundSql =
        "SELECT EXISTS (SELECT 1 FROM draft WHERE state = 'editing' AND remote_state = 'synced' AND synced_revision = revision)";

    /// <summary>草稿以修訂 <c>@Revision</c> 同步，而且它記錄的副本已在已確認狀態中（草稿資料夾同步過）。</summary>
    private const string DraftConfirmedSql =
        """
        SELECT EXISTS (
            SELECT 1 FROM draft d
            JOIN placement p ON p.folder_id = d.remote_folder_id AND p.uid_validity = d.remote_uid_validity AND p.uid = d.remote_uid
            WHERE d.state = 'editing' AND d.remote_state = 'synced' AND d.synced_revision = d.revision AND d.revision = @Revision)
        """;

    /// <summary>草稿同步完成：草稿以目前的修訂同步、副本已在已確認狀態中，沒有上傳中的列，墓碑都完成了。</summary>
    private const string DraftFinishedSql =
        """
        SELECT NOT EXISTS (SELECT 1 FROM draft WHERE state = 'discarded' OR remote_state = 'uploading')
           AND EXISTS (
               SELECT 1 FROM draft d
               JOIN placement p ON p.folder_id = d.remote_folder_id AND p.uid_validity = d.remote_uid_validity AND p.uid = d.remote_uid
               WHERE d.state = 'editing' AND d.remote_state = 'synced' AND d.synced_revision = d.revision)
        """;

    private static bool IsDraftScenario(string scenario) => scenario is Protocol.DraftUpload or Protocol.DraftPauseInBind or Protocol.DraftResume;

    /// <summary>草稿同步的工作來源。這些情境不採用伺服器上的內容，所以不提供下載。</summary>
    private static DraftSyncWorkSource CreateDraftSync(StorageReader reader, StorageWriter writer, MailStore store, ContentStore content, DraftStore drafts, DraftChangeFeed changes) =>
        new(
            reader,
            writer,
            drafts,
            changes,
            new MessageAssembler(content),
            new StorageBodySource(reader, writer, store, content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), NullLogger<StorageBodySource>.Instance),
            () => throw new InvalidOperationException("Nothing is downloaded in the draft scenarios."),
            content,
            TimeProvider.System,
            NullLoggerFactory.Instance,
            System.Security.Cryptography.RandomNumberGenerator.Fill);

    /// <summary>
    /// 寫入一份已修改、沒有開著的新信（收件者與密件副本各一），等它的修訂上傳、副本被同步確認，再保存下一個修訂。
    /// 暫停在保存下一個修訂的同一個交易中啟用。
    /// </summary>
    private static async Task SaveDraftRevisionsAsync(StorageWriter writer, StorageReader reader, DraftStore drafts, DraftChangeFeed changes, AccountId account, Pause pause)
    {
        var identity = new IdentityId(await reader.ReadAsync(
            (connection, transaction) => connection.QuerySingle<long>(
                "SELECT id FROM identity WHERE account_id = @Account AND is_account = 1", new { Account = account.Value }, transaction),
            CancellationToken.None));
        var addresses = new DraftAddresses([new EmailAddress("Bob", "bob@example.org")], [], [new EmailAddress("Carol", "carol@example.net")]);

        DraftId draft = await WriteDraftAsync(writer, changes, transaction => drafts.Create(transaction, new NewDraft(account, DraftKind.New, $"<{Protocol.DraftMessage}>", DraftFormat.Html)
        {
            Identity = identity,
            Addresses = addresses,
            Subject = "Crash draft",
            Document = "{}",
        }));
        DraftSaveOutcome first = await WriteDraftAsync(writer, changes, transaction => drafts.Save(transaction, draft, 1, Content(identity, addresses, 1), userModified: true));
        await WaitUntilAsync(reader, DraftConfirmedSql, new { first.Revision });

        await WriteDraftAsync(writer, changes, transaction =>
        {
            pause.Arm();
            return drafts.Save(transaction, draft, first.Revision, Content(identity, addresses, 2), userModified: true);
        });
    }

    /// <summary>等到草稿同步完成，再要求一輪完整的同步並等它完成，讓資料庫反映伺服器最後的狀態。</summary>
    private static async Task FinishDraftAsync(StorageReader reader, AccountSyncActor actor, StatusWatch status)
    {
        await WaitUntilAsync(reader, DraftFinishedSql, null);
        DateTimeOffset requestedAt = DateTimeOffset.UtcNow;
        actor.SyncNow();
        await status.WaitForRoundAsync(requestedAt);
    }

    private static DraftContent Content(IdentityId identity, DraftAddresses addresses, int version) =>
        new(identity, addresses, $"Crash draft {version}", DraftFormat.Html, "{}", $"<p>Version {version}</p>", $"Version {version}");

    /// <summary>在本機操作的交易中寫入，提交之後發布草稿的變動（與撰寫檢視的寫入相同），草稿同步因此立即被喚醒。</summary>
    private static async Task<T> WriteDraftAsync<T>(StorageWriter writer, DraftChangeFeed changes, Func<IWriteTransaction, T> work)
    {
        (T result, IReadOnlyDictionary<DraftId, DraftChangeKinds> changed) = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                T value = work(transaction);
                return (value, DraftStore.Changes(transaction).Snapshot());
            },
            CancellationToken.None);
        changes.Publish(changed);
        return result;
    }

    private static async Task WaitUntilAsync(StorageReader reader, string sql, object? parameters)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (await reader.ReadAsync((connection, transaction) => connection.ExecuteScalar<long>(sql, parameters, transaction), timeout.Token) == 0)
        {
            await Task.Delay(100, timeout.Token);
        }
    }
}
