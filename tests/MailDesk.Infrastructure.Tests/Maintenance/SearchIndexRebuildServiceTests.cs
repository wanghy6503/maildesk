using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Maintenance;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Maintenance;

/// <summary>
/// 全文索引的背景重建：進度、重建期間搜尋照常執行（還沒重寫的郵件暫時找不到）、取消與失敗之後狀態是需要重建、
/// 同時只有一次重建，以及再重建一次之後全部找得到。
/// </summary>
public sealed class SearchIndexRebuildServiceTests : IDisposable
{
    /// <summary>超過兩個重建批次。</summary>
    private const int MessageCount = 450;

    private readonly SearchFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Search_keeps_working_during_the_rebuild_and_a_cancelled_rebuild_needs_another_one()
    {
        await PopulateAsync();
        Assert.Equal(MessageCount, _fixture.Find("quarterly").Length);
        var writer = new PausingWriter(_fixture.Storage, pauseAtRequest: 3);
        using var rebuild = new SearchIndexRebuildService(_fixture.Index, writer, NullLogger<SearchIndexRebuildService>.Instance);
        var statuses = new List<SearchIndexRebuildStatus>();
        rebuild.Changed += (_, _) =>
        {
            lock (statuses)
            {
                statuses.Add(rebuild.Status);
            }
        };

        Assert.True(rebuild.Start());
        Assert.False(rebuild.Start());
        await writer.Paused.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // 清空之後已重寫第一批（最新的 200 封）：搜尋照常執行，只是較舊的郵件還找不到
        Assert.Equal(new SearchIndexRebuildStatus(SearchIndexRebuildState.Rebuilding, 200, MessageCount), rebuild.Status);
        long[] found = _fixture.Find("quarterly");
        Assert.Equal(_fixture.MessageIds().TakeLast(200), found.Order());

        rebuild.Cancel();
        writer.Resume();
        await rebuild.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(new SearchIndexRebuildStatus(SearchIndexRebuildState.NeedsRebuild, 200, MessageCount), rebuild.Status);
        lock (statuses)
        {
            Assert.Equal(SearchIndexRebuildState.Rebuilding, statuses[0].State);
            Assert.Contains(new SearchIndexRebuildStatus(SearchIndexRebuildState.Rebuilding, 0, MessageCount), statuses);
            Assert.Equal(SearchIndexRebuildState.NeedsRebuild, statuses[^1].State);
        }

        Assert.True(rebuild.Start());
        await rebuild.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(new SearchIndexRebuildStatus(SearchIndexRebuildState.Idle, MessageCount, MessageCount), rebuild.Status);
        Assert.Equal(MessageCount, _fixture.Find("quarterly").Length);
    }

    [Fact]
    public async Task A_failed_rebuild_needs_another_one_and_its_task_does_not_throw()
    {
        await PopulateAsync();
        using var rebuild = new SearchIndexRebuildService(_fixture.Index, new FailingWriter(), NullLogger<SearchIndexRebuildService>.Instance);

        Assert.True(rebuild.Start());
        await rebuild.Completion.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(SearchIndexRebuildState.NeedsRebuild, rebuild.Status.State);
        Assert.Equal(MessageCount, _fixture.Find("quarterly").Length);
    }

    [Fact]
    public void A_disposed_service_does_not_start()
    {
        var rebuild = new SearchIndexRebuildService(_fixture.Index, _fixture.Storage, NullLogger<SearchIndexRebuildService>.Instance);
        rebuild.Dispose();

        Assert.False(rebuild.Start());
        Assert.Equal(SearchIndexRebuildState.Idle, rebuild.Status.State);
    }

    private async Task PopulateAsync()
    {
        (AccountId account, FolderId inbox) = await _fixture.SetupAsync();
        await _fixture.WriteAsync(t =>
        {
            for (int index = 0; index < MessageCount; index++)
            {
                StoredMessage stored = _fixture.Store.WriteMessage(t, account, TestMail.Message($"<m{index}@example.com>", subject: $"Quarterly report {index}"));
                _fixture.Store.UpsertPlacement(t, stored.Id, inbox, 1, index + 1, PlacementFlagSet.None);
            }
        });
    }

    /// <summary>第 <c>pauseAtRequest</c> 個寫入請求在送出之前停住，直到測試讓它繼續。</summary>
    private sealed class PausingWriter(IStorageWriter inner, int pauseAtRequest) : IStorageWriter
    {
        private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requests;

        public Task Paused => _paused.Task;

        public void Resume() => _resume.TrySetResult();

        public async Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _requests) == pauseAtRequest)
            {
                _paused.TrySetResult();
                await _resume.Task.ConfigureAwait(false);
            }

            return await inner.ExecuteAsync(priority, origin, work, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class FailingWriter : IStorageWriter
    {
        public Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default) =>
            Task.FromException<T>(new InvalidOperationException("The database is locked."));
    }
}
