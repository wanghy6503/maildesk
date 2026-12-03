using System.Threading.Channels;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Lists;

/// <summary>
/// 討論串清單的測試環境：<see cref="MailFixture"/>（同步執行的 <see cref="TestStorage"/> 與郵件儲存）、
/// 手動前進的計時器時間，以及經由 <see cref="ProbeReader"/> 讀取的清單來源。
/// 讀取與寫入都在呼叫端的執行緒上同步完成，所以 <see cref="Settle"/> 返回時重新查詢已經完成、事件已經引發。
/// </summary>
internal sealed class ListFixture : IDisposable
{
    /// <summary>最後一個相關變更集之後等待的時間。</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(50);

    /// <summary>第一個相關變更集之後最多等待的時間。</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(200);

    private readonly Dictionary<(MessageId Message, FolderId Folder), long> _uids = [];
    private long _uid;

    public ListFixture()
    {
        Mail = new MailFixture();
        Time = new ManualTimeProvider(MailFixture.Start);
        Reader = new ProbeReader(Mail.Storage);
        Source = new ThreadListSource(Reader, Mail.Storage, Time, NullLogger<ThreadListSource>.Instance);
    }

    public MailFixture Mail { get; }

    public MailStore Store => Mail.Store;

    public ManualTimeProvider Time { get; }

    public ProbeReader Reader { get; }

    public ThreadListSource Source { get; }

    /// <summary>第 <paramref name="minute"/> 分鐘的收信時間。</summary>
    public static DateTimeOffset At(int minute) => MailFixture.Start.AddMinutes(minute);

    /// <summary>讓去抖動的計時器到期；同步的讀取讓重新查詢在返回之前完成。</summary>
    public void Settle() => Time.Advance(MaxDelay);

    /// <summary>
    /// 寫入一封郵件並放入資料夾。郵件的 Message-ID 與主旨都是 <paramref name="name"/>；
    /// 指定 <paramref name="replyTo"/> 時回覆那一封，歸入它的討論串。預設為已讀。
    /// </summary>
    public Task<StoredMessage> DeliverAsync(
        AccountId account,
        FolderId folder,
        string name,
        int minute,
        PlacementFlagSet flags = PlacementFlagSet.Seen,
        string? replyTo = null,
        string from = "alice@example.com",
        MessagePart[]? parts = null,
        ChangeOrigin origin = ChangeOrigin.Sync)
    {
        IncomingMessage message = TestMail.Message(
            $"<{name}@test>",
            subject: name,
            from: from,
            date: At(minute),
            received: At(minute),
            inReplyTo: replyTo is null ? null : [$"<{replyTo}@test>"],
            parts: parts);
        return Mail.WriteAsync(
            t =>
            {
                StoredMessage stored = Store.WriteMessage(t, account, message);
                Place(t, stored.Id, folder, flags);
                return stored;
            },
            origin);
    }

    /// <summary>把郵件的另一份副本放入資料夾。</summary>
    public Task CopyAsync(StoredMessage message, FolderId folder, PlacementFlagSet flags = PlacementFlagSet.Seen, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Mail.WriteAsync(t => Place(t, message.Id, folder, flags), origin);

    /// <summary>移除郵件在資料夾中的副本。</summary>
    public Task RemoveAsync(StoredMessage message, FolderId folder, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Mail.WriteAsync(t => Assert.True(Store.RemovePlacement(t, folder, 1, _uids[(message.Id, folder)])), origin);

    /// <summary>改變郵件在資料夾中的副本的旗標。</summary>
    public Task FlagAsync(StoredMessage message, FolderId folder, PlacementFlagSet flags, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Mail.WriteAsync(t => Store.SetPlacementFlags(t, folder, 1, _uids[(message.Id, folder)], flags), origin);

    /// <summary>開啟查詢、記錄它的變動，並載入第一頁。</summary>
    public async Task<(IThreadListQuery Query, List<ThreadListChange> Changes, ListMirror Mirror)> OpenAsync(MailboxView view, int count = 50)
    {
        IThreadListQuery query = Source.Open(view);
        var changes = new List<ThreadListChange>();
        var mirror = new ListMirror();
        query.Changed += (_, change) =>
        {
            changes.Add(change);
            mirror.Apply(change);
        };
        mirror.Append(await query.LoadMoreAsync(count, TestContext.Current.CancellationToken));
        return (query, changes, mirror);
    }

    /// <summary>以新開啟的查詢讀出 <paramref name="count"/> 個討論串。</summary>
    public async Task<ThreadListPage> FreshAsync(MailboxView view, int count)
    {
        using IThreadListQuery query = Source.Open(view);
        return await query.LoadMoreAsync(count, TestContext.Current.CancellationToken);
    }

    public void Dispose() => Mail.Dispose();

    private void Place(IWriteTransaction transaction, MessageId message, FolderId folder, PlacementFlagSet flags)
    {
        long uid = ++_uid;
        _uids[(message, folder)] = uid;
        Store.UpsertPlacement(transaction, message, folder, 1, uid, flags);
    }
}

/// <summary>
/// 以外殼的方式套用載入的結果與變動，得到呼叫端看到的已載入範圍；同時檢查每一筆變動本身是否自洽。
/// </summary>
internal sealed class ListMirror
{
    private readonly Lock _gate = new();

    public List<ThreadSummary> Items { get; private set; } = [];

    public bool HasMore { get; private set; }

    public IReadOnlyList<ThreadId> Ids
    {
        get
        {
            lock (_gate)
            {
                return [.. Items.Select(item => item.Id)];
            }
        }
    }

    public void Append(ThreadListPage page)
    {
        lock (_gate)
        {
            Assert.DoesNotContain(page.Items, item => Items.Any(existing => existing.Id == item.Id));
            Items.AddRange(page.Items);
            HasMore = page.HasMore;
        }
    }

    public void Apply(ThreadListChange change)
    {
        lock (_gate)
        {
            Dictionary<ThreadId, ThreadSummary> current = Items.ToDictionary(item => item.Id);
            Assert.Equal(change.Order.Count, change.Order.Distinct().Count());
            Assert.All(change.Added, item => Assert.DoesNotContain(item.Id, current.Keys));
            Assert.All(change.Updated, item => Assert.Contains(item.Id, current.Keys));
            Assert.All(change.Removed, removal =>
            {
                Assert.Contains(removal.Thread, current.Keys);
                Assert.DoesNotContain(removal.Thread, change.Order);
            });
            foreach (ThreadSummary item in change.Updated.Concat(change.Added))
            {
                current[item.Id] = item;
            }

            Assert.All(change.Order, id => Assert.Contains(id, current.Keys));
            Assert.Equal(
                current.Keys.Except(change.Removed.Select(r => r.Thread)).Select(id => id.Value).Order(),
                change.Order.Select(id => id.Value).Order());
            Items = [.. change.Order.Select(id => current[id])];
            HasMore = change.HasMore;
        }
    }
}

/// <summary>
/// 包裝真正讀取的讀取端：計算讀取次數，並可以把讀取擋住，直到測試放行。
/// 放行時讀取在放行的呼叫中完成、結果同步交給等待的程式，<see cref="ReleaseAsync"/> 返回時後續的處理已經結束。
/// </summary>
internal sealed class ProbeReader(IStorageReader inner) : IStorageReader
{
    private readonly Channel<Func<Task>> _held = Channel.CreateUnbounded<Func<Task>>();
    private int _reads;

    /// <summary>開始過的讀取次數。</summary>
    public int Reads => Volatile.Read(ref _reads);

    /// <summary>為真時新的讀取等待 <see cref="ReleaseAsync"/> 才開始。</summary>
    public bool Holding { get; set; }

    /// <summary>為真時新的讀取立即執行（快照在這時取得），但結果等待 <see cref="ReleaseAsync"/> 才交出。</summary>
    public bool HoldingResults { get; set; }

    public Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _reads);
        if (!Holding && !HoldingResults)
        {
            return inner.ReadAsync(query, cancellationToken);
        }

        // 接續動作在完成結果的呼叫中同步執行，放行的呼叫因此涵蓋讀取之後的處理
        Task<T>? started = HoldingResults ? inner.ReadAsync(query, cancellationToken) : null;
        var completion = new TaskCompletionSource<T>();
        _held.Writer.TryWrite(async () =>
        {
            try
            {
                completion.SetResult(await (started ?? inner.ReadAsync(query, cancellationToken)));
            }
#pragma warning disable CA1031 // 讀取的例外原樣交給等待的程式
            catch (Exception exception)
#pragma warning restore CA1031
            {
                completion.SetException(exception);
            }
        });
        return completion.Task;
    }

    /// <summary>等到有讀取被擋住，放行最早的一個，並等它與它之後的同步處理完成。</summary>
    public async Task ReleaseAsync()
    {
        Func<Task> next = await _held.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);
        await next();
    }

    /// <summary>等到有讀取被擋住為止，不放行。</summary>
    public async Task WaitForHeldAsync() =>
        await _held.Reader.WaitToReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);
}

/// <summary>比較清單項目的內容；寄件者與收件者逐項比較。</summary>
internal static class Summaries
{
    public static string Describe(ThreadSummary summary) =>
        string.Join(
            "|",
            summary.Id.Value,
            summary.Account.Value,
            string.Join(",", summary.Senders.Select(a => $"{a.DisplayName}<{a.Address}>")),
            string.Join(",", summary.Recipients.Select(a => $"{a.DisplayName}<{a.Address}>")),
            summary.Subject,
            summary.Snippet ?? "(none)",
            summary.LastActivity.ToUnixTimeMilliseconds(),
            summary.MessageCount,
            summary.IsUnread,
            summary.IsStarred,
            summary.HasAttachments,
            summary.HasDraft,
            summary.IsPendingSync,
            summary.NeedsAttention);

    /// <summary>
    /// 呼叫端套用後的已載入範圍必須等於重新開啟的查詢讀出的同樣數量的項目：已載入的範圍是界線以內的所有項目，
    /// 也就是清單開頭的那幾個；之後是否還有項目也必須一致。範圍是空的時，之後是否還有項目就是清單是否有任何項目。
    /// </summary>
    public static async Task AssertMatchesFreshAsync(ListFixture fixture, MailboxView view, ListMirror mirror, string? context = null)
    {
        ThreadListPage fresh = await fixture.FreshAsync(view, Math.Max(1, mirror.Items.Count));
        if (mirror.Items.Count == 0)
        {
            Assert.True(mirror.HasMore == (fresh.Items.Count > 0), $"An empty loaded range must report more items exactly when the list has any. {context}");
            return;
        }

        Assert.True(
            fresh.Items.Select(Describe).SequenceEqual(mirror.Items.Select(Describe)),
            $"Loaded range differs from a fresh query. {context}{Environment.NewLine}expected:{Environment.NewLine}{string.Join(Environment.NewLine, fresh.Items.Select(Describe))}{Environment.NewLine}actual:{Environment.NewLine}{string.Join(Environment.NewLine, mirror.Items.Select(Describe))}");
        Assert.True(fresh.HasMore == mirror.HasMore, $"HasMore differs from a fresh query: expected {fresh.HasMore}. {context}");
    }
}
