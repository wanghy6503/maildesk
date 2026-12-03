using System.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Reading;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.PerfLab.Scenarios;

/// <summary>受測的讀取模型：資料夾窗格與討論串清單的讀取契約，以及一句說明實作的文字（寫進報告）。</summary>
internal sealed class ReadModelUnderTest(string description, IMailboxDirectory directory, IThreadListSource lists, IDisposable? resources = null) : IDisposable
{
    public string Description { get; } = description;

    public IMailboxDirectory Directory { get; } = directory;

    public IThreadListSource Lists { get; } = lists;

    public void Dispose() => resources?.Dispose();
}

/// <summary>
/// 讀取模型的延遲：資料夾窗格的計數（整份快照）、各檢視的清單開啟（第一頁）與後續分頁。
/// 只經由讀取契約量測，實作由工廠決定：工廠收到合成設定檔的目錄，傳回讀取它的實作。
/// </summary>
internal static class ReadModelScenario
{
    private const int PageSize = 50;

    private const int NextPages = 5;

    public static void Run(LabContext context, ReportSection section, Func<string, ReadModelUnderTest> factory) =>
        RunAsync(context, section, factory).GetAwaiter().GetResult();

    private static async Task RunAsync(LabContext context, ReportSection section, Func<string, ReadModelUnderTest> factory)
    {
        int repetitions = context.Options.Full ? 60 : 20;
        section.Note($"Every measurement goes through IMailboxDirectory and IThreadListSource only; the implementation comes from the factory given in Program.cs.");
        section.Note($"Folder pane: GetAsync (accounts, folder trees and every count), {repetitions} times after one warm-up.");
        section.Note($"Lists: each view is opened {repetitions} times; 'open + first page' is Open plus the first LoadMoreAsync({PageSize}), "
            + $"'next page' is each further LoadMoreAsync({PageSize}) while more remain, up to {NextPages} per opening. A view without further pages reports n/a.");

        foreach (int size in context.Options.Sizes)
        {
            string profile = SyntheticProfiles.Ensure(context, size);
            using ReadModelUnderTest model = factory(profile);
            LabContext.Progress($"  {size}: read model ({model.Description})");
            section.Note($"{size:N0} messages: {model.Description}");
            ReportTable table = section.Table($"{size:N0} messages: read model latency", "View", "Operation", "Median ms", "p95 ms", "Max ms", "n");

            MailboxDirectory snapshot = await model.Directory.GetAsync(CancellationToken.None);
            var pane = new List<double>(repetitions);
            for (int i = 0; i < repetitions; i++)
            {
                long started = Stopwatch.GetTimestamp();
                snapshot = await model.Directory.GetAsync(CancellationToken.None);
                pane.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }

            AddRow(table, "folder pane", "directory with counts", pane);

            foreach ((string name, MailboxView view) in Views(snapshot))
            {
                var first = new List<double>(repetitions);
                var next = new List<double>();
                for (int i = 0; i < repetitions; i++)
                {
                    long started = Stopwatch.GetTimestamp();
                    using IThreadListQuery query = model.Lists.Open(view);
                    ThreadListPage page = await query.LoadMoreAsync(PageSize, CancellationToken.None);
                    first.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    for (int p = 0; p < NextPages && page.HasMore; p++)
                    {
                        started = Stopwatch.GetTimestamp();
                        page = await query.LoadMoreAsync(PageSize, CancellationToken.None);
                        next.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    }
                }

                AddRow(table, name, "open + first page", first);
                AddRow(table, name, "next page", next);
            }
        }
    }

    /// <summary>跨帳號檢視、未讀篩選，以及每個帳號的收件匣與討論串最多的一般資料夾或標籤。</summary>
    private static IEnumerable<(string Name, MailboxView View)> Views(MailboxDirectory snapshot)
    {
        yield return ("unified inbox", new MailboxView(MailboxViewKind.UnifiedInbox));
        yield return ("unified inbox, unread", new MailboxView(MailboxViewKind.UnifiedInbox) { Filter = ThreadFilter.Unread });
        yield return ("all mail", new MailboxView(MailboxViewKind.AllMail));
        yield return ("starred", new MailboxView(MailboxViewKind.Starred));
        yield return ("sent", new MailboxView(MailboxViewKind.Sent));
        yield return ("drafts", new MailboxView(MailboxViewKind.Drafts));
        foreach (AccountFolders account in snapshot.Accounts)
        {
            MailFolder[] folders = [.. Flatten(account.Folders)];
            if (folders.FirstOrDefault(f => f.Role == FolderRole.Inbox) is { } inbox)
            {
                yield return ($"{account.Account.Address} inbox", View(account, inbox));
            }

            if (folders.Where(f => f.Role == FolderRole.General).OrderByDescending(f => f.Counts.Total).FirstOrDefault() is { } largest)
            {
                yield return ($"{account.Account.Address} {(largest.IsLabel ? "label" : "folder")} {largest.Name}", View(account, largest));
            }
        }
    }

    private static MailboxView View(AccountFolders account, MailFolder folder) =>
        new(folder.IsLabel ? MailboxViewKind.Label : MailboxViewKind.Folder, account.Account.Id, folder.Id);

    private static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(f => Flatten(f.Children).Prepend(f));

    private static void AddRow(ReportTable table, string view, string operation, List<double> samples)
    {
        LatencyStats stats = LatencyStats.From(samples);
        table.Add(view, operation, stats.Median, stats.P95, stats.Max, stats.Count);
    }
}

/// <summary>
/// 產品的讀取模型：資料夾窗格與討論串清單的 SQLite 實作，經由唯讀的讀取端讀取合成設定檔。
/// 寫入者只用來提供變更集的訂閱，量測期間沒有任何寫入。
/// </summary>
internal static class StorageReadModel
{
    public static ReadModelUnderTest Open(string profileDirectory)
    {
        ProfileLayout layout = ProfileLayout.Resolve(profileDirectory);
        var connections = new StorageConnectionFactory(layout.DatabaseFile);
        new MigrationRunner(connections, layout.BackupsDirectory, StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        var writer = new StorageWriter(connections, [], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        var reader = new StorageReader(connections);
        var directory = new StorageMailboxDirectory(reader, writer, TimeProvider.System, NullLogger<StorageMailboxDirectory>.Instance);
        var lists = new ThreadListSource(reader, writer, TimeProvider.System, NullLogger<ThreadListSource>.Instance);
        return new ReadModelUnderTest(
            "SQLite read model (StorageMailboxDirectory and ThreadListSource through StorageReader on the generated profile)",
            directory,
            lists,
            new Resources(directory, reader, writer));
    }

    private sealed class Resources(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (IDisposable item in items)
            {
                item.Dispose();
            }
        }
    }
}
