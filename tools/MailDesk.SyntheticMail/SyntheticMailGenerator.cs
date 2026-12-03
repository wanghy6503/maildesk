using System.Diagnostics;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.SyntheticMail;

/// <summary>產生的結果與寫入的量測。</summary>
/// <param name="Profile">產生的設定檔配置。</param>
/// <param name="Accounts">帳號數。</param>
/// <param name="Messages">郵件數。</param>
/// <param name="Placements">副本數（同一封郵件可以在多個資料夾，或在同一個資料夾有兩份）。</param>
/// <param name="Threads">討論串數。</param>
/// <param name="TransactionMilliseconds">每個郵件寫入交易從排入到完成的時間，依寫入順序；不含建立帳號與資料夾的交易。</param>
/// <param name="Elapsed">從建立資料庫到寫入者關閉（資料都已寫回資料庫檔案）的總時間。</param>
/// <param name="ContentElapsed">寫入內容檔案區的時間總和；它與上一批的交易同時進行，不是總時間的一部分。</param>
/// <param name="ContentFiles">寫入的內容檔案數（相同內容只算一次）。</param>
/// <param name="ContentBytes">內容檔案的位元組總數。</param>
public sealed record SyntheticMailResult(
    ProfileLayout Profile,
    int Accounts,
    int Messages,
    int Placements,
    int Threads,
    IReadOnlyList<double> TransactionMilliseconds,
    TimeSpan Elapsed,
    TimeSpan ContentElapsed,
    int ContentFiles,
    long ContentBytes);

/// <summary>
/// 把合成資料集寫進一個設定檔目錄：資料庫與內容檔案區的位置依設定檔配置，外殼可以直接以這個目錄開啟。
/// </summary>
/// <remarks>
/// 只經由產品的寫入者、郵件儲存與內容檔案區寫入，與歷史同步相同的路徑：內文先寫入內容檔案區，
/// 之後的交易才參照它；每個交易約 50 封、背景優先級、來源為同步，郵件儲存登錄為交易參與者並在提交前重算。
/// 全文索引不在這裡維護。
/// </remarks>
public static class SyntheticMailGenerator
{
    /// <summary>
    /// 檢查設定檔目錄能不能用來產生資料：不存在或是空的時可以；有資料時只有 <paramref name="overwrite"/> 才可以，
    /// 而且目錄中只能有設定檔本身的項目，避免指錯目錄時刪掉無關的檔案。
    /// </summary>
    /// <returns>不能產生的原因；可以產生時為 <see langword="null"/>。</returns>
    public static string? FindProfileConflict(string profileDirectory, bool overwrite)
    {
        ProfileLayout layout = ProfileLayout.Resolve(profileDirectory);
        if (File.Exists(layout.Root))
        {
            return $"'{layout.Root}' is a file, not a directory.";
        }

        if (!Directory.Exists(layout.Root))
        {
            return null;
        }

        string[] entries = Directory.GetFileSystemEntries(layout.Root);
        if (entries.Length == 0)
        {
            return null;
        }

        if (!overwrite)
        {
            return $"The profile directory '{layout.Root}' already contains data; pass --overwrite to replace it.";
        }

        HashSet<string> known = new(ProfileEntries(layout), StringComparer.OrdinalIgnoreCase);
        string[] unknown = [.. entries.Where(e => !known.Contains(e)).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];
        return unknown.Length == 0
            ? null
            : $"The directory '{layout.Root}' contains entries that are not part of a profile ({string.Join(", ", unknown)}); nothing was deleted.";
    }

    /// <exception cref="InvalidOperationException">設定檔目錄不能用來產生資料（見 <see cref="FindProfileConflict"/>）。</exception>
    public static async Task<SyntheticMailResult> GenerateAsync(
        SyntheticMailOptions options,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (FindProfileConflict(options.ProfileDirectory, options.Overwrite) is { } conflict)
        {
            throw new InvalidOperationException(conflict);
        }

        ProfileLayout layout = ProfileLayout.Resolve(options.ProfileDirectory);
        Clear(layout);
        Directory.CreateDirectory(layout.Root);

        MailPlan plan = MailPlanner.Create(options);
        long started = Stopwatch.GetTimestamp();

        // 郵件儲存記錄的時間（帳號建立、抓取時間）都是基準時刻；寫入者只用時間安排檢查點，不影響資料
        var time = new FixedTime(options.Origin);
        var connections = new StorageConnectionFactory(layout.DatabaseFile);
        new MigrationRunner(connections, layout.BackupsDirectory, StorageSchema.Migrations, time, NullLogger<MigrationRunner>.Instance).Migrate();
        var store = new MailStore(time);
        var content = new ContentStore(layout.ContentDirectory, NullLogger<ContentStore>.Instance);

        var transactions = new List<double>();
        var contentFiles = new Dictionary<ContentHash, long>();
        TimeSpan contentElapsed = TimeSpan.Zero;
        // 與產品相同的交易參與者與順序：郵件儲存的重算，之後是全文索引
        using (var writer = new StorageWriter(connections, [store, new SearchIndex(content)], TimeProvider.System, NullLogger<StorageWriter>.Instance))
        {
            Identifiers ids = await writer.ExecuteAsync(WritePriority.Background, ChangeOrigin.Sync, t => Setup(store, t, plan), cancellationToken);
            PlannedMessage[][] batches = [.. plan.Messages.Chunk(options.BatchSize)];
            int written = 0;

            // 下一批的內文在這一批的交易執行時寫入內容檔案區，與同步先下載、後寫入資料庫的順序相同
            Task<PreparedBatch>? next = batches.Length > 0 ? PrepareAsync(batches[0], content, options.Seed, cancellationToken) : null;
            for (int i = 0; i < batches.Length; i++)
            {
                PreparedBatch batch = await next!;
                next = i + 1 < batches.Length ? PrepareAsync(batches[i + 1], content, options.Seed, cancellationToken) : null;
                contentElapsed += batch.Elapsed;
                foreach (PreparedMessage message in batch.Messages)
                {
                    foreach ((string _, StoredContent stored) in message.Parts)
                    {
                        contentFiles[stored.Hash] = stored.Length;
                    }
                }

                long transactionStarted = Stopwatch.GetTimestamp();
                await writer.ExecuteAsync(WritePriority.Background, ChangeOrigin.Sync, t => Write(store, t, ids, batch), cancellationToken);
                transactions.Add(Stopwatch.GetElapsedTime(transactionStarted).TotalMilliseconds);
                written += batch.Messages.Count;
                progress?.Report(written);
            }
        }

        return new SyntheticMailResult(
            layout,
            plan.Accounts.Count,
            plan.Messages.Count,
            plan.Messages.Sum(m => m.Placements.Count),
            plan.ThreadCount,
            transactions,
            Stopwatch.GetElapsedTime(started),
            contentElapsed,
            contentFiles.Count,
            contentFiles.Values.Sum());
    }

    /// <summary>設定檔目錄中屬於設定檔的項目；覆寫時只刪除它們。</summary>
    private static IEnumerable<string> ProfileEntries(ProfileLayout layout) =>
    [
        layout.DatabaseFile,
        layout.DatabaseFile + "-wal",
        layout.DatabaseFile + "-shm",
        layout.ContentDirectory,
        layout.BackupsDirectory,
        layout.SecretsDirectory,
        layout.LogsDirectory,
        layout.SettingsFile,
        layout.WebViewDirectory,
    ];

    private static void Clear(ProfileLayout layout)
    {
        foreach (string entry in ProfileEntries(layout))
        {
            if (Directory.Exists(entry))
            {
                Directory.Delete(entry, recursive: true);
            }
            else if (File.Exists(entry))
            {
                File.Delete(entry);
            }
        }
    }

    /// <summary>建立帳號與它們的資料夾、標籤。</summary>
    private static Identifiers Setup(MailStore store, IWriteTransaction transaction, MailPlan plan)
    {
        var accounts = new AccountId[plan.Accounts.Count];
        var folders = new Dictionary<int, FolderId>();
        foreach (PlannedAccount account in plan.Accounts)
        {
            AccountId id = store.AddAccount(
                transaction,
                new NewAccount(account.Self.Address, account.Self.DisplayName ?? account.Self.Address, account.UsesLabels ? AccountProvider.Gmail : AccountProvider.Imap));
            store.SetUsesLabels(transaction, id, account.UsesLabels);
            accounts[account.Index] = id;
            foreach (PlannedCollection collection in account.Collections)
            {
                folders[collection.Ordinal] = store.UpsertCollection(transaction, id, collection.Kind, collection.Path, account.Delimiter, collection.Role);
            }
        }

        return new Identifiers(accounts, folders);
    }

    /// <summary>
    /// 寫入一批郵件：每份副本各寫一次郵件（同步每看到一份副本就寫一次，第二次起得到同一封郵件）、
    /// 副本與旗標、標籤，以及已寫入內容檔案區的內文與摘要。
    /// </summary>
    private static void Write(MailStore store, IWriteTransaction transaction, Identifiers ids, PreparedBatch batch)
    {
        foreach (PreparedMessage prepared in batch.Messages)
        {
            PlannedMessage message = prepared.Message;
            AccountId account = ids.Accounts[message.Account.Index];
            MessageId id = default;
            foreach (PlannedPlacement placement in message.Placements)
            {
                StoredMessage stored = store.WriteMessage(transaction, account, message.Header);
                if (placement == message.Placements[0] && !stored.Created)
                {
                    throw new InvalidOperationException($"Planned message {message.Index} has the identity of another message.");
                }

                id = stored.Id;
                store.UpsertPlacement(transaction, id, ids.Folders[placement.Folder.Ordinal], placement.Folder.UidValidity, placement.Uid, placement.Flags);
            }

            if (message.Labels.Count > 0)
            {
                store.SetLabels(transaction, id, [.. message.Labels.Select(l => ids.Folders[l.Ordinal])]);
            }

            foreach ((string section, StoredContent stored) in prepared.Parts)
            {
                store.WritePartContent(transaction, id, section, stored.Hash.Value, stored.Length);
            }

            if (prepared.Snippet is not null)
            {
                store.SetSnippet(transaction, id, prepared.Snippet);
            }
        }
    }

    /// <summary>產生一批郵件的內文並平行寫入內容檔案區。內容由種子決定，與寫入的先後無關。</summary>
    private static Task<PreparedBatch> PrepareAsync(PlannedMessage[] batch, ContentStore content, int seed, CancellationToken cancellationToken) =>
        Task.Run(
            async () =>
            {
                long started = Stopwatch.GetTimestamp();
                var prepared = new PreparedMessage[batch.Length];
                await Parallel.ForEachAsync(
                    Enumerable.Range(0, batch.Length),
                    new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = cancellationToken },
                    async (i, token) =>
                    {
                        PlannedMessage message = batch[i];
                        if (message.HeadersOnly)
                        {
                            prepared[i] = new PreparedMessage(message, [], null);
                            return;
                        }

                        RenderedBody body = MessageText.Render(message, seed);
                        var parts = new List<(string, StoredContent)>(2)
                        {
                            (message.BodySections.Plain, await content.WriteAsync(Encoding.UTF8.GetBytes(body.Plain), token)),
                        };
                        if (body.Html is not null)
                        {
                            parts.Add((message.BodySections.Html!, await content.WriteAsync(Encoding.UTF8.GetBytes(body.Html), token)));
                        }

                        prepared[i] = new PreparedMessage(message, parts, body.Snippet);
                    });
                return new PreparedBatch(prepared, Stopwatch.GetElapsedTime(started));
            },
            cancellationToken);

    private sealed record Identifiers(AccountId[] Accounts, Dictionary<int, FolderId> Folders);

    private sealed record PreparedMessage(PlannedMessage Message, IReadOnlyList<(string Section, StoredContent Content)> Parts, string? Snippet);

    private sealed record PreparedBatch(IReadOnlyList<PreparedMessage> Messages, TimeSpan Elapsed);

    /// <summary>永遠是同一個時刻的時間來源，讓產生的資料不依賴執行的時間。</summary>
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
