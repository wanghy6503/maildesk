using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.StorageCrashHost;

/// <summary>
/// 以產品的寫入者、郵件儲存與內容檔案區寫入一個設定檔目錄，停在指定的位置後在標準輸出寫一行
/// <see cref="Protocol.Paused"/> 並無限期等待，讓測試在那個位置強制終止程序，再檢查重啟後的資料。
/// 用法：<c>MailDesk.StorageCrashHost &lt;情境&gt; &lt;設定檔目錄&gt;</c>。
/// </summary>
internal static class Program
{
    private const int Batches = 4;

    /// <summary>暫停的批次（從 0 起算）；之前的批次都已提交。</summary>
    private const int PausedBatch = 2;

    private static readonly DateTimeOffset BaseTime = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    public static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: MailDesk.StorageCrashHost <scenario> <profile directory>");
            return 2;
        }

        ProfileLayout layout = ProfileLayout.Resolve(args[1]);
        switch (args[0])
        {
            case Protocol.PauseInWork:
            case Protocol.PauseInParticipant:
            case Protocol.PauseAfterCommit:
                WriteBatches(layout, args[0]);
                break;
            case Protocol.PauseBeforeContentReference:
                WriteContent(layout, commitReference: false);
                break;
            case Protocol.PauseAfterContentReference:
                WriteContent(layout, commitReference: true);
                break;
            case Protocol.Migrate:
                Migrate(layout);
                return 0;
            case Protocol.PauseInDraftSave:
            case Protocol.PauseAfterDraftSave:
                DraftScenarios.Run(layout, commitThirdRevision: args[0] == Protocol.PauseAfterDraftSave);
                break;
            default:
                Console.Error.WriteLine($"Unknown scenario {args[0]}");
                return 2;
        }

        // 每個暫停的情境都不會走到這裡
        Console.Error.WriteLine("The scenario finished without pausing.");
        return 3;
    }

    /// <summary>
    /// 依序寫入數批郵件，每批一個交易；在第 <see cref="PausedBatch"/> 批的指定位置暫停：
    /// 工作寫到一半、所有交易參與者（包含郵件儲存的重算）執行完但尚未提交、或已提交而變更集正在發布。
    /// </summary>
    private static void WriteBatches(ProfileLayout layout, string scenario)
    {
        var pause = new PauseParticipant(scenario == Protocol.PauseInParticipant ? PausedBatch : null);
        (StorageWriter writer, MailStore store, _) = Open(layout, pause);
        (AccountId account, FolderId inbox) = Setup(writer, store);
        if (scenario == Protocol.PauseAfterCommit)
        {
            writer.Subscribe(set =>
            {
                if (set.Messages.Count == Protocol.BatchSize && pause.Batch == PausedBatch)
                {
                    Pause();
                }
            });
        }

        for (int batch = 0; batch < Batches; batch++)
        {
            int current = batch;
            writer.ExecuteAsync(WritePriority.Background, ChangeOrigin.Sync, t =>
            {
                pause.Batch = current;
                for (int i = 0; i < Protocol.BatchSize; i++)
                {
                    if (scenario == Protocol.PauseInWork && current == PausedBatch && i == Protocol.BatchSize / 2)
                    {
                        Pause();
                    }

                    Deliver(store, t, account, inbox, (current * Protocol.BatchSize) + i);
                }
            }).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// 一封只有標頭的郵件，接著把它的內文寫入內容檔案區；依情境在提交參照之前，或提交之後暫停。
    /// 標準輸出先寫一行內容的雜湊。
    /// </summary>
    private static void WriteContent(ProfileLayout layout, bool commitReference)
    {
        (StorageWriter writer, MailStore store, ContentStore content) = Open(layout, new PauseParticipant(null));
        (AccountId account, FolderId inbox) = Setup(writer, store);
        MessageId message = writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t => Deliver(store, t, account, inbox, 0)).GetAwaiter().GetResult();

        StoredContent stored = content.WriteAsync(Encoding.UTF8.GetBytes(Protocol.BodyText)).GetAwaiter().GetResult();
        Console.Out.WriteLine(stored.Hash.Value);
        Console.Out.Flush();
        if (commitReference)
        {
            writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t =>
            {
                store.WritePartContent(t, message, "1", stored.Hash.Value, stored.Length);
                store.SetSnippet(t, message, Protocol.BodyText);
            }).GetAwaiter().GetResult();
        }

        Pause();
    }

    /// <summary>以第一版 schema 加上一個需要數秒的測試用移轉升級資料庫，完成後寫一行 <see cref="Protocol.Migrated"/>。</summary>
    private static void Migrate(ProfileLayout layout)
    {
        Console.Out.WriteLine(Protocol.Migrating);
        Console.Out.Flush();
        CreateRunner(layout, Protocol.SlowMigrations).Migrate();
        Console.Out.WriteLine(Protocol.Migrated);
        Console.Out.Flush();
    }

    private static MigrationRunner CreateRunner(ProfileLayout layout, IReadOnlyList<Migration> migrations) =>
        new(new StorageConnectionFactory(layout.DatabaseFile), layout.BackupsDirectory, migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance);

    private static (StorageWriter Writer, MailStore Store, ContentStore Content) Open(ProfileLayout layout, PauseParticipant pause)
    {
        Directory.CreateDirectory(layout.Root);
        CreateRunner(layout, StorageSchema.Migrations).Migrate();
        var store = new MailStore(TimeProvider.System);
        var content = new ContentStore(layout.ContentDirectory, NullLogger<ContentStore>.Instance);

        // 與產品相同的順序：郵件儲存、全文索引。暫停的參與者在最後：暫停時討論串、成員關係、計數與索引都已寫入，只差提交
        var writer = new StorageWriter(
            new StorageConnectionFactory(layout.DatabaseFile),
            [store, new SearchIndex(content), pause],
            TimeProvider.System,
            NullLogger<StorageWriter>.Instance);
        return (writer, store, content);
    }

    private static (AccountId Account, FolderId Inbox) Setup(StorageWriter writer, MailStore store) =>
        writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t =>
        {
            AccountId account = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            FolderId inbox = store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            return (account, inbox);
        }).GetAwaiter().GetResult();

    /// <summary>第 <paramref name="index"/> 封郵件：每三封一個討論串，奇數封未讀。</summary>
    private static MessageId Deliver(MailStore store, IWriteTransaction transaction, AccountId account, FolderId inbox, int index)
    {
        string id = string.Create(CultureInfo.InvariantCulture, $"<m{index}@crash.example>");
        string? parent = index % 3 == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"<m{index - (index % 3)}@crash.example>");
        var message = new IncomingMessage
        {
            MessageIdHeader = id,
            InReplyTo = parent is null ? [] : [parent],
            References = parent is null ? [] : [parent],
            Subject = string.Create(CultureInfo.InvariantCulture, $"Thread {index / 3}"),
            Addresses = new MessageAddresses
            {
                From = [new EmailAddress("Sender", string.Create(CultureInfo.InvariantCulture, $"sender{index % 7}@example.com"))],
                To = [new EmailAddress("Me", "me@example.com")],
            },
            Date = BaseTime.AddMinutes(index),
            ReceivedAt = BaseTime.AddMinutes(index),
            Parts = [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" }],
        };
        StoredMessage stored = store.WriteMessage(transaction, account, message);
        store.UpsertPlacement(transaction, stored.Id, inbox, 1, index + 1, index % 2 == 0 ? PlacementFlagSet.Seen : PlacementFlagSet.None);
        return stored.Id;
    }

    private static void Pause()
    {
        Console.Out.WriteLine(Protocol.Paused);
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
    }

    /// <summary>在指定批次的交易提交之前暫停；也記錄目前寫入的批次，供變更集的處理常式判斷。</summary>
    private sealed class PauseParticipant(int? pausedBatch) : ITransactionParticipant
    {
        public volatile int Batch = -1;

        public void BeforeCommit(IWriteTransaction transaction)
        {
            if (Batch == pausedBatch)
            {
                Pause();
            }
        }
    }
}
