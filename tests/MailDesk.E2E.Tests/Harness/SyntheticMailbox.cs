using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 在設定檔目錄中以產品的移轉、寫入者、郵件儲存、全文索引與內容檔案區建立合成的郵件資料庫，
/// 與應用程式寫入的資料走同一條路徑。一個帳號，郵件每三封一個討論串，時間由現在往前每封相隔約一小時；
/// 最新的一批郵件有已下載的內文，其餘只有標頭。
/// </summary>
internal static class SyntheticMailbox
{
    public const int DefaultMessageCount = 10_000;

    /// <summary>有內文的最新郵件數。</summary>
    public const int MessagesWithBody = 300;

    public const string AccountName = "合成信箱";
    public const string AccountAddress = "me@synthetic.example";

    private const int MessagesPerThread = 3;
    private const int BatchSize = 50;

    private static readonly string[] Senders =
    [
        "王小明", "陳怡君", "林志豪", "張雅婷", "李建宏", "黃淑芬", "吳承恩", "劉家瑜", "蔡宗翰", "楊佩珊",
        "Alice Chen", "Bob Lee", "Carol Wu", "David Lin", "Erin Huang",
    ];

    private static readonly string[] Topics =
    [
        "季度報告", "專案進度", "會議記錄", "預算審核", "產品規劃", "客戶回饋", "系統維護通知", "招募面試", "差旅申請", "設計稿確認",
    ];

    /// <summary>討論串第一封郵件的主旨；清單與閱讀區顯示的就是它。</summary>
    public static string Subject(int thread) => string.Create(CultureInfo.InvariantCulture, $"{Topics[thread % Topics.Length]} #{thread}");

    /// <summary>第 <paramref name="index"/> 封郵件（0 是最新的一封）的內文。</summary>
    public static string Body(int index) => string.Create(CultureInfo.InvariantCulture, $"這是第 {index} 封合成郵件的內文，用來確認閱讀區顯示郵件內容。");

    /// <summary>在 <paramref name="profileDirectory"/> 建立郵件資料庫；目錄中不得已有資料庫。</summary>
    public static void Create(string profileDirectory, int messageCount = DefaultMessageCount)
    {
        ProfileLayout layout = ProfileLayout.Resolve(profileDirectory);
        var connections = new StorageConnectionFactory(layout.DatabaseFile);
        new MigrationRunner(connections, layout.BackupsDirectory, StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();

        var content = new ContentStore(layout.ContentDirectory, NullLogger<ContentStore>.Instance);
        var store = new MailStore(TimeProvider.System);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using (var writer = new StorageWriter(connections, [store, new SearchIndex(content)], TimeProvider.System, NullLogger<StorageWriter>.Instance))
        {
            (AccountId account, FolderId inbox, FolderId sent) = Run(writer, t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount(AccountAddress, AccountName, AccountProvider.Imap));
                FolderId inboxFolder = store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                FolderId sentFolder = store.UpsertCollection(t, id, CollectionKind.Folder, "Sent Items", "/", CollectionRole.Sent);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Drafts", "/", CollectionRole.Drafts);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Archive", "/", CollectionRole.Archive);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Trash", "/", CollectionRole.Trash);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Projects", "/", CollectionRole.General);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Projects/Website", "/", CollectionRole.General);
                return (id, inboxFolder, sentFolder);
            });

            // 由舊到新寫入，回覆寫入時它回覆的郵件已經存在，才會歸入同一個討論串
            int uid = 0;
            for (int end = messageCount; end > 0; end -= BatchSize)
            {
                int start = Math.Max(0, end - BatchSize);
                var batch = new List<(int Index, StoredContent? Body)>();
                for (int index = end - 1; index >= start; index--)
                {
                    StoredContent? body = index < MessagesWithBody
                        ? content.WriteAsync(Encoding.UTF8.GetBytes(Body(index))).GetAwaiter().GetResult()
                        : null;
                    batch.Add((index, body));
                }

                Run(writer, t =>
                {
                    foreach ((int index, StoredContent? body) in batch)
                    {
                        bool fromSelf = index % MessagesPerThread == 1 && (index / MessagesPerThread) % 4 == 0;
                        StoredMessage stored = store.WriteMessage(t, account, Message(index, now, fromSelf));
                        PlacementFlagSet flags = fromSelf || index % 7 != 0 ? PlacementFlagSet.Seen : PlacementFlagSet.None;
                        store.UpsertPlacement(t, stored.Id, fromSelf ? sent : inbox, 1, ++uid, flags);
                        if (body is { } written)
                        {
                            store.WritePartContent(t, stored.Id, "1", written.Hash.Value, written.Length);
                            store.SetSnippet(t, stored.Id, Body(index));
                        }
                    }

                    return true;
                });
            }
        }

        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// 第 <paramref name="index"/> 封郵件：同一個討論串的三封中，最舊的一封是第一封，另外兩封回覆它。
    /// </summary>
    private static IncomingMessage Message(int index, DateTimeOffset now, bool fromSelf)
    {
        int thread = index / MessagesPerThread;
        int root = (thread * MessagesPerThread) + MessagesPerThread - 1;
        DateTimeOffset received = now.AddMinutes(-(index * 53) - 5);
        string sender = Senders[(index * 7) % Senders.Length];
        EmailAddress from = fromSelf
            ? new EmailAddress(AccountName, AccountAddress)
            : new EmailAddress(sender, string.Create(CultureInfo.InvariantCulture, $"sender{(index * 7) % Senders.Length}@example.com"));
        EmailAddress to = fromSelf
            ? new EmailAddress(sender, string.Create(CultureInfo.InvariantCulture, $"sender{(index * 7) % Senders.Length}@example.com"))
            : new EmailAddress(AccountName, AccountAddress);
        return new IncomingMessage
        {
            MessageIdHeader = MessageIdOf(index),
            InReplyTo = index == root ? [] : [MessageIdOf(root)],
            References = index == root ? [] : [MessageIdOf(root)],
            Subject = index == root ? Subject(thread) : "Re: " + Subject(thread),
            Addresses = new MessageAddresses { From = [from], To = [to] },
            Date = received,
            ReceivedAt = received,
            Size = 2048,
            Parts = [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8", Size = 512 }],
        };
    }

    private static string MessageIdOf(int index) => string.Create(CultureInfo.InvariantCulture, $"<m{index}@synthetic.example>");

    private static T Run<T>(StorageWriter writer, Func<IWriteTransaction, T> work) =>
        writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work).GetAwaiter().GetResult();
}
