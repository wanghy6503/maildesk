using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Maintenance;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 補上的主機服務與它提供的進度：啟動後補上一次、每批通知一次；主機停止時取消並保留剩下的估計；
/// 失敗只記錄；註冊方法讓進度與主機服務是同一個實例，排在儲存的背景維護之後。
/// </summary>
public sealed class SearchIndexBackfillTests
{
    private const int MessageCount = 120;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Starting_the_service_backfills_once_and_notifies_after_every_batch()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        await fixture.ForgetIndexAsync();
        using var service = new SearchIndexBackfill(fixture.Index, fixture.Storage, NullLogger<SearchIndexBackfill>.Instance);
        var notified = new List<(object? Sender, SearchIndexProgress Progress)>();
        service.Changed += (sender, _) =>
        {
            lock (notified)
            {
                notified.Add((sender, service.Current));
            }
        };
        Assert.Equal(default, service.Current);

        await service.StartAsync(Token);
        await service.ExecuteTask!.WaitAsync(StorageScratch.Timeout, Token);
        await service.StopAsync(Token);

        Assert.Equal(new SearchIndexProgress(0, MessageCount, false), service.Current);
        Assert.Equal([new(70, MessageCount, true), new(20, MessageCount, true), new(0, MessageCount, false)], notified.Select(n => n.Progress));
        Assert.All(notified, n => Assert.Same(service, n.Sender));
        Assert.Equal(fixture.MessageIds(), fixture.IndexStates().Select(s => s.Message));
    }

    [Fact]
    public async Task An_up_to_date_index_notifies_once_that_nothing_is_pending()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        using var service = new SearchIndexBackfill(fixture.Index, fixture.Storage, NullLogger<SearchIndexBackfill>.Instance);
        int notifications = 0;
        service.Changed += (_, _) => Interlocked.Increment(ref notifications);

        await service.StartAsync(Token);
        await service.ExecuteTask!.WaitAsync(StorageScratch.Timeout, Token);

        Assert.Equal(new SearchIndexProgress(0, MessageCount, false), service.Current);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task Stopping_the_host_cancels_the_backfill_and_keeps_the_remaining_estimate()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        await fixture.ForgetIndexAsync();
        var writer = new StallingWriter(fixture.Storage, allowed: 1);
        using var service = new SearchIndexBackfill(fixture.Index, writer, NullLogger<SearchIndexBackfill>.Instance);
        var notified = new List<SearchIndexProgress>();
        service.Changed += (_, _) =>
        {
            lock (notified)
            {
                notified.Add(service.Current);
            }
        };

        await service.StartAsync(Token);
        await writer.Stalled.WaitAsync(StorageScratch.Timeout, Token);
        await service.StopAsync(Token);

        Assert.True(service.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Equal(new SearchIndexProgress(70, MessageCount, false), service.Current);
        Assert.Equal([new(70, MessageCount, true), new(70, MessageCount, false)], notified);
        Assert.Equal(SearchIndex.BackfillBatchSize, fixture.IndexStates().Length);
    }

    [Fact]
    public async Task A_failed_backfill_is_logged_without_message_text_and_reports_that_it_stopped()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        await fixture.ForgetIndexAsync();
        var logger = new RecordingLogger<SearchIndexBackfill>();
        using var service = new SearchIndexBackfill(fixture.Index, new FailingWriter(fixture.Storage, allowed: 1), logger);

        await service.StartAsync(Token);
        await service.ExecuteTask!.WaitAsync(StorageScratch.Timeout, Token);

        Assert.Equal(new SearchIndexProgress(70, MessageCount, false), service.Current);
        LogEntry entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("BackfillFailed", entry.EventName);
        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.DoesNotContain("主旨", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("example.org", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_registration_runs_the_backfill_as_a_hosted_service_after_storage_maintenance_and_exposes_its_progress()
    {
        using var scratch = new StorageScratch();
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSearchIndexBackfill();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        SearchIndexBackfill backfill = services.GetRequiredService<SearchIndexBackfill>();
        Assert.Same(backfill, services.GetRequiredService<ISearchIndexStatus>());
        Assert.Equal([typeof(StorageMaintenance), typeof(SearchIndexBackfill)], services.GetServices<IHostedService>().Select(s => s.GetType()));

        // 以舊規則索引的狀態：郵件寫入之後清除它的索引狀態
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        MailStore store = services.GetRequiredService<MailStore>();
        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t =>
        {
            AccountId account = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            FolderId inbox = store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            for (int i = 0; i < 3; i++)
            {
                StoredMessage message = store.WriteMessage(t, account, TestMail.Message($"<m{i}@x>", received: MailFixture.Start.AddMinutes(i)));
                store.UpsertPlacement(t, message.Id, inbox, 1, i + 1, PlacementFlagSet.None);
            }
        }, Token);
        await writer.ExecuteAsync(WritePriority.Background, ChangeOrigin.Maintenance, t => SearchFixture.Execute(t, "DELETE FROM search_document"), Token);

        await host.StartAsync(Token);
        await backfill.ExecuteTask!.WaitAsync(StorageScratch.Timeout, Token);
        await host.StopAsync(Token);

        Assert.Equal(new SearchIndexProgress(0, 3, false), backfill.Current);
    }

    private static async Task PopulateAsync(SearchFixture fixture)
    {
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        await fixture.WriteAsync(t =>
        {
            for (int i = 0; i < MessageCount; i++)
            {
                StoredMessage stored = fixture.Store.WriteMessage(
                    t,
                    account,
                    TestMail.Message($"<m{i}@x>", subject: $"主旨 {i}", from: "sender@example.org", received: MailFixture.Start.AddMinutes(-i)));
                fixture.Store.UpsertPlacement(t, stored.Id, inbox, 1, i + 1, PlacementFlagSet.None);
            }
        });
    }

    /// <summary>前 <c>allowed</c> 個請求照常執行，之後的請求等到被取消；第一次等待時完成 <see cref="Stalled"/>。</summary>
    private sealed class StallingWriter(IStorageWriter inner, int allowed) : IStorageWriter
    {
        private int _requests;

        public TaskCompletionSource StalledSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Stalled => StalledSource.Task;

        public async Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _requests) > allowed)
            {
                StalledSource.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return await inner.ExecuteAsync(priority, origin, work, cancellationToken);
        }
    }

    /// <summary>前 <c>allowed</c> 個請求照常執行，之後的請求失敗（例如磁碟錯誤）。</summary>
    private sealed class FailingWriter(IStorageWriter inner, int allowed) : IStorageWriter
    {
        private int _requests;

        public Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _requests) > allowed
                ? Task.FromException<T>(new InvalidOperationException("Simulated disk failure."))
                : inner.ExecuteAsync(priority, origin, work, cancellationToken);
    }
}
