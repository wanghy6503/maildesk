using System.Collections.Concurrent;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Integration.Tests.Mailbox;

/// <summary>
/// 以桌面程式使用的註冊方法組合郵件儲存，再接上資料夾窗格與清單的 ViewModel：同步寫入新郵件之後，
/// 計數與清單要在去抖動的時間內自己更新，不需要任何重新整理的動作。
/// </summary>
public sealed class MailboxPaneCompositionTests : IDisposable
{
    /// <summary>等待更新的上限：遠大於資料夾窗格的去抖動上限，只界定失敗。</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-mailbox-pane", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task A_message_written_by_the_sync_reaches_the_folder_pane_counts_and_the_list()
    {
        Directory.CreateDirectory(_root);
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_root));
        builder.Services.AddMailboxStorage();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();
        await host.StartAsync(Token);

        MailStore store = services.GetRequiredService<MailStore>();
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        (AccountId account, FolderId inbox) = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount("me@example.com", "我的信箱", AccountProvider.Imap));
                return (id, store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
            },
            Token);

        using var ui = new UiThread();
        var workspace = new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox));
        (SyncStatusViewModel status, FolderTreeViewModel tree, ThreadListViewModel list) = await ui.RunAsync(() =>
        {
            var status = new SyncStatusViewModel(null, new StatusBarService(), ui.Context);
            return (
                status,
                new FolderTreeViewModel(services.GetRequiredService<IMailboxDirectory>(), workspace, status, new RejectingSettingsStore(), ui.Context),
                new ThreadListViewModel(
                    workspace,
                    services.GetRequiredService<IThreadListSource>(),
                    services.GetRequiredService<IMailboxDirectory>(),
                    status,
                    TimeProvider.System,
                    ui.Context));
        });

        try
        {
            await ui.RunAsync(async () =>
            {
                await tree.ActivateAsync(Token);
                await list.ActivateAsync(Token);
            });
            Assert.Equal(inbox, await ui.RunAsync(() => Assert.Single(Assert.Single(tree.Accounts).Folders).Id));
            Assert.Empty(await ui.RunAsync(() => list.Rows.ToList()));

            await writer.ExecuteAsync(
                WritePriority.Sync,
                ChangeOrigin.Sync,
                t =>
                {
                    StoredMessage message = store.WriteMessage(t, account, Message());
                    store.UpsertPlacement(t, message.Id, inbox, 1, 1, PlacementFlagSet.None);
                    return message;
                },
                Token);

            await WaitForAsync(ui, () => list.Rows.Count == 1, "The list did not show the new thread.");
            await WaitForAsync(
                ui,
                () => tree.Accounts.Count == 1 && tree.Accounts[0].Folders.Count == 1 && tree.Accounts[0].Folders[0].UnreadCount == 1,
                "The folder pane did not update its counts.");

            Assert.Equal("季度報告", await ui.RunAsync(() => list.Rows[0].Subject));
            Assert.Equal(1, await ui.RunAsync(() => tree.Accounts[0].Folders[0].TotalCount));
            Assert.Equal(1, await ui.RunAsync(() => tree.CrossAccountItems.Single(item => item.Kind == MailboxViewKind.UnifiedInbox).UnreadCount));
        }
        finally
        {
            await ui.RunAsync(() =>
            {
                list.Dispose();
                tree.Dispose();
                status.Dispose();
                return true;
            });
        }

        await host.StopAsync(Token);
    }

    private static IncomingMessage Message() => new()
    {
        MessageIdHeader = "<quarterly@example.com>",
        Subject = "季度報告",
        Addresses = new MessageAddresses { From = [new EmailAddress("王小明", "ming@example.com")], To = [new EmailAddress(null, "me@example.com")] },
        Date = DateTimeOffset.UtcNow,
        ReceivedAt = DateTimeOffset.UtcNow,
        Size = 1024,
        Parts = [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8", Size = 64 }],
    };

    /// <summary>在介面執行緒上反覆檢查條件，直到成立或逾時。</summary>
    private static async Task WaitForAsync(UiThread ui, Func<bool> condition, string message)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await ui.RunAsync(condition))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), Token);
        }

        Assert.Fail(message);
    }

    /// <summary>
    /// 代表介面執行緒的一條執行緒：ViewModel 的建立、操作與讀取介面的通知都排到它上面執行，
    /// 測試自己的執行緒只排工作與等結果。
    /// </summary>
    private sealed class UiThread : IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
        private readonly Thread _thread;

        public UiThread()
        {
            Context = new QueueSynchronizationContext(_queue);
            _thread = new Thread(Loop) { IsBackground = true, Name = "MailDesk test interface thread" };
            _thread.Start();
        }

        public SynchronizationContext Context { get; }

        public Task<T> RunAsync<T>(Func<T> work)
        {
            var completion = new TaskCompletionSource<T>();
            Context.Post(
                _ =>
                {
                    try
                    {
                        completion.SetResult(work());
                    }
                    catch (Exception exception)
                    {
                        completion.SetException(exception);
                    }
                },
                null);
            return completion.Task;
        }

        public Task RunAsync(Func<Task> work)
        {
            var completion = new TaskCompletionSource();
            Context.Post(
                async _ =>
                {
                    try
                    {
                        await work();
                        completion.SetResult();
                    }
                    catch (Exception exception)
                    {
                        completion.SetException(exception);
                    }
                },
                null);
            return completion.Task;
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(Timeout);
            _queue.Dispose();
        }

        private void Loop()
        {
            SynchronizationContext.SetSynchronizationContext(Context);
            foreach ((SendOrPostCallback callback, object? state) in _queue.GetConsumingEnumerable())
            {
                callback(state);
            }
        }

        private sealed class QueueSynchronizationContext(BlockingCollection<(SendOrPostCallback Callback, object? State)> queue) : SynchronizationContext
        {
            public override void Post(SendOrPostCallback d, object? state)
            {
                if (!queue.IsAddingCompleted)
                {
                    queue.Add((d, state));
                }
            }

            public override void Send(SendOrPostCallback d, object? state) => d(state);
        }
    }

    /// <summary>不保存任何設定：這個測試不碰收合狀態，寫入就表示有非預期的保存。</summary>
    private sealed class RejectingSettingsStore : ISettingsStore
    {
        public SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) => defaultValue;

        public void Write<T>(string section, T value) =>
            throw new InvalidOperationException($"The composition test does not expect settings to be written: '{section}'.");
    }
}
